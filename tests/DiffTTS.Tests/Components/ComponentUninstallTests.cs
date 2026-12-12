using System.Text.Json.Nodes;
using DiffTTS.Core.Components;
using DiffTTS.Core.Prosody;

namespace DiffTTS.Tests.Components;

public class ComponentUninstallTests
{
    private static string Url(string id, string name) => $"https://files.test/{id}/{name}";

    private static (JsonObject Def, byte[] Data) FileComponent(FakeServer server, string id, string target, string name, string? field = null, string? mode = null, string? bindingPath = null, string[]? requires = null)
    {
        var data = Fixtures.Bytes(1500, id.Length);
        server.Add(Url(id, name), data);
        var def = Fixtures.Component(id, [Fixtures.FilesStep(Fixtures.File(Url(id, name), data, name))], markers: [name],
            settings: field is null ? [Fixtures.Binding("rmvpe", name)] : [Fixtures.Binding(field, bindingPath ?? name, mode: mode)], requires: requires, target: target);
        return (def, data);
    }

    [Fact]
    public async Task RemovesFilesReceiptAndSettingButKeepsOtherSettings()
    {
        using var home = new TempDir();
        var server = new FakeServer();
        var (def, _) = FileComponent(server, "one", "one", "model.onnx");
        using var manager = new ComponentManager(home.Path, Fixtures.Manifest(def), server.Client());
        await manager.InstallAsync("one");
        var settings = JsonNode.Parse(File.ReadAllText(home.Combine("settings.json")))!.AsObject();
        settings["voicevoxEngine"] = "keep/me";
        File.WriteAllText(home.Combine("settings.json"), settings.ToJsonString());

        var removed = await manager.UninstallAsync(["one"]);

        Assert.Single(removed);
        Assert.False(Directory.Exists(home.Combine("deps", "one")));
        Assert.Null(InstallReceipt.Read(manager.DepsRoot, "one"));
        Assert.Equal(InstallState.NotInstalled, manager.Inspect("one").State);
        var tools = ToolPaths.Load(home.Path);
        Assert.Null(tools.Rmvpe);
        Assert.NotNull(tools.VoicevoxEngine);
    }

    [Fact]
    public async Task ASiblingInTheSameFolderKeepsItsFiles()
    {
        using var home = new TempDir();
        var server = new FakeServer();
        var (a, _) = FileComponent(server, "a", "shared", "a.bin", "mfaEnv", bindingPath: "a.bin");
        var (b, _) = FileComponent(server, "b", "shared", "b.bin", "rmvpe");
        using var manager = new ComponentManager(home.Path, Fixtures.Manifest(a, b), server.Client());
        await manager.InstallAsync("a");
        await manager.InstallAsync("b");

        await manager.UninstallAsync(["a"]);

        Assert.False(File.Exists(home.Combine("deps", "shared", "a.bin")));
        Assert.True(File.Exists(home.Combine("deps", "shared", "b.bin")));
        Assert.Equal(InstallState.Installed, manager.Inspect("b").State);
    }

    [Fact]
    public async Task RemovingAComponentRemovesWhatNeedsItFirst()
    {
        using var home = new TempDir();
        var server = new FakeServer();
        var (engine, _) = FileComponent(server, "engine", "tool", "engine.bin");
        var (model, _) = FileComponent(server, "model", "tool", "model.bin", "mfaRoot", requires: ["engine"]);
        using var manager = new ComponentManager(home.Path, Fixtures.Manifest(engine, model), server.Client());
        await manager.InstallAsync("model");

        Assert.Equal(["model", "engine"], manager.UninstallPlan(["engine"]).Select(d => d.Id));
        var removed = await manager.UninstallAsync(["engine"]);

        Assert.Equal(["model", "engine"], removed.Select(r => r.Def.Id));
        Assert.False(Directory.Exists(home.Combine("deps", "tool")));
    }

    [Fact]
    public async Task ASharedListEntryStaysWhileAnotherComponentNeedsIt()
    {
        using var home = new TempDir();
        var server = new FakeServer();
        var (a, _) = FileComponent(server, "va", "tts/a", "a.bin", "ttsModels", "add", "..");
        var (b, _) = FileComponent(server, "vb", "tts/b", "b.bin", "ttsModels", "add", "..");
        using var manager = new ComponentManager(home.Path, Fixtures.Manifest(a, b), server.Client());
        await manager.InstallAsync("va");
        await manager.InstallAsync("vb");

        await manager.UninstallAsync(["va"]);
        Assert.Single(ToolPaths.Load(home.Path).TtsModels);

        await manager.UninstallAsync(["vb"]);
        Assert.Empty(ToolPaths.Load(home.Path).TtsModels);
        Assert.False(Directory.Exists(home.Combine("deps", "tts")));
    }

    [Fact]
    public async Task RefusesAComponentOutsideTheDepsFolderAndLeavesItAlone()
    {
        using var home = new TempDir();
        using var elsewhere = new TempDir();
        var server = new FakeServer();
        var (def, _) = FileComponent(server, "ext", "ext", "model.onnx");
        File.WriteAllText(Path.Combine(elsewhere.Path, "model.onnx"), "mine");
        File.WriteAllText(home.Combine("settings.json"), new JsonObject { ["rmvpe"] = Path.Combine(elsewhere.Path, "model.onnx") }.ToJsonString());
        using var manager = new ComponentManager(home.Path, Fixtures.Manifest(def), server.Client(), depsRoot: home.Combine("deps"));

        Assert.Equal(InstallState.Found, manager.Inspect("ext").State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.UninstallAsync(["ext"]));
        Assert.True(File.Exists(Path.Combine(elsewhere.Path, "model.onnx")));
    }
}
