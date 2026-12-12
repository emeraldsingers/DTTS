using CommunityToolkit.Mvvm.ComponentModel;
using DiffTTS.App.Services;
using DiffTTS.Core.Components;
using DiffTTS.Core.Onnx;

namespace DiffTTS.App.ViewModels;

public sealed record SideChoice(string Label, PanelSide Side)
{
    public override string ToString() => Label;
}

public sealed record RunnerChoice(string Label, OnnxRunner Runner)
{
    public override string ToString() => Label;
}

public sealed record ThemeChoice(string Label, AppTheme Theme)
{
    public override string ToString() => Label;
}

public sealed record UiLanguageChoice(string Label, AppLanguage Language)
{
    public override string ToString() => Label;
}

/// <summary>Editable copy of the app settings for the settings dialog.</summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppSettings original;

    public SettingsViewModel(AppSettings settings, VoicevoxController voicevox, ComponentManager components, Action toolsChanged, Action voicevoxStarted)
    {
        original = settings;
        Voicevox = new VoicevoxViewModel(voicevox, voicevoxStarted);
        Components = new ComponentsViewModel(components, () =>
        {
            toolsChanged();
            _ = Voicevox.RefreshAsync();
        }, voicevox.Stop);
        Sections = [Strings.Get("SettingsSection.General"), Strings.Get("SettingsSection.Render"), Strings.Get("SettingsSection.Engines"), Strings.Get("SettingsSection.Components")];
        Runners = [.. OnnxSessions.AvailableRunners.Select(r => new RunnerChoice(r.ToString().ToUpperInvariant(), r))];
        Sides = [Side(PanelSide.Left), Side(PanelSide.Right)];
        Themes = [new ThemeChoice(Strings.Get("Theme.Dark"), AppTheme.Dark), new ThemeChoice(Strings.Get("Theme.Light"), AppTheme.Light)];
        runner = Runners.FirstOrDefault(r => r.Runner == settings.Runner) ?? Runners[0];
        savedGpu = settings.GpuDevice;
        RefreshGpus();
        steps = settings.Steps;
        depth = settings.Depth;
        railSide = Sides.First(s => s.Side == settings.RailSide);
        inspectorSide = Sides.First(s => s.Side == settings.InspectorSide);
        showPortrait = settings.ShowPortrait;
        theme = Themes.First(t => t.Theme == settings.Theme);
        UiLanguages = [new(Strings.Get("Language.Auto"), AppLanguage.Auto), new(Strings.Get("Language.ru"), AppLanguage.Ru), new(Strings.Get("Language.en"), AppLanguage.En), new(Strings.Get("Language.uk"), AppLanguage.Uk)];
        uiLanguage = UiLanguages.First(l => l.Language == settings.Language);
    }

    public IReadOnlyList<string> Sections { get; }
    public VoicevoxViewModel Voicevox { get; }
    public ComponentsViewModel Components { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneral), nameof(IsRender), nameof(IsEngines), nameof(IsComponents))]
    private int section;

    public bool IsGeneral => Section == 0;
    public bool IsRender => Section == 1;
    public bool IsEngines => Section == 2;
    public bool IsComponents => Section == 3;

    public void Dispose() => Components.Dispose();

    public IReadOnlyList<UiLanguageChoice> UiLanguages { get; }

    [ObservableProperty]
    private UiLanguageChoice uiLanguage;

    public IReadOnlyList<RunnerChoice> Runners { get; }
    public IReadOnlyList<SideChoice> Sides { get; }
    public IReadOnlyList<ThemeChoice> Themes { get; }

    [ObservableProperty]
    private RunnerChoice runner;

    private int savedGpu;

    /// <summary>GPUs of the selected runner by name; empty for CPU.</summary>
    [ObservableProperty]
    private IReadOnlyList<GpuDevice> gpuDevices = [];

    [ObservableProperty]
    private GpuDevice? gpuDevice;

    public bool HasGpus => GpuDevices.Count > 0;

    partial void OnRunnerChanged(RunnerChoice value) => RefreshGpus();

    private void RefreshGpus()
    {
        GpuDevices = Runner is null ? [] : Core.Onnx.GpuDevices.For(Runner.Runner);
        GpuDevice = Core.Onnx.GpuDevices.Pick(GpuDevices, GpuDevice?.Index ?? savedGpu);
        OnPropertyChanged(nameof(HasGpus));
    }

    [ObservableProperty]
    private decimal? steps;

    [ObservableProperty]
    private double depth;

    [ObservableProperty]
    private SideChoice railSide;

    [ObservableProperty]
    private SideChoice inspectorSide;

    [ObservableProperty]
    private bool showPortrait;

    [ObservableProperty]
    private ThemeChoice theme;

    public AppSettings ToSettings() => original with
    {
        Runner = Runner.Runner,
        GpuDevice = GpuDevice?.Index ?? original.GpuDevice,
        Steps = Math.Max(1, (int)(Steps ?? 20)),
        Depth = Depth,
        RailSide = RailSide.Side,
        InspectorSide = InspectorSide.Side,
        ShowPortrait = ShowPortrait,
        Theme = Theme.Theme,
        Language = UiLanguage.Language,
    };

    private static SideChoice Side(PanelSide side) => new(Strings.Get("Side." + side), side);
}
