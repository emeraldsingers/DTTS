using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Serilog;

namespace DiffTTS.Core.Prosody;

/// <summary>A voice style of the VOICEVOX engine: the id goes to the engine as "speaker".</summary>
public sealed record VoicevoxStyle(int Id, string Speaker, string Style)
{
    public string Name => $"{Speaker} / {Style}";
}

/// <summary>The engine process, as far as <see cref="VoicevoxEngineHost"/> needs to know it.</summary>
public interface IEngineProcess : IDisposable
{
    bool HasExited { get; }

    /// <summary>Last lines the process printed, for error messages.</summary>
    string Output { get; }

    /// <summary>Ends the process and its children.</summary>
    void Terminate();
}

/// <summary>
/// Makes sure a VOICEVOX engine answers at a URL. When nothing does and an engine executable is configured, the host starts it
/// (--port taken from the URL), waits for /version and stops it on <see cref="Dispose"/>. An engine somebody else started is never stopped.
/// </summary>
public sealed class VoicevoxEngineHost : IDisposable
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private readonly string? executable;
    private readonly HttpClient http;
    private readonly bool ownsHttp;
    private readonly Func<ProcessStartInfo, IEngineProcess> launcher;
    private readonly TimeSpan startTimeout;
    private readonly TimeSpan pollInterval;
    private readonly SemaphoreSlim gate = new(1, 1);
    private IEngineProcess? process;
    private string? startedUrl;

    /// <param name="executable">Engine executable (run / run.exe); null when none is installed.</param>
    /// <param name="launcher">Starts the process; replaced in tests.</param>
    public VoicevoxEngineHost(string? executable, HttpClient? http = null, Func<ProcessStartInfo, IEngineProcess>? launcher = null, TimeSpan? startTimeout = null, TimeSpan? pollInterval = null)
    {
        this.executable = executable;
        ownsHttp = http is null;
        this.http = http ?? new HttpClient();
        this.launcher = launcher ?? EngineProcess.Start;
        this.startTimeout = startTimeout ?? TimeSpan.FromMinutes(3);
        this.pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    /// <summary>True while this host runs an engine it started.</summary>
    public bool StartedByUs => process is { HasExited: false };

    public void EnsureRunning(string url) => EnsureRunningAsync(url).GetAwaiter().GetResult();

    public async Task EnsureRunningAsync(string url, CancellationToken ct = default)
    {
        var uri = new Uri(url);
        await gate.WaitAsync(ct);
        try
        {
            if (await ProbeAsync(uri, ct))
            {
                return;
            }
            if (process is { HasExited: false } && startedUrl == uri.AbsoluteUri)
            {
                await WaitUntilReadyAsync(uri, process, ct);
                return;
            }
            Start(uri);
            await WaitUntilReadyAsync(uri, process!, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Styles of every VOICEVOX voice, starting the engine first when needed.</summary>
    public async Task<IReadOnlyList<VoicevoxStyle>> StylesAsync(string url, CancellationToken ct = default)
    {
        await EnsureRunningAsync(url, ct);
        var json = await http.GetStringAsync($"{url.TrimEnd('/')}/speakers", ct);
        return ParseStyles(JsonNode.Parse(json) ?? throw new InvalidDataException("VOICEVOX returned no speakers."));
    }

    public static IReadOnlyList<VoicevoxStyle> ParseStyles(JsonNode speakers) =>
        [.. speakers.AsArray().SelectMany(s => s!["styles"]!.AsArray().Select(style =>
            new VoicevoxStyle(style!["id"]!.GetValue<int>(), s["name"]!.GetValue<string>(), style["name"]!.GetValue<string>())))];

    /// <summary>Arguments that start the engine on the host and port of <paramref name="uri"/>.</summary>
    public static IReadOnlyList<string> Arguments(Uri uri) => ["--host", uri.HostNameType == UriHostNameType.IPv4 || uri.HostNameType == UriHostNameType.IPv6 ? uri.Host.Trim('[', ']') : "127.0.0.1", "--port", uri.Port.ToString(CultureInfo.InvariantCulture)];

    private void Start(Uri uri)
    {
        process?.Dispose();
        process = null;
        if (executable is null || !File.Exists(executable))
        {
            throw new InvalidOperationException(
                $"VOICEVOX does not answer at {uri} and no engine is installed. Install one with `difftts deps install voicevox-linux-cpu` (or the Windows variant), set voicevoxEngine in settings.json, or start the engine yourself.");
        }
        if (!IsLocal(uri))
        {
            throw new InvalidOperationException($"VOICEVOX does not answer at {uri}, and DiffTTS only starts an engine for a local address.");
        }
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var argument in Arguments(uri))
        {
            start.ArgumentList.Add(argument);
        }
        Log.Information("Starting VOICEVOX engine {Executable} on port {Port}.", executable, uri.Port);
        process = launcher(start);
        startedUrl = uri.AbsoluteUri;
    }

    private async Task WaitUntilReadyAsync(Uri uri, IEngineProcess engine, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(startTimeout);
        try
        {
            while (true)
            {
                if (engine.HasExited)
                {
                    throw new InvalidOperationException($"The VOICEVOX engine exited while starting.{Environment.NewLine}{engine.Output}");
                }
                if (await ProbeAsync(uri, timeout.Token))
                {
                    Log.Information("VOICEVOX engine is ready at {Url}.", uri);
                    return;
                }
                await Task.Delay(pollInterval, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Stop();
            throw new InvalidOperationException($"The VOICEVOX engine did not answer at {uri} within {startTimeout.TotalSeconds:F0} s.{Environment.NewLine}{engine.Output}");
        }
    }

    /// <summary>True when an engine answers at <paramref name="url"/>, whoever started it.</summary>
    public Task<bool> IsAnsweringAsync(string url, CancellationToken ct = default) => ProbeAsync(new Uri(url), ct);

    private async Task<bool> ProbeAsync(Uri baseUri, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ProbeTimeout);
        try
        {
            using var response = await http.GetAsync(new Uri(baseUri, "/version"), limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static bool IsLocal(Uri uri) => uri.IsLoopback;

    /// <summary>Ends the engine this host started; an engine somebody else started is left alone.</summary>
    public void Stop()
    {
        if (process is null)
        {
            return;
        }
        try
        {
            process.Terminate();
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        process.Dispose();
        process = null;
    }

    private void OnProcessExit(object? sender, EventArgs e) => Stop();

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        Stop();
        gate.Dispose();
        if (ownsHttp)
        {
            http.Dispose();
        }
    }
}

/// <summary>The engine as a child process; its output is drained so the pipes never fill up.</summary>
internal sealed class EngineProcess : IEngineProcess
{
    private readonly Process process;
    private readonly Queue<string> tail = new();

    private EngineProcess(Process process)
    {
        this.process = process;
        process.OutputDataReceived += (_, e) => Keep(e.Data);
        process.ErrorDataReceived += (_, e) => Keep(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public static IEngineProcess Start(ProcessStartInfo info)
    {
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.RedirectStandardInput = false;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        return new EngineProcess(Process.Start(info) ?? throw new InvalidOperationException($"Could not start {info.FileName}."));
    }

    public bool HasExited => process.HasExited;

    public string Output
    {
        get
        {
            lock (tail)
            {
                return string.Join(Environment.NewLine, tail);
            }
        }
    }

    public void Terminate()
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
    }

    private void Keep(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }
        lock (tail)
        {
            tail.Enqueue(line);
            if (tail.Count > 20)
            {
                tail.Dequeue();
            }
        }
    }

    public void Dispose() => process.Dispose();
}
