using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DiffTTS.Core.Components;
using DiffTTS.Core.Prosody;

namespace DiffTTS.Tests.Components;

public class ComponentInstallTests
{
    private static ComponentManager Manager(TempDir home, ComponentManifest manifest, FakeServer server, string hf = "https://hf.test") =>
        new(home.Path, manifest, server.Client(), huggingFaceUrl: hf);

    private static (ComponentManifest Manifest, FakeServer Server, byte[] Zip) ZipComponent(string id = "zipc", bool stripRoot = false, bool withHash = true)
    {
        var zip = Fixtures.Zip(("model.onnx", Fixtures.Bytes(4000)), ("sub/info.txt", "hello"u8.ToArray()));
        var url = $"https://files.test/{id}.zip";
        var server = new FakeServer { Files = { [url] = zip } };
        var manifest = Fixtures.Manifest(Fixtures.Component(id,
            [Fixtures.ArchiveStep("zip", [Fixtures.File(url, zip, withHash: withHash)], stripRoot)],
            markers: ["model.onnx"], settings: [Fixtures.Binding("rmvpe", "model.onnx")]));
        return (manifest, server, zip);
    }

    [Fact]
    public async Task InstallsAZipFillsSettingsAndWritesAReceipt()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        using var manager = Manager(home, manifest, server);

        var result = await manager.InstallAsync("zipc");

