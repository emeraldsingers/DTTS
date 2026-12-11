using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Synthesis;

namespace DiffTTS.Core.Voices;

/// <summary>Model files of a preset. Paths point into voicebank folders; nothing is copied.</summary>
public sealed record PresetModels
{
    public required string Acoustic { get; init; }
    public string? Variance { get; init; }
    public string? Pitch { get; init; }
    public string? Dur { get; init; }
    public string? Vocoder { get; init; }
    public string? DictionaryDir { get; init; }

    public DsVoiceSpec ToSpec() => new()
    {
        Acoustic = Acoustic,
        Variance = Variance,
        Pitch = Pitch,
        Dur = Dur,
        Vocoder = Vocoder,
        DictionaryDir = DictionaryDir,
    };
}

/// <summary>Where rhythm and intonation come from. Only "ds" (DiffSinger models alone) exists so far; TTS sources come in phase 3.</summary>
public sealed record PresetProsody
{
    public string RhythmSource { get; init; } = "ds";
    public string PitchSource { get; init; } = "ds";
    public float BaseMidi { get; init; } = 57;
    public double Speed { get; init; } = 1.0;
    public float Declination { get; init; } = 3;
    public float QuestionRise { get; init; } = 4;
    public double CommaPauseMs { get; init; } = 250;
    public double SentencePauseMs { get; init; } = 300;

    public DsOnlySettings ToDsOnlySettings() => new()
    {
        BaseMidi = BaseMidi,
        Speed = Speed,
        Declination = Declination,
        QuestionRise = QuestionRise,
        CommaPauseMs = CommaPauseMs,
    };
}

public sealed record PresetRender
{
    public int Steps { get; init; } = 20;
    public int VarianceSteps { get; init; } = 20;
    public int PitchSteps { get; init; } = 10;
    public double Depth { get; init; } = 1.0;

    public DsRenderSettings ToSettings() => new() { Steps = Steps, VarianceSteps = VarianceSteps, PitchSteps = PitchSteps, Depth = Depth };
}

/// <summary>A saved voice: models, speaker per model, language and default settings. Stored as voices/&lt;name&gt;.json.</summary>
public sealed record VoicePreset
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public required string Name { get; init; }
    public required PresetModels Models { get; init; }
    public SpeakerSelection Speakers { get; init; } = SpeakerSelection.Same(null);
    public string Language { get; init; } = "ru";

    /// <summary>OpenUtau phonemizer class to use (e.g. DiffSingerARPAPlusEnglishPhonemizer); null picks the default for the language.</summary>
    public string? G2pProfile { get; init; }

    public PresetProsody Prosody { get; init; } = new();
    public PresetRender Render { get; init; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Keep non-ASCII paths readable for people editing presets by hand.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static VoicePreset Load(string path)
    {
        var preset = JsonSerializer.Deserialize<VoicePreset>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"{path} is empty.");
        if (preset.Version > CurrentVersion)
        {
            throw new InvalidDataException($"{path} was saved by a newer DiffTTS (preset version {preset.Version}).");
        }
        return preset;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }
}
