using System.Text.Json;
using DiffTTS.Core.Audio;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Editing;

/// <summary>One line of a script: who says what, and how.</summary>
public sealed record ScriptLine(string Voice, string Text, LineSettings Settings);

/// <summary>A script of lines, each with its own voice preset and settings. Saved as .dttsx (JSON); voices are referenced by preset name.</summary>
public sealed record DttsScript
{
    public const int CurrentVersion = 1;
    public const string Extension = ".dttsx";

    public int Version { get; init; } = CurrentVersion;
    public IReadOnlyList<ScriptLine> Lines { get; init; } = [];

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, VoicePreset.JsonOptions));

    public static DttsScript Load(string path)
    {
        var script = JsonSerializer.Deserialize<DttsScript>(File.ReadAllText(path), VoicePreset.JsonOptions) ?? throw new InvalidDataException($"{path} is empty.");
        return script.Version > CurrentVersion ? throw new InvalidDataException($"{path} was saved by a newer DiffTTS.") : script;
    }

    /// <summary>
    /// Joins rendered lines into one track at <paramref name="sampleRate"/>: each line is resampled if needed, scaled by its volume and followed by its pause.
    /// </summary>
    public static float[] Mix(IEnumerable<(float[] Samples, int SampleRate, LineSettings Settings)> lines, int sampleRate)
    {
        var track = new List<float>();
        foreach (var (samples, rate, settings) in lines)
        {
            var audio = rate == sampleRate ? samples : Resample.To(samples, rate, sampleRate);
            track.AddRange(audio.Select(s => s * settings.Volume));
            track.AddRange(new float[(int)(sampleRate * settings.PauseAfterMs / 1000)]);
        }
        return [.. track];
    }
}