        Assert.Equal(InstallOutcome.Installed, result.Outcome);
        Assert.True(File.Exists(home.Combine("deps", "zipc", "model.onnx")));
        Assert.True(File.Exists(home.Combine("deps", "zipc", "sub", "info.txt")));
        Assert.Equal(["rmvpe"], result.SettingsChanged);
        Assert.Equal(home.Combine("deps", "zipc", "model.onnx"), ToolPaths.Load(home.Path).Rmvpe);
        var receipt = InstallReceipt.Read(manager.DepsRoot, "zipc")!;
        Assert.Equal(["model.onnx", "sub/info.txt"], receipt.Files.Select(f => f.Path).Order().ToArray());
        Assert.All(receipt.Files, f => Assert.NotNull(f.Sha256));
        Assert.Equal(InstallState.Installed, manager.Inspect("zipc").State);
        // Downloads and staging are cleaned up.
        Assert.False(Directory.Exists(home.Combine("deps", ".downloads", "zipc")));
        Assert.Empty(Directory.GetDirectories(home.Combine("deps", ".staging")));
    }

    [Fact]
    public async Task AnInstalledAndVerifiedComponentIsSkippedWithoutAnyRequest()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        using var manager = Manager(home, manifest, server);
        await manager.InstallAsync("zipc");
        var requests = server.Requests.Count;

        var again = await manager.InstallAsync("zipc");

        Assert.Equal(InstallOutcome.Skipped, again.Outcome);
        Assert.Equal(requests, server.Requests.Count);
        Assert.Empty(again.SettingsChanged);
    }

    [Fact]
    public async Task SkippedComponentsStillGetTheirSettingsWritten()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        using var manager = Manager(home, manifest, server);
        await manager.InstallAsync("zipc");
        File.Delete(home.Combine("settings.json"));

        var again = await manager.InstallAsync("zipc");

        Assert.Equal(InstallOutcome.Skipped, again.Outcome);
        Assert.Equal(["rmvpe"], again.SettingsChanged);
        Assert.NotNull(ToolPaths.Load(home.Path).Rmvpe);
    }

    [Fact]
    public async Task ReportsDownloadExtractAndDoneStages()
    {
        using var home = new TempDir();
        var (manifest, server, zip) = ZipComponent();
        using var manager = Manager(home, manifest, server);

        var seen = await Fixtures.CollectAsync(p => manager.InstallAsync("zipc", p));

        var stages = seen.Select(p => p.Stage).Distinct().ToList();
        Assert.Contains(InstallStage.Resolving, stages);
        Assert.Contains(InstallStage.Downloading, stages);
        Assert.Contains(InstallStage.Extracting, stages);
        Assert.Equal(InstallStage.Done, seen[^1].Stage);
        var last = seen.Last(p => p.Stage == InstallStage.Downloading);
        Assert.Equal(zip.Length, last.Total);
        Assert.All(seen, p => Assert.Equal("zipc", p.ComponentId));
    }

    [Fact]
    public async Task AWrongHashFailsBeforeAnythingIsInstalled()
    {
        using var home = new TempDir();
        var (_, server, zip) = ZipComponent();
        var bad = Fixtures.Manifest(Fixtures.Component("zipc",
            [Fixtures.ArchiveStep("zip", [new JsonObject { ["url"] = "https://files.test/zipc.zip", ["size"] = zip.Length, ["sha256"] = new string('0', 64) }])],
            markers: ["model.onnx"]));
        using var manager = Manager(home, bad, server);

        await Assert.ThrowsAsync<InvalidDataException>(() => manager.InstallAsync("zipc"));

        Assert.False(Directory.Exists(home.Combine("deps", "zipc")));
        Assert.Null(InstallReceipt.Read(manager.DepsRoot, "zipc"));
        Assert.Equal(InstallState.NotInstalled, manager.Inspect("zipc").State);
    }

    [Fact]
    public async Task ADamagedInstallIsRepaired()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        using var manager = Manager(home, manifest, server);
        await manager.InstallAsync("zipc");
        File.Delete(home.Combine("deps", "zipc", "sub", "info.txt"));
        Assert.Equal(InstallState.Damaged, manager.Inspect("zipc").State);

        var result = await manager.InstallAsync("zipc");

        Assert.Equal(InstallOutcome.Installed, result.Outcome);
        Assert.Equal(InstallState.Installed, manager.Inspect("zipc").State);
        Assert.True(File.Exists(home.Combine("deps", "zipc", "sub", "info.txt")));
    }

    [Fact]
    public async Task AFolderThatDiffTtsDidNotCreateIsNotReplacedWithoutForce()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        Directory.CreateDirectory(home.Combine("deps", "zipc"));
        File.WriteAllText(home.Combine("deps", "zipc", "mine.txt"), "keep me");
        using var manager = Manager(home, manifest, server);

        await Assert.ThrowsAsync<IOException>(() => manager.InstallAsync("zipc"));
        Assert.Equal("keep me", File.ReadAllText(home.Combine("deps", "zipc", "mine.txt")));

        await manager.InstallAsync("zipc", force: true);
        Assert.True(File.Exists(home.Combine("deps", "zipc", "model.onnx")));
        Assert.False(File.Exists(home.Combine("deps", "zipc", "mine.txt")));
    }

    [Fact]
    public async Task ComponentsFoundThroughSettingsAreSkipped()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        var elsewhere = new TempDir();
        File.WriteAllBytes(elsewhere.Combine("model.onnx"), [1, 2, 3]);
        File.WriteAllText(home.Combine("settings.json"), new JsonObject { ["rmvpe"] = elsewhere.Combine("model.onnx") }.ToJsonString());
        using var manager = Manager(home, manifest, server);

        var status = manager.Inspect("zipc");
        var result = await manager.InstallAsync("zipc");

        Assert.Equal(InstallState.Found, status.State);
        Assert.Equal(elsewhere.Path, status.Location);
        Assert.Equal(InstallOutcome.Skipped, result.Outcome);
        Assert.Empty(server.Requests);
        elsewhere.Dispose();
    }

    [Fact]
    public async Task UnpacksASevenZipAndStripsTheRootFolder()
    {
        using var home = new TempDir();
        var data = File.ReadAllBytes(Fixtures.ArchivePath("sample.7z"));
        var server = new FakeServer { Files = { ["https://files.test/e.7z"] = data } };
        var manifest = Fixtures.Manifest(Fixtures.Component("eng",
            [Fixtures.ArchiveStep("7z", [Fixtures.File("https://files.test/e.7z", data)], stripRoot: true, executables: ["run"])],
            markers: ["run", "sub/data.bin"], settings: [Fixtures.Binding("voicevoxEngine", "run")]));
        using var manager = Manager(home, manifest, server);

        await manager.InstallAsync("eng");

        Assert.True(File.Exists(home.Combine("deps", "eng", "run")));
        Assert.Equal(900, new FileInfo(home.Combine("deps", "eng", "sub", "data.bin")).Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(home.Combine("deps", "eng", "run")).HasFlag(UnixFileMode.UserExecute));
        }
        Assert.Equal(home.Combine("deps", "eng", "run"), ToolPaths.Load(home.Path).VoicevoxEngine);
    }

    [Fact]
    public async Task UnpacksASplitSevenZipFromSeveralVolumes()
    {
        using var home = new TempDir();
        var volumes = Directory.GetFiles(Path.GetDirectoryName(Fixtures.ArchivePath("split.7z.001"))!, "split.7z.*").Order().ToArray();
        Assert.True(volumes.Length > 1);
        var server = new FakeServer();
        var files = new List<JsonObject>();
        foreach (var volume in volumes)
        {
            var url = "https://files.test/" + Path.GetFileName(volume);
            server.Add(url, File.ReadAllBytes(volume));
            files.Add(Fixtures.File(url, server.Files[url]));
        }
        var manifest = Fixtures.Manifest(Fixtures.Component("split", [Fixtures.ArchiveStep("7z", [.. files], stripRoot: true)], markers: ["readme.txt"]));
        using var manager = Manager(home, manifest, server);

        await manager.InstallAsync("split");

        Assert.StartsWith("hello from the 7z fixture", File.ReadAllText(home.Combine("deps", "split", "readme.txt")), StringComparison.Ordinal);
        Assert.Equal(900, new FileInfo(home.Combine("deps", "split", "sub", "data.bin")).Length);
    }

    [Fact]
    public async Task FilesStepsDownloadIntoTheTargetAndAddDirectories()
    {
        using var home = new TempDir();
        var binary = Fixtures.Bytes(2048);
        var server = new FakeServer { Files = { ["https://files.test/tool"] = binary } };
        var manifest = Fixtures.Manifest(Fixtures.Component("tool",
            [
                new JsonObject { ["type"] = "files", ["executables"] = new JsonArray("bin/tool"), ["files"] = new JsonArray(Fixtures.File("https://files.test/tool", binary, "bin/tool")) },
                new JsonObject { ["type"] = "directory", ["path"] = "work" },
            ],
            markers: ["bin/tool", "work"]));
        using var manager = Manager(home, manifest, server);

        await manager.InstallAsync("tool");

        Assert.Equal(binary, File.ReadAllBytes(home.Combine("deps", "tool", "bin", "tool")));
        Assert.True(Directory.Exists(home.Combine("deps", "tool", "work")));
        Assert.Equal(Fixtures.Sha256(binary), InstallReceipt.Read(manager.DepsRoot, "tool")!.Files.Single().Sha256);
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(home.Combine("deps", "tool", "bin", "tool")).HasFlag(UnixFileMode.UserExecute));
        }
    }

    [Fact]
    public async Task RequiredComponentsAreInstalledFirst()
    {
        using var home = new TempDir();
        var a = Fixtures.Bytes(100, 1);
        var b = Fixtures.Bytes(100, 2);
        var server = new FakeServer { Files = { ["https://files.test/a"] = a, ["https://files.test/b"] = b } };
        var manifest = Fixtures.Manifest(
            Fixtures.Component("base", [Fixtures.FilesStep(Fixtures.File("https://files.test/a", a, "a.bin"))], markers: ["a.bin"]),
            Fixtures.Component("addon", [Fixtures.FilesStep(Fixtures.File("https://files.test/b", b, "b.bin"))], markers: ["b.bin"], requires: ["base"]));
        using var manager = Manager(home, manifest, server);

        Assert.Equal(["base", "addon"], manager.Expand(["addon"]).Select(c => c.Id));
        await manager.InstallAsync("addon");

        Assert.Equal(["https://files.test/a", "https://files.test/b"], server.Requests);
        Assert.Equal(InstallState.Installed, manager.Inspect("base").State);
    }

    [Fact]
    public async Task ComponentsForAnotherSystemAreUnavailable()
    {
        using var home = new TempDir();
        var json = new JsonObject
        {
            ["version"] = 1,
            ["components"] = new JsonArray(Fixtures.Component("other", [Fixtures.FilesStep(Fixtures.File("https://files.test/x", [1], "x"))], markers: ["x"])),
        };
        json["components"]![0]!["platforms"] = new JsonArray("plan9-mips");
        using var manager = new ComponentManager(home.Path, ComponentManifest.Parse(json.ToJsonString()), new FakeServer().Client());

        Assert.Equal(InstallState.Unavailable, manager.Inspect("other").State);
        await Assert.ThrowsAsync<NotSupportedException>(() => manager.InstallAsync("other"));
        Assert.Equal("other", manager.InspectAll()[^1].Def.Id);
    }

    [Fact]
    public async Task QuickVerifyFindsMissingFilesAndDeepVerifyFindsCorruption()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        using var manager = Manager(home, manifest, server);
        await manager.InstallAsync("zipc");
        Assert.True((await manager.VerifyAsync("zipc")).Ok);
        Assert.True((await manager.VerifyAsync("zipc", deep: true)).Ok);

        var model = home.Combine("deps", "zipc", "model.onnx");
        var bytes = File.ReadAllBytes(model);
        bytes[10] ^= 0xFF;
        File.WriteAllBytes(model, bytes);
        Assert.True((await manager.VerifyAsync("zipc")).Ok);
        var deep = await manager.VerifyAsync("zipc", deep: true);
        Assert.False(deep.Ok);
        Assert.Contains("sha256", deep.Problems.Single(), StringComparison.Ordinal);

        File.Delete(home.Combine("deps", "zipc", "sub", "info.txt"));
        var quick = await manager.VerifyAsync("zipc");
        Assert.False(quick.Ok);
        Assert.Contains("missing sub/info.txt", quick.Problems);
    }

    [Fact]
    public async Task NotInstalledComponentsVerifyAsNotOk()
    {
        using var home = new TempDir();
        var (manifest, server, _) = ZipComponent();
        using var manager = Manager(home, manifest, server);
        Assert.False((await manager.VerifyAsync("zipc")).Ok);
    }

    [Fact]
    public async Task APartialDownloadIsReportedAndResumedByTheNextInstall()
    {
        using var home = new TempDir();
        var data = Fixtures.Bytes(1_000_000);
        var server = new FakeServer { Files = { ["https://files.test/big"] = data } };
        var manifest = Fixtures.Manifest(Fixtures.Component("big", [Fixtures.FilesStep(Fixtures.File("https://files.test/big", data, "big.bin"))], markers: ["big.bin"]));
        using var manager = Manager(home, manifest, server);
        Directory.CreateDirectory(home.Combine("deps", "big"));
        File.WriteAllBytes(home.Combine("deps", "big", "big.bin.part"), data[..400_000]);

        Assert.Equal("partial download, will resume", manager.Inspect("big").Detail);
        await manager.InstallAsync("big");

        Assert.Equal(400_000L, server.RangeStarts.Single());
        Assert.Equal(data, File.ReadAllBytes(home.Combine("deps", "big", "big.bin")));
    }

    // Hugging Face: the file list, sizes and LFS hashes come from the tree API.

    private static (ComponentManifest Manifest, FakeServer Server, byte[] Weights, byte[] Config) HuggingFaceComponent()
    {
        var weights = Fixtures.Bytes(300_000);
        var config = Encoding.UTF8.GetBytes("{\"a\":1}");
        var server = new FakeServer();
        server.Add("https://hf.test/api/models/org/repo/revision/main", Encoding.UTF8.GetBytes("""{"sha":"abc123"}"""));
        server.Add("https://hf.test/api/models/org/repo/tree/abc123?recursive=true", Encoding.UTF8.GetBytes($$$"""
            [{"type":"directory","path":"embeddings","size":0},
             {"type":"file","path":".gitattributes","size":10},
             {"type":"file","path":"weights.onnx.data","size":{{{weights.Length}}},"lfs":{"oid":"{{{Fixtures.Sha256(weights)}}}","size":{{{weights.Length}}}}},
             {"type":"file","path":"embeddings/config.json","size":{{{config.Length}}}}]
            """));
        server.Add("https://hf.test/org/repo/resolve/abc123/weights.onnx.data", weights);
        server.Add("https://hf.test/org/repo/resolve/abc123/embeddings/config.json", config);
        var manifest = Fixtures.Manifest(Fixtures.Component("hf",
            [new JsonObject { ["type"] = "huggingFace", ["repo"] = "org/repo", ["revision"] = "main", ["exclude"] = new JsonArray(".gitattributes") }],
            markers: ["weights.onnx.data", "embeddings/config.json"], settings: [Fixtures.Binding("ttsModels", "..", mode: "add")], target: "group/hf"));
        return (manifest, server, weights, config);
    }

    [Fact]
    public async Task HuggingFaceFilesAreListedHashedAndDownloaded()
    {
        using var home = new TempDir();
        var (manifest, server, weights, config) = HuggingFaceComponent();
        using var manager = Manager(home, manifest, server);

        var plan = await manager.PlanAsync(["hf"]);
        Assert.True(plan.Single().Exact);
        Assert.Equal(weights.Length + config.Length, plan.Single().DownloadBytes);

        await manager.InstallAsync("hf");

        Assert.Equal(weights, File.ReadAllBytes(home.Combine("deps", "group", "hf", "weights.onnx.data")));
        Assert.Equal(config, File.ReadAllBytes(home.Combine("deps", "group", "hf", "embeddings", "config.json")));
        Assert.False(File.Exists(home.Combine("deps", "group", "hf", ".gitattributes")));
        var receipt = InstallReceipt.Read(manager.DepsRoot, "hf")!;
        Assert.Equal("abc123", receipt.Revision);
        // Files without an LFS hash get theirs recorded after the download.
        Assert.Equal(Fixtures.Sha256(config), receipt.Files.Single(f => f.Path == "embeddings/config.json").Sha256);
        Assert.Equal([home.Combine("deps", "group")], ToolPaths.Load(home.Path).TtsModels);
    }

    [Fact]
    public async Task HuggingFaceHashMismatchIsRejected()
    {
        using var home = new TempDir();
        var (manifest, server, weights, _) = HuggingFaceComponent();
        server.Add("https://hf.test/org/repo/resolve/abc123/weights.onnx.data", Fixtures.Bytes(weights.Length, seed: 3));
        using var manager = Manager(home, manifest, server);

        await Assert.ThrowsAsync<InvalidDataException>(() => manager.InstallAsync("hf"));
        Assert.Null(InstallReceipt.Read(manager.DepsRoot, "hf"));
        Assert.Equal(InstallState.NotInstalled, manager.Inspect("hf").State);
    }

    [Fact]
    public async Task PlanFallsBackToTheEstimateWhenHuggingFaceIsUnreachable()
    {
        using var home = new TempDir();
        var (manifest, server, _, _) = HuggingFaceComponent();
        server.Handler = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        using var manager = Manager(home, manifest, server);

        var plan = await manager.PlanAsync(["hf"]);

        Assert.False(plan.Single().Exact);
        Assert.True(plan.Single().WillInstall);
    }
}
