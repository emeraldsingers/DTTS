using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiffTTS.App.Services;
using Serilog;

namespace DiffTTS.App.ViewModels;

/// <summary>The VOICEVOX page of the settings: state of the engine and a button that starts or stops it.</summary>
public sealed partial class VoicevoxViewModel : ObservableObject
{
    private readonly VoicevoxController controller;
    private readonly Action onStarted;
    private EngineState state;

    public VoicevoxViewModel(VoicevoxController controller, Action onStarted)
    {
        this.controller = controller;
        this.onStarted = onStarted;
        _ = RefreshAsync();
    }

    public string Url => controller.Url;

    [ObservableProperty]
    private string stateText = "";

    [ObservableProperty]
    private string error = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))]
    private bool isBusy;

    public bool CanStart => !IsBusy && state == EngineState.Stopped;
    public bool CanStop => !IsBusy && state == EngineState.Running && controller.StartedByUs;
    public bool IsMissing => state == EngineState.NotInstalled;

    [RelayCommand]
    public async Task RefreshAsync()
    {
        state = await controller.StateAsync();
        StateText = state switch
        {
            EngineState.NotInstalled => Strings.Get("Voicevox.NotInstalled"),
            EngineState.Stopped => Strings.Get("Voicevox.Stopped"),
            EngineState.Starting => Strings.Get("Voicevox.Starting"),
            _ => Strings.Get(controller.StartedByUs ? "Voicevox.RunningOurs" : "Voicevox.RunningOther"),
        };
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(IsMissing));
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        Error = "";
        IsBusy = true;
        StateText = Strings.Get("Voicevox.Starting");
        try
        {
            await controller.StartAsync();
            onStarted();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or HttpRequestException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            Log.Error(e, "Could not start VOICEVOX");
            Error = e.Message;
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task Stop()
    {
        controller.Stop();
        await RefreshAsync();
    }
}
