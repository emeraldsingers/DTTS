using DiffTTS.Core.Onnx;
using DiffTTS.Core.Util;
using Microsoft.ML.OnnxRuntime;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Mel-to-waveform vocoder described by vocoder.yaml. Ported from OpenUtau DiffSingerVocoder.cs and the vocoder part of DiffSingerRenderer.</summary>
public sealed class DsVocoder : IDisposable
{
    private readonly InferenceSession session;

    public DsVocoder(string vocoderYamlPath)
    {
        YamlPath = Path.GetFullPath(vocoderYamlPath);
        Config = LoadConfig(YamlPath);
        if (Config.NumMelBins is < 1 or > DsVocoderConfig.MaxMelBins)
        {
            throw new InvalidDataException($"{YamlPath}: num_mel_bins must be between 1 and {DsVocoderConfig.MaxMelBins}, got {Config.NumMelBins}.");
        }
        ModelPath = PathResolver.ResolveOrThrow(Path.GetDirectoryName(YamlPath)!, Config.Model, "Vocoder model");
        session = OnnxSessions.Create(ModelPath);
    }

    public string YamlPath { get; }
    public string ModelPath { get; }
    public DsVocoderConfig Config { get; }

    /// <summary>Finds the vocoder of an acoustic model: a bundled dsvocoder/vocoder.yaml next to its dsconfig, else the named package under <paramref name="dependencyDir"/>.</summary>
    public static string? Locate(DsModelFiles acoustic, string? dependencyDir, string? fallbackYaml = null) => Pick(
        PathResolver.Resolve(acoustic.Directory, "dsvocoder/vocoder.yaml"),
        !string.IsNullOrEmpty(acoustic.Config.Vocoder) && dependencyDir is not null ? PathResolver.Resolve(dependencyDir, Path.Combine(acoustic.Config.Vocoder, "vocoder.yaml")) : null,
        fallbackYaml);

    /// <summary>The bundled vocoder, else the named one from the dependency folder, else the fallback (the community vocoder installed as a component) when its file exists.</summary>
    public static string? Pick(string? bundled, string? named, string? fallbackYaml) =>
        bundled ?? named ?? (fallbackYaml is not null && File.Exists(fallbackYaml) ? fallbackYaml : null);

    /// <summary>Throws when the vocoder cannot consume the acoustic model's mel spectrogram (mel_base differences are converted).</summary>
    public void CheckCompatible(DsConfig acoustic)
    {
        var problems = Incompatibilities(Config, acoustic);
        if (problems.Count > 0)
        {
            throw new InvalidDataException($"Vocoder {YamlPath} does not match the acoustic model: {string.Join("; ", problems)}.");
        }
    }

    /// <summary>Mel settings that differ between a vocoder and an acoustic model (OpenUtau DiffSingerRenderer checks).</summary>
    public static IReadOnlyList<string> Incompatibilities(DsVocoderConfig v, DsConfig acoustic)
    {
        var problems = new List<string>();
        void Check(bool ok, string what, object a, object b)
        {
            if (!ok)
            {
                problems.Add($"{what}: vocoder {a}, acoustic {b}");
            }
        }
        Check(v.SampleRate == acoustic.SampleRate, "sample_rate", v.SampleRate, acoustic.SampleRate);
        Check(v.HopSize == acoustic.HopSize, "hop_size", v.HopSize, acoustic.HopSize);
        Check(v.WinSize == acoustic.WinSize, "win_size", v.WinSize, acoustic.WinSize);
        Check(v.FftSize == acoustic.FftSize, "fft_size", v.FftSize, acoustic.FftSize);
        Check(v.NumMelBins == acoustic.NumMelBins, "num_mel_bins", v.NumMelBins, acoustic.NumMelBins);
        Check(Math.Abs(v.MelFmin - acoustic.MelFmin) <= 1e-5, "mel_fmin", v.MelFmin, acoustic.MelFmin);
        Check(Math.Abs(v.MelFmax - acoustic.MelFmax) <= 1e-5, "mel_fmax", v.MelFmax, acoustic.MelFmax);
        Check(v.MelScale == acoustic.MelScale, "mel_scale", v.MelScale, acoustic.MelScale);
        Check(v.MelBase is "10" or "e", "mel_base", v.MelBase, "10 or e");
        Check(acoustic.MelBase is "10" or "e", "mel_base", "10 or e", acoustic.MelBase);
        return problems;
    }

    public static DsVocoderConfig LoadConfig(string vocoderYamlPath) =>
        Yaml.Deserializer.Deserialize<DsVocoderConfig>(File.ReadAllText(vocoderYamlPath)) ?? new DsVocoderConfig();

    /// <summary>Converts mel_base if needed and runs the vocoder. Returns mono samples at <see cref="DsVocoderConfig.SampleRate"/>.</summary>
    public float[] Run(Mel mel, string acousticMelBase, float[] f0Hz)
    {
        var data = mel.Data;
        if (Config.MelBase != acousticMelBase)
        {
            // log10 -> ln multiplies by ln(10); ln -> log10 divides by it.
            var k = Config.MelBase == "e" ? 2.30259f : 0.434294f;
            data = [.. data.Select(x => x * k)];
        }
        var feed = new OnnxFeed(session, ModelPath);
        feed.Add("mel", data, 1, mel.Frames, mel.Bins);
        feed.Add("f0", f0Hz, 1, f0Hz.Length);
        using var outputs = feed.Run();
        var wave = outputs[0].AsTensor<float>();
        if (wave.Dimensions.Length != 2 || wave.Dimensions[0] != 1)
        {
            throw new InvalidDataException($"Vocoder output should have shape (1, length), got ({string.Join(", ", wave.Dimensions.ToArray())}).");
        }
        return wave.ToArray();
    }

    public void Dispose() => session.Dispose();
}
