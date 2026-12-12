using System.Text.Json;
using DiffTTS.Core.Audio;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Editing;

/// <summary>
/// One line of a script: who says what, and how. <see cref="Phrases"/> are the saved timings and edits of the line's TTS take (null when none was made);
/// <see cref="TakePitchShift"/> is the pitch shift the take was made with, so a later change of the shift can be applied to the group tones.
/// </summary>
public sealed record ScriptLine(string Voice, string Text, LineSettings Settings, IReadOnlyList<ProjectPhrase>? Phrases = null, float TakePitchShift = 0, LineRenderInfo? RenderedWith = null);

/// <summary>
/// What a line was last rendered with: the singer (preset name and its acoustic model), the TTS voice that timed it, the diffusion settings and the app version.
/// It is a record of the render, kept in the script so a line can be traced and its voice found again even if the preset was renamed.
/// </summary>
public sealed record LineRenderInfo(string Singer, string? AcousticModel, Prosody.TtsVoice? Tts, int Steps, double Depth, string? App, DateTimeOffset? At);

/// <summary>A script of lines, each with its own voice preset and settings. Saved as .dttsx (JSON); voices are referenced by preset name.</summary>
public sealed record DttsScript
{
    public const int CurrentVersion = 2;
    public const string Extension = ".dttsx";

    public int Version { get; init; } = CurrentVersion;
    public IReadOnlyList<ScriptLine> Lines { get; init; } = [];

    /// <summary>Unvoiced pitch samples in saved phrases are NaN.</summary>
    private static readonly JsonSerializerOptions Options = new(VoicePreset.JsonOptions) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public void Save(string path) => File.WriteAllText(path, ToJson());

    /// <summary>Reads version 1 (lines without phrases) and 2.</summary>
    public static DttsScript Load(string path)
    {
        var script = JsonSerializer.Deserialize<DttsScript>(File.ReadAllText(path), Options) ?? throw new InvalidDataException($"{path} is empty.");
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
