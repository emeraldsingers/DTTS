using System.Text.Json.Nodes;
using DiffTTS.Core.Components;

namespace DiffTTS.Tests.Components;

public class ComponentInspectorTests
{
    private static ComponentStatus Inspect(TempDir home, string id) => new ComponentManager(home.Path).Inspect(id);

    [Fact]
    public void NothingInstalledByDefault()
    {
        using var home = new TempDir();
        Assert.All(new ComponentManager(home.Path).InspectAll().Where(s => s.State != InstallState.Unavailable), s => Assert.Equal(InstallState.NotInstalled, s.State));
    }

    [Fact]
    public void FilesAtTheManagedLocationCountAsFoundWithoutAReceipt()
    {
        using var home = new TempDir();
        Directory.CreateDirectory(home.Combine("deps", "rmvpe"));
        File.WriteAllBytes(home.Combine("deps", "rmvpe", "rmvpe.onnx"), [1]);
        var status = Inspect(home, "rmvpe");
        Assert.Equal(InstallState.Found, status.State);
        Assert.Equal(home.Combine("deps", "rmvpe"), status.Location);
    }

    [Fact]
    public void PiperVoicesAreFoundInTheConfiguredModelFolders()
    {
        using var home = new TempDir();
        using var models = new TempDir();
        var voice = models.Combine("vits-piper-ru_RU-denis-medium");
        Directory.CreateDirectory(voice);
        File.WriteAllBytes(Path.Combine(voice, "ru_RU-denis-medium.onnx"), [1]);
        File.WriteAllText(Path.Combine(voice, "tokens.txt"), "x");
        File.WriteAllText(home.Combine("settings.json"), new JsonObject { ["ttsModels"] = new JsonArray(models.Path) }.ToJsonString());

        Assert.Equal(InstallState.Found, Inspect(home, "piper-ru-denis").State);
        Assert.Equal(InstallState.NotInstalled, Inspect(home, "piper-ru-irina").State);
    }

    [Fact]
    public void ARelativeModelFolderInSettingsIsResolvedAgainstHome()
    {
        using var home = new TempDir();
        Directory.CreateDirectory(home.Combine("models", "vits-piper-ru_RU-denis-medium"));
        File.WriteAllBytes(home.Combine("models", "vits-piper-ru_RU-denis-medium", "ru_RU-denis-medium.onnx"), [1]);
        File.WriteAllText(home.Combine("models", "vits-piper-ru_RU-denis-medium", "tokens.txt"), "x");
        File.WriteAllText(home.Combine("settings.json"), """{ "ttsModels": ["models"] }""");
        Assert.Equal(InstallState.Found, Inspect(home, "piper-ru-denis").State);
    }

    [Fact]
    public void VoicevoxBuildsAreToldApartByFolderName()
    {
        using var home = new TempDir();
        using var engines = new TempDir();
        var cpu = engines.Combine("linux-cpu-x64");
        Directory.CreateDirectory(cpu);
        File.WriteAllText(Path.Combine(cpu, "run"), "x");
        File.WriteAllText(Path.Combine(cpu, "engine_manifest.json"), "{}");
        File.WriteAllText(home.Combine("settings.json"), new JsonObject { ["voicevoxEngine"] = Path.Combine(cpu, "run") }.ToJsonString());

        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(InstallState.Found, Inspect(home, "voicevox-linux-cpu").State);
            Assert.Equal(InstallState.NotInstalled, Inspect(home, "voicevox-linux-nvidia").State);
        }
    }

    [Fact]
    public void MfaPartsAreFoundFromTheirSettings()
    {
        using var home = new TempDir();
        using var mfa = new TempDir();
        Directory.CreateDirectory(Path.Combine(mfa.Path, "env", "conda-meta"));
        Directory.CreateDirectory(Path.Combine(mfa.Path, "home", "pretrained_models", "acoustic"));
        File.WriteAllBytes(Path.Combine(mfa.Path, "home", "pretrained_models", "acoustic", "russian_mfa.zip"), [1]);
        File.WriteAllText(home.Combine("settings.json"), new JsonObject
        {
            ["mfaEnv"] = Path.Combine(mfa.Path, "env"),
            ["mfaRoot"] = Path.Combine(mfa.Path, "home"),
            ["mfaAcoustic"] = new JsonObject { ["ru"] = Path.Combine(mfa.Path, "home", "pretrained_models", "acoustic", "russian_mfa.zip") },
        }.ToJsonString());

        Assert.Equal(InstallState.Found, Inspect(home, "mfa-engine").State);
        Assert.Equal(InstallState.Found, Inspect(home, "mfa-model-ru").State);
        Assert.Equal(InstallState.NotInstalled, Inspect(home, "mfa-model-en").State);
    }
}
