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
    public float Speed { get; init; } = 1f;

    public string Label => $"{Path.GetFileName(Model.TrimEnd('/', '\\'))}#{Speaker}";
}

public sealed record TtsAudio(float[] Samples, int SampleRate)
{
    public double DurationSec => Samples.Length / (double)SampleRate;
}

/// <summary>Client of the TTS host process. Engines run there because they bring their own onnxruntime.</summary>
public sealed class TtsHostClient : IDisposable
{
    private readonly JsonLineProcess host;

    public TtsHostClient(string hostExecutable)
    {
        if (!File.Exists(hostExecutable))
        {
            throw new FileNotFoundException($"TTS host not found: {hostExecutable}. Build src/DiffTTS.TtsHost or set ttsHost in settings.json.", hostExecutable);
        }
        host = new JsonLineProcess("tts-host", new ProcessStartInfo(hostExecutable));
    }

    public TtsAudio Synthesize(string text, TtsVoice voice)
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
