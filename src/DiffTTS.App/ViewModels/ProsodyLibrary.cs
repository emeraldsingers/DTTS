using DiffTTS.App.Services;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;

namespace DiffTTS.App.ViewModels;

/// <summary>A prosody engine: DiffSinger alone, or a TTS engine whose voices are listed apart.</summary>
public sealed record EngineChoice(string Id, string Label)
{
    public string Key => "Engine." + Id;

    public override string ToString() => Label;
}

/// <summary>Prosody engines and their voices. VOICEVOX is looked up only when somebody picks it.</summary>
public sealed class ProsodyLibrary
{
    public const string DsOnly = "diffsinger";
    private readonly RenderEngine engine;
    private readonly List<ProsodyChoice> voices = [];
    private Task? voicevoxLoad;

    public ProsodyLibrary(RenderEngine engine)
    {
        this.engine = engine;
        DsOnlyChoice = new ProsodyChoice(Strings.Get("Prosody.DsOnly"), null);
        voices.AddRange(engine.Catalog.Select(e => new ProsodyChoice(e.Label, e.Voice)));
        BuildEngines();
    }

    private IReadOnlyList<EngineChoice> engines = [];

    /// <summary>Raised when the lists of engines or voices changed after components were installed.</summary>
    public event Action? Changed;

    /// <summary>The engines that can be picked: only those installed (a TTS model folder is found) or already in use; VOICEVOX needs its engine file or a saved voice.</summary>
    public IReadOnlyList<EngineChoice> Engines => engines;

    private void BuildEngines()
    {
        var ids = voices.Select(v => v.Voice!.Engine).Distinct().ToList();
        var voicevoxInstalled = engine.Paths.VoicevoxEngine is { } run && File.Exists(run);
        if (voicevoxInstalled && !ids.Contains(VoicevoxRunReader.Engine))
        {
            ids.Add(VoicevoxRunReader.Engine);
        }
        engines = [new EngineChoice(DsOnly, Strings.Get("Engine." + DsOnly)), .. ids.Select(id => new EngineChoice(id, EngineLabel(id)))];
    }

    /// <summary>Lists the TTS models found after an install without a restart.</summary>
    public void Refresh()
    {
        foreach (var entry in engine.Catalog.Where(e => !voices.Any(v => v.Voice == e.Voice)))
        {
            voices.Add(new ProsodyChoice(entry.Label, entry.Voice));
        }
        BuildEngines();
        Changed?.Invoke();
    }

    public ProsodyChoice DsOnlyChoice { get; }
    public static bool IsVoicevox(EngineChoice engine) => engine.Id == VoicevoxRunReader.Engine;

    public IReadOnlyList<ProsodyChoice> VoicesOf(string engineId) => [.. voices.Where(v => v.Voice?.Engine == engineId)];

    public EngineChoice EngineOf(ProsodyChoice choice) => Engines.First(e => e.Id == (choice.Voice?.Engine ?? DsOnly));

    /// <summary>The choice for a saved voice; one that is not listed (its engine was not started yet) is added.</summary>
    public ProsodyChoice Choice(TtsVoice? voice)
    {
        if (voice is null)
        {
            return DsOnlyChoice;
        }
        if (voices.FirstOrDefault(v => v.Voice == voice) is { } known)
        {
            return known;
        }
        var added = new ProsodyChoice(string.IsNullOrEmpty(voice.Label) ? voice.Engine : voice.Label, voice);
        voices.Add(added);
        if (engines.All(e => e.Id != voice.Engine))
        {
            BuildEngines();
            Changed?.Invoke();
        }
        return added;
    }

    /// <summary>The TTS voice that reads words of <paramref name="lang"/> in a line, after the automatic choice and the user's picks; null when the line has no TTS.</summary>
    public TtsVoice? VoiceFor(DiffTTS.Core.Voices.VoicePreset preset, LineSettings settings, string text, IReadOnlyCollection<string> voiceLanguages, int sentence, int run, string lang) =>
        settings.Prosody is null ? null : Resolve(settings.Apply(preset, text, voiceLanguages, engine.Catalog), sentence, run, lang);

    private static TtsVoice? Resolve(DiffTTS.Core.Voices.VoicePreset applied, int sentence, int run, string lang) => applied.Prosody.RhythmForRun(sentence, run, lang.Length > 0 ? lang : applied.Language);

    /// <summary>"Engine: voice" for a TTS voice, the way the pickers name it.</summary>
    public string DescribeVoice(TtsVoice voice)
    {
        var name = FindVoicevox(voice)?.Label ?? voices.FirstOrDefault(v => v.Voice == voice)?.Label ?? (string.IsNullOrEmpty(voice.Label) ? voice.Engine : voice.Label);
        var engineName = EngineLabel(voice.Engine);
        return name.StartsWith(engineName, StringComparison.OrdinalIgnoreCase) ? name : $"{engineName}: {name}";
    }

    /// <summary>Voices that can read <paramref name="lang"/>: the TTS models found that speak it, and the VOICEVOX styles for Japanese.</summary>
    public IReadOnlyList<ProsodyChoice> VoicesFor(string lang)
    {
        var speaking = engine.Catalog.Where(e => e.Speaks(lang)).Select(e => e.Voice).ToHashSet();
        return [.. voices.Where(v => v.Voice is not null && (speaking.Contains(v.Voice) || v.Voice.Engine == VoicevoxRunReader.Engine && lang == "ja"))];
    }

    /// <summary>Qwen3 vivian when it exists, else the first TTS voice, else DiffSinger alone.</summary>
    public ProsodyChoice Default() =>
        voices.FirstOrDefault(c => c.Voice?.Engine == ProsodyServices.QwenEngine && c.Voice.Voice == "vivian")
        ?? voices.FirstOrDefault(c => c.Voice?.Engine == ProsodyServices.QwenEngine)
        ?? voices.FirstOrDefault(c => c.Voice is not null && c.Voice.Engine != VoicevoxRunReader.Engine)
        ?? DsOnlyChoice;

    /// <summary>True once the engine listed its styles; saved voices of an engine that was not asked yet do not count.</summary>
    public bool VoicevoxReady { get; private set; }

    /// <summary>Asks the VOICEVOX engine for its voices (once); an engine that does not answer leaves the list empty.</summary>
    public Task LoadVoicevoxAsync() => voicevoxLoad ??= Task.Run(() =>
    {
        var entries = engine.AddVoicevox();
        foreach (var entry in entries)
        {
            // A saved voice is listed under a bare id until the engine names it.
            voices.RemoveAll(v => v.Voice is not null && SameVoicevoxStyle(v.Voice, entry.Voice));
            voices.Add(new ProsodyChoice(entry.Label, entry.Voice));
        }
        VoicevoxReady = entries.Count > 0;
    });

    /// <summary>The listed choice for the same engine style as <paramref name="voice"/> (speed is not part of the style).</summary>
    public ProsodyChoice? FindVoicevox(TtsVoice voice) => voices.FirstOrDefault(v => v.Voice is not null && SameVoicevoxStyle(v.Voice, voice));

    private static bool SameVoicevoxStyle(TtsVoice a, TtsVoice b) => a.Engine == VoicevoxRunReader.Engine && a.Engine == b.Engine && a.Model == b.Model && a.Speaker == b.Speaker;

    /// <summary>Lets the next <see cref="LoadVoicevoxAsync"/> ask again, after the engine was started.</summary>
    public void ForgetVoicevox()
    {
        voicevoxLoad = null;
        VoicevoxReady = false;
    }

    private static string EngineLabel(string id) => Strings.Get("Engine." + id) is var label && label != "Engine." + id ? label : id;
}
