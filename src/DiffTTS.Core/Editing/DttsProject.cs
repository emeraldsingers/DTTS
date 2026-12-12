using System.Text.Json;
using System.Text.Json.Serialization;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Editing;

public sealed record ProjectWord(string Text, TokenKind Kind, string[] Phonemes, string Lang = "", string? Reading = null);

/// <summary>A timed phrase in a form that survives saving: words with their phonemes, durations, group tones and pitch per phoneme.</summary>
public sealed record ProjectPhrase(IReadOnlyList<ProjectWord> Words, char EndMark, double[] DurationsMs, float[] GroupMidi, float[][]? Pitch, float[]? PitchOffsets = null, string?[]? WordColors = null, string?[]? PhonemeColors = null, Dictionary<string, CurvePoint[]>? Curves = null)
{
    public static ProjectPhrase From(TimedPhrase timed) => new(
        [.. timed.Layout.Words.Select(w => new ProjectWord(w.Text, w.Kind, w.Phonemes, w.Lang, w.Reading))],
        timed.Layout.EndMark,
        timed.DurationsMs,
        timed.GroupMidi,
        timed.Pitch?.PerPhoneme,
        timed.PitchOffsets,
        timed.WordColors,
        timed.PhonemeColors,
        timed.Curves is null ? null : new Dictionary<string, CurvePoint[]>(timed.Curves));

    /// <summary>A hash of everything in the phrase that decides its audio, used to reuse a render when only other phrases changed.</summary>
    public string Key() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, KeyOptions)));

    private static readonly JsonSerializerOptions KeyOptions = new(VoicePreset.JsonOptions) { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public TimedPhrase ToTimed(G2pSet g2p)
    {
        var layout = PhraseLayout.FromWords([.. Words.Select(w => new LaidWord(w.Text, w.Kind, w.Phonemes, [], w.Lang, w.Reading))], g2p, EndMark);
        if (layout.Phonemes.Count != DurationsMs.Length || layout.Groups.Count != GroupMidi.Length || (Pitch is not null && Pitch.Length != DurationsMs.Length) || (PitchOffsets is not null && PitchOffsets.Length != DurationsMs.Length) || (WordColors is not null && WordColors.Length != Words.Count) || (PhonemeColors is not null && PhonemeColors.Length != DurationsMs.Length) || (Curves is not null && Curves.Values.Any(c => c.Any(p => p.Phoneme < 0 || p.Phoneme >= DurationsMs.Length))))
        {
            throw new InvalidDataException("Saved phrase does not match its phonemes (was the voice dictionary changed?).");
        }
        return new TimedPhrase(layout, DurationsMs, GroupMidi) { Pitch = Pitch is null ? null : new AnchoredPitch(Pitch), PitchOffsets = PitchOffsets, WordColors = WordColors, PhonemeColors = PhonemeColors, Curves = Curves };
    }
}

/// <summary>Editor document (*.dtts): the voice preset it was made with, the source text and every phrase.</summary>
public sealed record DttsProject
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public required VoicePreset Preset { get; init; }
    public string Text { get; init; } = "";
    public IReadOnlyList<ProjectPhrase> Phrases { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new(VoicePreset.JsonOptions)
    {
        // Unvoiced pitch samples are NaN.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        WriteIndented = false,
    };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));

    public static DttsProject Load(string path)
    {
        var project = JsonSerializer.Deserialize<DttsProject>(File.ReadAllText(path), Options) ?? throw new InvalidDataException($"{path} is empty.");
        return project.Version > CurrentVersion ? throw new InvalidDataException($"{path} was saved by a newer DiffTTS.") : project;
    }
}
