using DiffTTS.Core.Onnx;
using Microsoft.ML.OnnxRuntime;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Mel spectrogram, row-major [frames, bins].</summary>
public sealed record Mel(float[] Data, int Frames, int Bins);

public sealed record DsRenderSettings
{
    public int Steps { get; init; } = 20;
    public int VarianceSteps { get; init; } = 20;
    public int PitchSteps { get; init; } = 10;

    /// <summary>Requested shallow diffusion depth; clamped to max_depth when the model uses variable depth.</summary>
    public double Depth { get; init; } = 1.0;
}

/// <summary>Acoustic model. Ported from OpenUtau DiffSingerRenderer.InvokeDiffsinger.</summary>
public sealed class DsAcoustic : IDisposable
{
    private readonly InferenceSession session;
    private readonly string modelPath;

    public DsAcoustic(DsModelFiles files)
    {
        Files = files;
        modelPath = files.ResolveFile(files.Config.Acoustic, "acoustic");
        session = OnnxSessions.Create(modelPath);
    }

    public DsModelFiles Files { get; }

    /// <summary>Variance channels this acoustic model takes as inputs (need a variance model).</summary>
    public IReadOnlyList<string> RequiredVariances
    {
        get
        {
            var c = Files.Config;
            var names = new List<string>();
            if (c.UseEnergyEmbed) { names.Add("energy"); }
            if (c.UseBreathinessEmbed) { names.Add("breathiness"); }
            if (c.UseVoicingEmbed) { names.Add("voicing"); }
            if (c.UseTensionEmbed) { names.Add("tension"); }
            return names;
        }
    }

    /// <param name="f0Hz">F0 fed to the model; for pitch-controllable vocoders this already includes tone shift.</param>
    public Mel Run(DsPhrase phrase, float[] f0Hz, DsRenderSettings settings)
    {
        var config = Files.Config;
        var total = phrase.TotalFrames;
        var phonemes = phrase.Segments.Select(s => s.Phoneme).ToList();
        var feed = new OnnxFeed(session, modelPath);
        feed.Add("tokens", phonemes.Select(Files.Token).ToArray(), 1, phonemes.Count);
        feed.Add("durations", phrase.Durations, 1, phonemes.Count);
        feed.Add("f0", f0Hz, 1, total);

        var depth = 1.0;
        if (config.VariableDepth)
        {
            if (config.MaxDepth < 0)
            {
                throw new InvalidDataException($"{Files.ConfigPath}: max_depth is unset or negative.");
            }
            depth = Math.Min(settings.Depth, config.MaxDepth);
        }
        if (config.UseContinuousAcceleration)
        {
            if (config.VariableDepth)
            {
                feed.AddScalar("depth", (float)depth);
            }
            feed.AddScalar("steps", (long)settings.Steps);
        }
        else
        {
            long speedup;
            if (config.VariableDepth)
            {
                var int64Depth = (long)Math.Round(depth * 1000);
                speedup = Math.Max(1, int64Depth / settings.Steps);
                int64Depth = int64Depth / speedup * speedup;
                feed.AddScalar("depth", int64Depth);
            }
            else
            {
                speedup = DsTimeline.SpeedupForSteps(settings.Steps);
            }
            feed.AddScalar("speedup", speedup);
        }

        if (config.UseLangId)
        {
            feed.Add("languages", phonemes.Select(Files.LanguageId).ToArray(), 1, phonemes.Count);
        }
        if (Files.Speakers is { } speakers)
        {
            feed.Add("spk_embed", DsSpeakers.ByFrame(speakers, phrase, ModelRole.Acoustic), 1, total, speakers.HiddenSize);
        }
        if (config.UseKeyShiftEmbed)
        {
            feed.Add("gender", GenderInput(phrase.Curve(Curves.Gender, 0)), 1, total);
        }
        if (config.UseSpeedEmbed)
        {
            // VELC: 100 = original speed, each +100 doubles it.
            feed.Add("velocity", phrase.Curve(Curves.Velocity, 100).Select(x => (float)Math.Pow(2, (x - 100) / 100.0)).ToArray(), 1, total);
        }
        foreach (var name in RequiredVariances)
        {
            if (!phrase.PredictedVariances.TryGetValue(name, out var predicted))
            {
                throw new InvalidDataException($"Acoustic model {modelPath} needs \"{name}\" but no variance model predicted it. Add a variance model with predict_{name}: true to the voice.");
            }
            var (abbr, userDefault) = Curves.UserCurveFor(name);
            var user = phrase.Curve(abbr, userDefault);
            feed.Add(name, predicted.Select((p, i) => Curves.ApplyVarianceDelta(abbr, p, user[i])).ToArray(), 1, total);
        }

        using var outputs = feed.Run();
        var mel = outputs[0].AsTensor<float>();
        return new Mel(mel.ToArray(), mel.Dimensions[1], mel.Dimensions[2]);
    }

    /// <summary>GENC: 100 = 12 semitones of formant shift, positive means down; scaled by the training key shift range (OpenUtau DiffSingerRenderer).</summary>
    private float[] GenderInput(float[] genc)
    {
        var range = Files.Config.AugmentationArgs?.RandomPitchShifting?.Range;
        if (range is not { Length: 2 })
        {
            throw new InvalidDataException($"{Files.ConfigPath}: use_key_shift_embed is true but augmentation_args.random_pitch_shifting.range is missing.");
        }
        var positiveScale = range[1] == 0 ? 0 : 12 / range[1] / 100;
        var negativeScale = range[0] == 0 ? 0 : -12 / range[0] / 100;
        return [.. genc.Select(x => x < 0 ? -x * positiveScale : -x * negativeScale)];
    }

    public void Dispose() => session.Dispose();
}
