using System.Diagnostics;
using System.Text.Json.Nodes;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.Prosody;

/// <summary>One voice of one TTS engine; saved in presets as a rhythm or pitch source.</summary>
public sealed record TtsVoice
{
    /// <summary>Engine id understood by the TTS host, e.g. "sherpa-vits".</summary>
    public required string Engine { get; init; }

    /// <summary>Model folder (or file) of the engine.</summary>
    public required string Model { get; init; }

    public int Speaker { get; init; }

    /// <summary>Named speaker, for engines that pick voices by name (qwen3); overrides <see cref="Speaker"/>.</summary>
    public string? Voice { get; init; }

    public float Speed { get; init; } = 1f;

    public string Label => $"{Path.GetFileName(Model.TrimEnd('/', '\\'))}#{Voice ?? Speaker.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}

public sealed record TtsAudio(float[] Samples, int SampleRate)
{
    public double DurationSec => Samples.Length / (double)SampleRate;
}

/// <summary>Client of the TTS host process. Engines run there because they bring their own onnxruntime.</summary>
public sealed class TtsHostClient : IDisposable
{
    private readonly JsonLineProcess host;

    public TtsHostClient(string hostExecutable, params string[] arguments)
    {
        if (!File.Exists(hostExecutable))
        {
            throw new FileNotFoundException($"TTS host not found: {hostExecutable}. Build the host project or set its path in settings.json.", hostExecutable);
        }
        var start = new ProcessStartInfo(hostExecutable);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        host = new JsonLineProcess(Path.GetFileNameWithoutExtension(hostExecutable), start);
    }

    /// <summary>Names of the voices of a model, for hosts that list them (qwen3).</summary>
    public IReadOnlyList<string> Voices(string engine, string model)
    {
        var response = host.Call(new JsonObject { ["engine"] = "voices", ["model"] = model, ["text"] = "" });
        return [.. response["voices"]!.AsArray().Select(v => v!.GetValue<string>())];
    }

    public TtsAudio Synthesize(string text, TtsVoice voice, string? lang = null)
    {
        var outPath = Path.Combine(Path.GetTempPath(), $"difftts-tts-{Guid.NewGuid():N}.f32");
        try
        {
            var response = host.Call(new JsonObject
            {
                ["engine"] = voice.Engine,
                ["model"] = voice.Model,
                ["text"] = text,
                ["speaker"] = voice.Speaker,
                ["voice"] = voice.Voice,
                ["lang"] = lang,
                ["speed"] = voice.Speed,
                ["out"] = outPath,
            });
            var sampleRate = response["sampleRate"]!.GetValue<int>();
            var bytes = File.ReadAllBytes(outPath);
            if (bytes.Length == 0 || sampleRate <= 0)
            {
                throw new InvalidOperationException($"TTS {voice.Label} produced no audio for \"{text}\".");
            }
            var samples = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * sizeof(float));
            return new TtsAudio(samples, sampleRate);
        }
        finally
        {
            File.Delete(outPath);
        }
    }

    public void Dispose() => host.Dispose();
}
