using System.Text.Json.Nodes;
using DiffTTS.Core.Components;
using DiffTTS.Core.Prosody;

namespace DiffTTS.Tests.Components;

public class SettingsFileTests
{
    private static JsonObject Read(TempDir home) => JsonNode.Parse(File.ReadAllText(home.Combine("settings.json")))!.AsObject();

    [Fact]
    public void CreatesTheFileAndStoresPathsInsideHomeRelativeToIt()
    {
        using var home = new TempDir();
        var changed = new SettingsFile(home.Path).Apply(home.Combine("deps", "rmvpe"), [new SettingBinding("rmvpe", "rmvpe.onnx")]);

        Assert.Equal(["rmvpe"], changed);
        Assert.Equal("deps/rmvpe/rmvpe.onnx", Read(home)["rmvpe"]!.GetValue<string>());
        Assert.Equal(home.Combine("deps", "rmvpe", "rmvpe.onnx"), ToolPaths.Load(home.Path).Rmvpe);
    }

    [Fact]
    public void PathsOutsideHomeAreStoredAbsolute()
    {
        using var home = new TempDir();
        using var other = new TempDir();
        new SettingsFile(home.Path).Apply(other.Path, [new SettingBinding("mfaEnv", "env")]);
        Assert.Equal(Path.Combine(other.Path, "env"), Read(home)["mfaEnv"]!.GetValue<string>());
    }

    [Fact]
    public void KeepsUnknownKeysAndTheUsersOwnValues()
    {
        using var home = new TempDir();
        File.WriteAllText(home.Combine("settings.json"), """{ "somethingNew": {"a": 1}, "mfaEnv": "/my/env" }""");
        new SettingsFile(home.Path).Apply(home.Combine("deps", "rmvpe"), [new SettingBinding("rmvpe", "rmvpe.onnx")]);

        var json = Read(home);
        Assert.Equal(1, json["somethingNew"]!["a"]!.GetValue<int>());
        Assert.Equal("/my/env", json["mfaEnv"]!.GetValue<string>());
        Assert.NotNull(json["rmvpe"]);
    }

    [Fact]
    public void AddingAnExistingListEntryIsANoOpEvenWhenWrittenRelatively()
    {
        using var home = new TempDir();
        File.WriteAllText(home.Combine("settings.json"), """{ "ttsModels": ["deps/tts"] }""");
        var file = new SettingsFile(home.Path);
        var before = File.ReadAllText(home.Combine("settings.json"));

        var changed = file.Apply(home.Combine("deps", "tts", "vits-piper-x"), [new SettingBinding("ttsModels", "..", BindingMode.Add)]);

        Assert.Empty(changed);
        Assert.Equal(before, File.ReadAllText(home.Combine("settings.json")));
        file.Apply(home.Combine("deps", "qwen3-tts", "0.6b"), [new SettingBinding("ttsModels", "..", BindingMode.Add)]);
        Assert.Equal(["deps/tts", "deps/qwen3-tts"], Read(home)["ttsModels"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void KeyedBindingsFillDictionaryFields()
    {
        using var home = new TempDir();
        var file = new SettingsFile(home.Path);
        file.Apply(home.Combine("deps", "mfa"), [new SettingBinding("mfaAcoustic", "home/ru.zip", Key: "ru")]);
        file.Apply(home.Combine("deps", "mfa"), [new SettingBinding("mfaAcoustic", "home/en.zip", Key: "en")]);

        var map = Read(home)["mfaAcoustic"]!.AsObject();
        Assert.Equal("deps/mfa/home/ru.zip", map["ru"]!.GetValue<string>());
        Assert.Equal("deps/mfa/home/en.zip", map["en"]!.GetValue<string>());
        Assert.Equal(home.Combine("deps", "mfa", "home", "ru.zip"), ToolPaths.Load(home.Path).MfaAcoustic["ru"]);
    }

    [Fact]
    public void ApplyingTheSameValueTwiceChangesNothing()
    {
        using var home = new TempDir();
        var file = new SettingsFile(home.Path);
        file.Apply(home.Combine("deps", "v"), [new SettingBinding("voicevoxEngine", "run")]);
        Assert.Empty(file.Apply(home.Combine("deps", "v"), [new SettingBinding("voicevoxEngine", "run")]));
    }
}
