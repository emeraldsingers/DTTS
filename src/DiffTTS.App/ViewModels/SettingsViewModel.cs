using CommunityToolkit.Mvvm.ComponentModel;
using DiffTTS.App.Services;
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

/// <summary>Editable copy of the app settings for the settings dialog.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings original;

    public SettingsViewModel(AppSettings settings)
    {
        original = settings;
        Runners = [.. OnnxSessions.AvailableRunners.Select(r => new RunnerChoice(r.ToString().ToUpperInvariant(), r))];
        Sides = [Side(PanelSide.Left), Side(PanelSide.Right)];
        Themes = [new ThemeChoice(Strings.Get("Theme.Dark"), AppTheme.Dark), new ThemeChoice(Strings.Get("Theme.Light"), AppTheme.Light)];
        runner = Runners.FirstOrDefault(r => r.Runner == settings.Runner) ?? Runners[0];
        gpuDevice = settings.GpuDevice;
        steps = settings.Steps;
        depth = settings.Depth;
        railSide = Sides.First(s => s.Side == settings.RailSide);
        inspectorSide = Sides.First(s => s.Side == settings.InspectorSide);
        showPortrait = settings.ShowPortrait;
        theme = Themes.First(t => t.Theme == settings.Theme);
    }

    public IReadOnlyList<RunnerChoice> Runners { get; }
    public IReadOnlyList<SideChoice> Sides { get; }
    public IReadOnlyList<ThemeChoice> Themes { get; }

    [ObservableProperty]
    private RunnerChoice runner;

    [ObservableProperty]
    private decimal? gpuDevice;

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
        GpuDevice = (int)(GpuDevice ?? 0),
        Steps = Math.Max(1, (int)(Steps ?? 20)),
        Depth = Depth,
        RailSide = RailSide.Side,
        InspectorSide = InspectorSide.Side,
        ShowPortrait = ShowPortrait,
        Theme = Theme.Theme,
    };

    private static SideChoice Side(PanelSide side) => new(Strings.Get("Side." + side), side);
}
