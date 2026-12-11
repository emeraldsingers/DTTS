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

/// <summary>Editable copy of the app settings for the settings dialog.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings original;

    public SettingsViewModel(AppSettings settings)
    {
        original = settings;
        Runners = [.. OnnxSessions.AvailableRunners.Select(r => new RunnerChoice(r.ToString().ToUpperInvariant(), r))];
        ParameterSides = [Side(PanelSide.Left), Side(PanelSide.Right)];
        PortraitSides = [Side(PanelSide.Left), Side(PanelSide.Right), Side(PanelSide.Hidden)];
        runner = Runners.FirstOrDefault(r => r.Runner == settings.Runner) ?? Runners[0];
        gpuDevice = settings.GpuDevice;
        steps = settings.Steps;
        depth = settings.Depth;
        parametersSide = ParameterSides.First(s => s.Side == settings.ParametersSide);
        portraitSide = PortraitSides.First(s => s.Side == settings.PortraitSide);
    }

    public IReadOnlyList<RunnerChoice> Runners { get; }
    public IReadOnlyList<SideChoice> ParameterSides { get; }
    public IReadOnlyList<SideChoice> PortraitSides { get; }

    [ObservableProperty]
    private RunnerChoice runner;

    [ObservableProperty]
    private decimal? gpuDevice;

    [ObservableProperty]
    private decimal? steps;

    [ObservableProperty]
    private double depth;

    [ObservableProperty]
    private SideChoice parametersSide;

    [ObservableProperty]
    private SideChoice portraitSide;

    public AppSettings ToSettings() => original with
    {
        Runner = Runner.Runner,
        GpuDevice = (int)(GpuDevice ?? 0),
        Steps = Math.Max(1, (int)(Steps ?? 20)),
        Depth = Depth,
        ParametersSide = ParametersSide.Side,
        PortraitSide = PortraitSide.Side,
    };

    private static SideChoice Side(PanelSide side) => new(Strings.Get("Side." + side), side);
}
