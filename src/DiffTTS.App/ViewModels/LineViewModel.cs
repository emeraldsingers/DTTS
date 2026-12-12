using CommunityToolkit.Mvvm.ComponentModel;
using DiffTTS.App.Services;
using DiffTTS.Core.Editing;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.App.ViewModels;

/// <summary>One line of the script: voice, text, per-line settings and its rendered audio.</summary>
public sealed partial class LineViewModel : ObservableObject
{
    private readonly ProsodyLibrary library;
    private bool syncingEngine;

    /// <summary>
    /// True while the inspector is moving from one line to another. The combo boxes of the inspector write their selection back to the line while they are rebound
    /// (a changed list clears or replaces it), and that must not change the engine, voice, language or color of a line the user did not touch.
    /// </summary>
    public bool WritesFrozen { get; set; }

    public LineViewModel(VoiceItem voice, ProsodyLibrary library)
    {
        this.library = library;
        this.voice = voice;
        color = voice.DefaultColor;
        language = LanguageChoices[0];
        prosody = library.DsOnlyChoice;
        engine = library.Engines[0];
        engineVoices = [];
        library.Changed += () => OnPropertyChanged(nameof(Engines));
    }

    public IReadOnlyList<EngineChoice> Engines => library.Engines;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Colors))]
    [NotifyPropertyChangedFor(nameof(LanguageChoices))]
    private VoiceItem voice;

    [ObservableProperty]
    private ColorItem? color;

    [ObservableProperty]
    private string text = "";

    [ObservableProperty]
    private LanguageChoice? language;

    /// <summary>Prosody engine; its voices are in <see cref="EngineVoices"/> and the picked one is <see cref="Prosody"/>.</summary>
    [ObservableProperty]
    private EngineChoice engine;

    [ObservableProperty]
    private IReadOnlyList<ProsodyChoice> engineVoices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEngineVoices))]
    private ProsodyChoice? prosody;

    [ObservableProperty]
    private bool isEngineLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEngineHint))]
    private string engineHint = "";

    public bool HasEngineHint => EngineHint.Length > 0;

    public bool HasEngineVoices => Engine.Id != ProsodyLibrary.DsOnly;

    [ObservableProperty]
    private double pitchShift;

    [ObservableProperty]
    private double range = 1;

    [ObservableProperty]
    private double speed = 1;

    [ObservableProperty]
    private double volume = 1;

    [ObservableProperty]
    private double pauseAfterMs = 400;

    /// <summary>Acoustic steps of this line; 0 uses the app default.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepsValue))]
    private decimal? steps = 0;

    /// <summary>Steps for a slider.</summary>
    public double StepsValue
    {
        get => (double)(Steps ?? 0);
        set => Steps = (decimal)Math.Round(value);
    }

    [ObservableProperty]
    private string status = "";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private bool isDragging;

    /// <summary>Languages of the words of the text, in order of appearance.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> languageBadges = [];

    /// <summary>Audio of the last render, or null when the line changed since.</summary>
    public LineAudio? Audio { get; private set; }

    private string? renderedKey;
    private (int Steps, double Depth) renderedDefaults;

    public IReadOnlyList<ColorItem> Colors => Voice.Colors;

    /// <summary>The languages the app offers; a voice only lists the ones its model has.</summary>
    private static readonly string[] OfferedLanguages = ["ja", "en", "ru", "zh"];

    /// <summary>"Auto" and the offered languages the voice has (all of the voice's own when it has none of them).</summary>
    public IReadOnlyList<LanguageChoice> LanguageChoices
    {
        get
        {
            var offered = OfferedLanguages.Where(l => Voice.Languages.Contains(l)).ToList();
            return [new((string?)null), .. (offered.Count > 0 ? offered : Voice.Languages).Select(l => new LanguageChoice(l))];
        }
    }

    /// <summary>TTS voices picked by hand for single runs of words ("sentence:run" to voice); they do not change the take by themselves, <see cref="MainViewModel.RetakeSentenceAsync"/> times the sentence again.</summary>
    public Dictionary<string, TtsVoice>? RunVoices { get; set; }

    /// <summary>The text the run voices were picked for; a different text has other runs, so the picks no longer apply.</summary>
    public string? RunVoicesText { get; set; }

    public void SetRunVoice(int sentence, int run, TtsVoice voice)
    {
        RunVoices = new Dictionary<string, TtsVoice>(RunVoices ?? []) { [DiffTTS.Core.Voices.PresetProsody.RunKey(sentence, run)] = voice };
        RunVoicesText = Text;
    }

    /// <summary>"Engine: voice" that reads words of a language in this line (empty code: the main language); null when the line is timed by DiffSinger alone.</summary>
    public string? VoiceLabelFor(int sentence, int run, string lang) =>
        library.VoiceFor(Voice.Preset, Settings, Text, Voice.Languages, sentence, run, lang) is { } voice ? library.DescribeVoice(voice) : null;

    /// <summary>The voices that can read a language, for the strip's menu.</summary>
    public IReadOnlyList<ProsodyChoice> VoiceChoicesFor(string lang) => library.VoicesFor(lang.Length > 0 ? lang : Language?.Code ?? Voice.Preset.Language);

    public LineSettings Settings => new()
    {
        Language = Language?.Code,
        Speaker = Color?.Speaker is { } s ? s.Replace('\\', '/').Split('/')[^1] : null,
        Prosody = Prosody?.Voice,
        RunVoices = RunVoices is { Count: > 0 } ? new Dictionary<string, TtsVoice>(RunVoices) : null,
        PitchShift = (float)PitchShift,
        Range = (float)Range,
        Speed = Speed,
        Volume = (float)Volume,
        PauseAfterMs = PauseAfterMs,
        Steps = Steps is > 0 ? (int)Steps : null,
    };

    private static readonly System.Text.Json.JsonSerializerOptions KeyOptions = Core.Voices.VoicePreset.JsonOptions;
    private int takeId;
    private int editVersion;

    /// <summary>What a TTS take depends on: text, voice, prosody source, language and speed. Anything else re-renders DiffSinger only.</summary>
    public string TakeKey() =>
        System.Text.Json.JsonSerializer.Serialize(new { Voice.Name, Text, Language = Language?.Code, Prosody = Prosody?.Voice, Speed }, KeyOptions);

    /// <summary>What decides the audio of a take: the take and its edits, color, pitch, range and steps. Volume and pause are applied at playback.</summary>
    public string RenderKey(int defaultSteps, double depth) =>
        System.Text.Json.JsonSerializer.Serialize(new { takeId, editVersion, Voice.Name, Color?.Speaker, PitchShift, Range, Steps, defaultSteps, depth }, KeyOptions);

    /// <summary>Timings of the line's sentences with the user's edits; null before the first render.</summary>
    public LineTake? Take { get; private set; }

    private string? takeKey;
    private IReadOnlyList<ProjectPhrase>? pendingPhrases;
    private float pendingShift;
    private string? pendingKey;

    /// <summary>The render in progress, if any.</summary>
    public Task<bool>? RenderTask { get; set; }

    /// <summary>Raised after the user edited the take (boundaries, phonemes, pitch).</summary>
    public event EventHandler? EditsChanged;

    public bool HasCurrentTake => Take is not null && takeKey == TakeKey();

    /// <summary>A take saved in a script that still fits the line.</summary>
    public bool CanRestore => Take is null && pendingPhrases is not null && pendingKey == TakeKey();

    public bool IsRendered(int defaultSteps, double depth) => Audio is not null && HasCurrentTake && renderedKey == RenderKey(defaultSteps, depth);

    /// <summary>What the last render was made with; saved in the script.</summary>
    public LineRenderInfo? LastRender { get; set; }

    public void SetAudio(LineAudio audio, string key, (int Steps, double Depth) defaults)
    {
        LastRender = new LineRenderInfo(Voice.Name, Voice.Preset.Models.Acoustic, Prosody?.Voice, Steps is > 0 ? (int)Steps : defaults.Steps, defaults.Depth,
            typeof(LineViewModel).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).FirstOrDefault() is System.Reflection.AssemblyInformationalVersionAttribute v ? v.InformationalVersion : null, DateTimeOffset.UtcNow);
        Audio = audio;
        OnPropertyChanged(nameof(Audio));
        renderedKey = key;
        renderedDefaults = defaults;
        Status = Strings.Format("Status.Rendered", audio.Seconds);
    }

    public void SetTake(LineTake take)
    {
        Take = take;
        PhraseStates = null;
        takeKey = TakeKey();
        takeId++;
        editVersion = 0;
        pendingPhrases = null;
        OnPropertyChanged(nameof(Take));
    }

    /// <summary>Remembers phrases read from a script until the first render needs them.</summary>
    public void SetPending(IReadOnlyList<ProjectPhrase> phrases, float pitchShift)
    {
        pendingPhrases = phrases;
        pendingShift = pitchShift;
        pendingKey = TakeKey();
    }

    public (IReadOnlyList<ProjectPhrase> Phrases, float PitchShift)? PendingTake => CanRestore ? (pendingPhrases!, pendingShift) : null;

    /// <summary>The take as saved in a script: the current one, or one that was loaded and not used yet; null when the line changed since.</summary>
    public (IReadOnlyList<ProjectPhrase> Phrases, float PitchShift)? SavedTake =>
        HasCurrentTake ? ([.. Take!.Phrases.Select(ProjectPhrase.From)], Take.PitchShift) : PendingTake;

    /// <summary>Render state of each sentence of the take, for the strip above the editor; null before a render.</summary>
    [ObservableProperty]
    private IReadOnlyList<PhraseState>? phraseStates;

    /// <summary>Marks one sentence while a render goes through them.</summary>
    public void SetPhraseState(int index, PhraseState state)
    {
        var count = Take?.Phrases.Count ?? 0;
        var states = (PhraseStates ?? []).Concat(Enumerable.Repeat(PhraseState.Pending, count)).Take(count).ToArray();
        if (index >= 0 && index < states.Length)
        {
            states[index] = state;
            PhraseStates = states;
        }
    }

    /// <summary>Replaces the sentences of the take after an edit; the audio is stale until the next render.</summary>
    public void Edit(IReadOnlyList<TimedPhrase> phrases)
    {
        if (Take is null)
        {
            return;
        }
        // A sentence that changed is waiting for a render again; the others keep their audio.
        var before = Take.Phrases;
        PhraseStates = [.. phrases.Select((p, i) => i < before.Count && ReferenceEquals(p, before[i]) && PhraseStates is { } old && i < old.Count ? old[i] : PhraseState.Pending)];
        Take = Take with { Phrases = phrases };
        editVersion++;
        OnPropertyChanged(nameof(Take));
        Status = Strings.Get("Status.Changed");
        EditsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Drops the take so the next render asks the TTS again.</summary>
    public void Invalidate()
    {
        Take = null;
        pendingPhrases = null;
        OnPropertyChanged(nameof(Take));
        Status = Strings.Get("Status.Changed");
    }

    public void CopySettingsFrom(LineViewModel other)
    {
        Language = other.Language;
        Prosody = other.Prosody;
        RunVoices = other.RunVoices is null ? null : new Dictionary<string, TtsVoice>(other.RunVoices);
        PitchShift = other.PitchShift;
        Range = other.Range;
        Speed = other.Speed;
        Volume = other.Volume;
        PauseAfterMs = other.PauseAfterMs;
        Steps = other.Steps;
    }

    partial void OnVoiceChanged(VoiceItem value)
    {
        Color = value.DefaultColor;
        Language = LanguageChoices.FirstOrDefault(c => c.Code == Language?.Code) ?? LanguageChoices[0];
        UpdateBadges();
        MarkChanged();
    }

    partial void OnTextChanged(string value)
    {
        UpdateBadges();
        MarkChanged();
    }

    private void UpdateBadges()
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            LanguageBadges = [];
            return;
        }
        var voiceLanguages = Voice.Languages;
        var primary = Language?.Code ?? ScriptLanguage.GuessPrimary(Text, voiceLanguages, voiceLanguages.Count > 0 ? voiceLanguages[0] : "en");
        var hasKana = ScriptLanguage.HasKana(Text);
        LanguageBadges = [.. TextSplitter.Split(Text).SelectMany(s => s.Tokens).Where(t => t.Kind == TokenKind.Word)
            .Select(t => t.Lang ?? ScriptLanguage.Detect(t.Text, primary, hasKana)).Distinct().Select(l => l.ToUpperInvariant())];
    }

    // A combo box writes null to its source while its items are being replaced; the line keeps the previous choice.
    partial void OnColorChanged(ColorItem? oldValue, ColorItem? newValue)
    {
        if (WritesFrozen && oldValue is not null)
        {
            Color = oldValue;
            return;
        }
        if (newValue is null && oldValue is not null)
        {
            Color = oldValue;
            return;
        }
        MarkChanged();
    }

    partial void OnProsodyChanged(ProsodyChoice? oldValue, ProsodyChoice? newValue)
    {
        if (WritesFrozen && !syncingEngine && oldValue is not null)
        {
            Prosody = oldValue;
            return;
        }
        if (newValue is null && oldValue is not null && !syncingEngine)
        {
            Prosody = oldValue;
            return;
        }
        if (newValue is not null && !syncingEngine)
        {
            var owner = library.EngineOf(newValue);
            if (owner != Engine)
            {
                SetEngine(owner, newValue);
            }
        }
        MarkChanged();
    }

    partial void OnEngineChanged(EngineChoice? oldValue, EngineChoice newValue)
    {
        if (WritesFrozen && !syncingEngine && oldValue is not null)
        {
            Engine = oldValue;
            return;
        }
        var value = newValue;
        if (!syncingEngine)
        {
            SetEngine(value, null);
        }
        OnPropertyChanged(nameof(HasEngineVoices));
    }

    private void SetEngine(EngineChoice value, ProsodyChoice? keep)
    {
        syncingEngine = true;
        try
        {
            Engine = value;
            EngineVoices = value.Id == ProsodyLibrary.DsOnly ? [] : library.VoicesOf(value.Id);
            Prosody = keep ?? (value.Id == ProsodyLibrary.DsOnly ? library.DsOnlyChoice : EngineVoices.Count > 0 ? EngineVoices[0] : null);
            EngineHint = "";
        }
        finally
        {
            syncingEngine = false;
        }
        OnPropertyChanged(nameof(HasEngineVoices));
        if (ProsodyLibrary.IsVoicevox(value) && !library.VoicevoxReady)
        {
            _ = LoadVoicevoxAsync(value);
        }
    }

    /// <summary>Looks for the VOICEVOX engine only now that somebody picked it.</summary>
    private async Task LoadVoicevoxAsync(EngineChoice picked)
    {
        IsEngineLoading = true;
        EngineHint = Strings.Get("Engine.Loading");
        await library.LoadVoicevoxAsync();
        IsEngineLoading = false;
        if (Engine != picked)
        {
            return;
        }
        var voices = library.VoicesOf(picked.Id);
        if (voices.Count == 0)
        {
            library.ForgetVoicevox();
            EngineHint = Strings.Get("Engine.NoVoicevox");
            return;
        }
        EngineHint = "";
        EngineVoices = voices;
        syncingEngine = true;
        Prosody = Prosody?.Voice is { } current && library.FindVoicevox(current) is { } same ? same : voices[0];
        syncingEngine = false;
    }

    partial void OnLanguageChanged(LanguageChoice? oldValue, LanguageChoice? newValue)
    {
        if (WritesFrozen && oldValue is not null)
        {
            Language = oldValue;
            return;
        }
        if (newValue is null && oldValue is not null)
        {
            Language = oldValue;
            return;
        }
        UpdateBadges();
        MarkChanged();
    }

    partial void OnPitchShiftChanged(double value) => MarkChanged();

    partial void OnRangeChanged(double value) => MarkChanged();

    partial void OnSpeedChanged(double value) => MarkChanged();

    partial void OnStepsChanged(decimal? value) => MarkChanged();

    private void MarkChanged()
    {
        // Controls write back values while they are rebound (a combo box clears its selection when its items change), so the status follows the keys both ways.
        if (Audio is not null && !IsBusy)
        {
            Status = IsRendered(renderedDefaults.Steps, renderedDefaults.Depth) ? Strings.Format("Status.Rendered", Audio.Seconds) : Strings.Get("Status.Changed");
        }
    }
}
