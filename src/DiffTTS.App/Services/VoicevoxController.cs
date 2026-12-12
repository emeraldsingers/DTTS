using DiffTTS.Core.Prosody;

namespace DiffTTS.App.Services;

public enum EngineState
{
    /// <summary>No engine executable is set up; install the component first.</summary>
    NotInstalled,
    Stopped,
    Starting,
    Running,
}

/// <summary>Starts and stops the VOICEVOX engine on request from the settings. An engine somebody else started is reported as running but is never stopped.</summary>
public sealed class VoicevoxController(Func<ToolPaths> paths) : IDisposable
{
    private VoicevoxEngineHost? host;
    private string? hostExecutable;
    private bool starting;

    public string Url => paths().Voicevox ?? VoicevoxRunReader.DefaultUrl;

    /// <summary>The engine executable when it exists on disk.</summary>
    public string? Executable => paths().VoicevoxEngine is { } path && File.Exists(path) ? path : null;

    public bool StartedByUs => host?.StartedByUs == true;

    public async Task<EngineState> StateAsync(CancellationToken ct = default)
    {
        if (starting)
        {
            return EngineState.Starting;
        }
        if (await Host().IsAnsweringAsync(Url, ct))
        {
            return EngineState.Running;
        }
        return Executable is null ? EngineState.NotInstalled : EngineState.Stopped;
    }

    /// <summary>Starts the engine and returns once it answers; throws with the engine's output when it does not.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        starting = true;
        try
        {
            await Host().EnsureRunningAsync(Url, ct);
        }
        finally
        {
            starting = false;
        }
    }

    public void Stop() => host?.Stop();

    public void Dispose() => host?.Dispose();

    /// <summary>The host follows the executable from settings.json, which changes when the component is installed.</summary>
    private VoicevoxEngineHost Host()
    {
        var executable = Executable;
        if (host is null || executable != hostExecutable)
        {
            host?.Dispose();
            host = new VoicevoxEngineHost(executable);
            hostExecutable = executable;
        }
        return host;
    }
}
