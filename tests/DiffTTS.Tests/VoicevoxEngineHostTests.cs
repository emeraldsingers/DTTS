using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Tests.Components;

namespace DiffTTS.Tests;

public class VoicevoxEngineHostTests
{
    private const string Url = "http://127.0.0.1:50021";

    /// <summary>Stands in for the engine: /version answers once the fake process is "ready".</summary>
    private sealed class FakeEngine : HttpMessageHandler
    {
        public bool Listening { get; set; }

        public int Probes { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Probes++;
            if (!Listening)
            {
                throw new HttpRequestException("connection refused");
            }
            return Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/version" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("\"0.26.2\"") },
                "/speakers" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                    [{"name":"Zundamon","styles":[{"name":"Normal","id":3},{"name":"Sweet","id":1}]},{"name":"Metan","styles":[{"name":"Normal","id":2}]}]
                    """) },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }
    }

    private sealed class FakeProcess(FakeEngine engine, int readyAfterPolls) : IEngineProcess
    {
        public bool HasExited { get; set; }

        public string Output { get; set; } = "";

        public bool Terminated { get; private set; }

        public void Terminate()
        {
            Terminated = true;
            HasExited = true;
            engine.Listening = false;
        }

        public void Poll()
        {
            if (!HasExited && engine.Probes >= readyAfterPolls)
            {
                engine.Listening = true;
            }
        }

        public void Dispose()
        {
        }
    }

    private sealed class Rig : IDisposable
    {
        public Rig(int readyAfterPolls = 3, TimeSpan? timeout = null)
        {
            Executable = Path.Combine(Dir.Path, "run");
            File.WriteAllText(Executable, "#!/bin/sh");
            Engine = new FakeEngine();
            Host = new VoicevoxEngineHost(Executable, new HttpClient(Engine), start =>
            {
                Started.Add(start);
                Process = new FakeProcess(Engine, Engine.Probes + readyAfterPolls);
                // The engine comes up while the host polls: flip it on after a few probes.
                _ = Task.Run(async () =>
                {
                    while (Process is { HasExited: false, Terminated: false } p && !Engine.Listening)
                    {
                        p.Poll();
                        await Task.Delay(1);
                    }
                });
                return Process;
            }, timeout ?? TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(5));
        }

        public TempDir Dir { get; } = new();

        public string Executable { get; }

        public FakeEngine Engine { get; }

        public VoicevoxEngineHost Host { get; }

        public List<ProcessStartInfo> Started { get; } = [];

        public FakeProcess? Process { get; private set; }

        public void Dispose()
        {
            Host.Dispose();
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task StartsTheEngineWithThePortOfTheUrlAndWaitsForVersion()
    {
        using var rig = new Rig();

        await rig.Host.EnsureRunningAsync("http://127.0.0.1:50555");

        var start = Assert.Single(rig.Started);
        Assert.Equal(rig.Executable, start.FileName);
        Assert.Equal(["--host", "127.0.0.1", "--port", "50555"], start.ArgumentList);
        Assert.Equal(rig.Dir.Path, start.WorkingDirectory);
        Assert.True(rig.Engine.Listening);
        Assert.True(rig.Host.StartedByUs);
    }

    [Fact]
    public async Task DoesNotStartAnythingWhenTheEngineAlreadyAnswers()
    {
        using var rig = new Rig();
        rig.Engine.Listening = true;

        await rig.Host.EnsureRunningAsync(Url);
        await rig.Host.EnsureRunningAsync(Url);

        Assert.Empty(rig.Started);
        Assert.False(rig.Host.StartedByUs);
    }

    [Fact]
    public async Task StartsOnlyOnceForRepeatedCalls()
    {
        using var rig = new Rig();
        await rig.Host.EnsureRunningAsync(Url);
        await rig.Host.EnsureRunningAsync(Url);
        Assert.Single(rig.Started);
    }

    [Fact]
    public async Task DisposeStopsAnEngineItStarted()
    {
        var rig = new Rig();
        await rig.Host.EnsureRunningAsync(Url);
        var process = rig.Process!;

        rig.Dispose();

        Assert.True(process.Terminated);
    }

    [Fact]
    public async Task StopEndsTheEngineItStartedAndTheProbeSeesIt()
    {
        using var rig = new Rig();
        Assert.False(await rig.Host.IsAnsweringAsync(Url));
        await rig.Host.EnsureRunningAsync(Url);
        Assert.True(await rig.Host.IsAnsweringAsync(Url));

        rig.Host.Stop();

        Assert.True(rig.Process!.Terminated);
        Assert.False(rig.Host.StartedByUs);
        Assert.False(await rig.Host.IsAnsweringAsync(Url));
    }

    [Fact]
    public async Task StopLeavesAnEngineStartedByTheUserAlone()
    {
        using var rig = new Rig();
        rig.Engine.Listening = true;
        await rig.Host.EnsureRunningAsync(Url);
        rig.Host.Stop();
        Assert.True(rig.Engine.Listening);
    }

    [Fact]
    public async Task DisposeLeavesAnEngineStartedByTheUserAlone()
    {
        var rig = new Rig();
        rig.Engine.Listening = true;
        await rig.Host.EnsureRunningAsync(Url);
        rig.Dispose();
        Assert.True(rig.Engine.Listening);
        Assert.Null(rig.Process);
    }

    [Fact]
    public async Task StartsAgainAfterTheEngineDied()
    {
        using var rig = new Rig();
        await rig.Host.EnsureRunningAsync(Url);
        rig.Process!.Terminate();

        await rig.Host.EnsureRunningAsync(Url);

        Assert.Equal(2, rig.Started.Count);
        Assert.True(rig.Engine.Listening);
    }

    [Fact]
    public async Task ReportsTheEnginesOutputWhenItExitsWhileStarting()
    {
        using var rig = new Rig(readyAfterPolls: 10_000);
        var task = rig.Host.EnsureRunningAsync(Url);
        while (rig.Process is null)
        {
            await Task.Delay(1);
        }
        rig.Process.Output = "error: model files missing";
        rig.Process.HasExited = true;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => task);

        Assert.Contains("exited while starting", error.Message, StringComparison.Ordinal);
        Assert.Contains("model files missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GivesUpAndStopsTheEngineWhenItNeverAnswers()
    {
        using var rig = new Rig(readyAfterPolls: 1_000_000, timeout: TimeSpan.FromMilliseconds(150));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Host.EnsureRunningAsync(Url));

        Assert.Contains("did not answer", error.Message, StringComparison.Ordinal);
        Assert.True(rig.Process!.Terminated);
    }

    [Fact]
    public async Task ExplainsHowToInstallWhenNoEngineIsConfigured()
    {
        using var host = new VoicevoxEngineHost(null, new HttpClient(new FakeEngine()), pollInterval: TimeSpan.FromMilliseconds(5));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.EnsureRunningAsync(Url));
        Assert.Contains("deps install voicevox", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARemoteUrlIsNeverStartedLocally()
    {
        using var rig = new Rig();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Host.EnsureRunningAsync("http://192.0.2.10:50021"));
        Assert.Contains("local address", error.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Started);
    }

    [Fact]
    public async Task ListsStylesStartingTheEngineFirst()
    {
        using var rig = new Rig();

        var styles = await rig.Host.StylesAsync(Url);

        Assert.Single(rig.Started);
        Assert.Equal([(3, "Zundamon / Normal"), (1, "Zundamon / Sweet"), (2, "Metan / Normal")], styles.Select(s => (s.Id, s.Name)));
    }

    [Fact]
    public void ParsesTheSpeakersResponse()
    {
        var styles = VoicevoxEngineHost.ParseStyles(JsonNode.Parse("""[{"name":"A","styles":[{"name":"x","id":5}]}]""")!);
        Assert.Equal(new VoicevoxStyle(5, "A", "x"), styles.Single());
    }

    [Fact]
    public void BuildsArgumentsFromTheUrl()
    {
        Assert.Equal(["--host", "127.0.0.1", "--port", "50021"], VoicevoxEngineHost.Arguments(new Uri("http://localhost:50021")));
        Assert.Equal(["--host", "127.0.0.1", "--port", "8080"], VoicevoxEngineHost.Arguments(new Uri("http://127.0.0.1:8080/")));
    }

    [Fact]
    public void ProsodyServicesStopTheEngineOnDispose()
    {
        using var dir = new TempDir();
        var services = new ProsodyServices(new ToolPaths { VoicevoxEngine = Path.Combine(dir.Path, "run") });
        Assert.Same(services.Voicevox, services.Voicevox);
        Assert.Equal(VoicevoxRunReader.DefaultUrl, services.VoicevoxUrl);
        services.Dispose();
    }

    [Fact]
    public void VoicevoxUrlFromSettingsWins()
    {
        using var services = new ProsodyServices(new ToolPaths { Voicevox = "http://127.0.0.1:50099" });
        Assert.Equal("http://127.0.0.1:50099", services.VoicevoxUrl);
    }

    [Fact]
    public void RelativeEnginePathInSettingsResolvesAgainstHome()
    {
        using var home = new TempDir();
        File.WriteAllText(home.Combine("settings.json"), """{ "voicevoxEngine": "deps/v/run" }""");
        Assert.Equal(home.Combine("deps", "v", "run"), ToolPaths.Load(home.Path).VoicevoxEngine);
    }
}
