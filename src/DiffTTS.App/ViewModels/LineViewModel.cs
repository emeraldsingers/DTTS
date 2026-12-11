using CommunityToolkit.Mvvm.ComponentModel;
using DiffTTS.App.Services;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.App.ViewModels;

/// <summary>One line of the script: voice, text, per-line settings and its rendered audio.</summary>
public sealed partial class LineViewModel : ObservableObject
{
    public LineViewModel(VoiceItem voice)
    {
        this.voice = voice;
        color = voice.DefaultColor;
        language = LanguageChoices[0];
    }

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

    [ObservableProperty]
    private ProsodyChoice? prosody;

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
    private decimal? steps = 0;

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

    /// <summary>"Auto" and the languages of the voice.</summary>
    public IReadOnlyList<LanguageChoice> LanguageChoices => [new(Strings.Get("Lang.auto"), null), .. Voice.Languages.Select(l => new LanguageChoice(Strings.Get("Lang." + l) is var name && name != "Lang." + l ? name : l, l))];

    public LineSettings Settings => new()
    {
        Language = Language?.Code,
        Speaker = Color?.Speaker is { } s ? s.Replace('\\', '/').Split('/')[^1] : null,
        Prosody = Prosody?.Voice,
        PitchShift = (float)PitchShift,
        Range = (float)Range,
        Speed = Speed,
        Volume = (float)Volume,
        PauseAfterMs = PauseAfterMs,
        Steps = Steps is > 0 ? (int)Steps : null,
    };

    /// <summary>What decides the sound of the line; volume and pause are applied at playback and do not need a new render.</summary>
    public string RenderKey(int defaultSteps, double depth) =>
        System.Text.Json.JsonSerializer.Serialize(new { Voice.Name, Text, Settings = Settings with { Volume = 1, PauseAfterMs = 0 }, defaultSteps, depth }, Core.Voices.VoicePreset.JsonOptions);

    public bool IsRendered(int defaultSteps, double depth) => Audio is not null && renderedKey == RenderKey(defaultSteps, depth);

    public void SetAudio(LineAudio audio, string key, (int Steps, double Depth) defaults)
    {
        Audio = audio;
        renderedKey = key;
        renderedDefaults = defaults;
        Status = Strings.Format("Status.Rendered", audio.Seconds);
    }

    public void CopySettingsFrom(LineViewModel other)
    {
        Language = other.Language;
        Prosody = other.Prosody;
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

    partial void OnColorChanged(ColorItem? value) => MarkChanged();

    partial void OnProsodyChanged(ProsodyChoice? value) => MarkChanged();

    partial void OnLanguageChanged(LanguageChoice? value)
    {
        UpdateBadges();
        MarkChanged();
    }

    partial void OnPitchShiftChanged(double value) => MarkChanged();

    partial void OnRangeChanged(double value) => MarkChanged();

    partial void OnSpeedChanged(double value) => MarkChanged();

    partial void OnStepsChanged(decimal? value) => MarkChanged();

    private void MarkChanged()
    {
        // Controls write back equal values (a number box re-sends 0), so only a different render key counts as a change.
        if (Audio is not null && !IsBusy && RenderKey(renderedDefaults.Steps, renderedDefaults.Depth) != renderedKey)
        {
            Status = Strings.Get("Status.Changed");
        }
    }
}
