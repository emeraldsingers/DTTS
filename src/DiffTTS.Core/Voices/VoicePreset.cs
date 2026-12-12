using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Prosody;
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

/// <summary>Where rhythm and intonation come from. A null TTS voice means the DiffSinger models alone.</summary>
public sealed record PresetProsody
{
    /// <summary>TTS voice whose timing is borrowed.</summary>
    public TtsVoice? Rhythm { get; init; }

    /// <summary>TTS voice whose pitch is borrowed; null with a rhythm voice means the same voice.</summary>
    public TtsVoice? Intonation { get; init; }

    /// <summary>TTS voices for words in other languages (mixed-language text), keyed by language code. Missing languages use the main voices.</summary>
    public Dictionary<string, LanguageVoices>? Languages { get; init; }

    public DurationMode DurationMode { get; init; } = DurationMode.Aligned;
    public PitchMode PitchMode { get; init; } = PitchMode.Tts;

    /// <summary>Scale of TTS pitch movement around the voice center.</summary>
    public float PitchRange { get; init; } = 1;

    public float BlendTts { get; init; } = 0.5f;
    public float BaseMidi { get; init; } = 57;
    public double Speed { get; init; } = 1.0;
    public float Declination { get; init; } = 3;
    public float QuestionRise { get; init; } = 4;
    public double CommaPauseMs { get; init; } = 250;
    public double SentencePauseMs { get; init; } = 300;

    public TtsVoice? IntonationVoice => Intonation ?? Rhythm;

    /// <summary>
    /// TTS voices picked by hand for single runs of words: the key is "sentence:run" (both counted from 0, a run being consecutive words of one language).
    /// A run listed here is read by this voice whatever its language.
    /// </summary>
    public Dictionary<string, TtsVoice>? RunVoices { get; init; }

    public static string RunKey(int sentence, int run) => $"{sentence}:{run}";

    public TtsVoice? RhythmFor(string lang) => Languages?.GetValueOrDefault(lang)?.Rhythm ?? Rhythm;

    public TtsVoice? RhythmForRun(int sentence, int run, string lang) => RunVoices?.GetValueOrDefault(RunKey(sentence, run)) ?? RhythmFor(lang);

    public TtsVoice? IntonationForRun(int sentence, int run, string lang) => RunVoices?.GetValueOrDefault(RunKey(sentence, run)) ?? IntonationFor(lang);

    public TtsVoice? IntonationFor(string lang)
    {
        var own = Languages?.GetValueOrDefault(lang);
        return own?.Intonation ?? own?.Rhythm ?? IntonationVoice;
    }

    public PitchSettings ToPitchSettings() => new() { Mode = PitchMode, CenterMidi = BaseMidi, Range = PitchRange, BlendTts = BlendTts };

    public DsOnlySettings ToDsOnlySettings() => new()
    {
        BaseMidi = BaseMidi,
        Speed = Speed,
        Declination = Declination,
        QuestionRise = QuestionRise,
        CommaPauseMs = CommaPauseMs,
    };
}

public sealed record LanguageVoices(TtsVoice? Rhythm, TtsVoice? Intonation = null);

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

    /// <summary>Icon and portrait chosen in the app; they replace the ones from character.yaml (the voicebank folder is never changed).</summary>
    public string? IconPath { get; init; }

    /// <summary>Names the voice had before it was renamed; scripts saved under them still find it.</summary>
    public List<string> FormerNames { get; init; } = [];

    public string? PortraitPath { get; init; }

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
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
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
