using DiffTTS.Core.Prosody;

namespace DiffTTS.Tests;

public class TtsCatalogSileroTests
{
    [Fact]
    public void ASileroFolderWithItsModelListsTheRussianVoices()
    {
        var root = Directory.CreateTempSubdirectory("difftts-silero").FullName;
        var dir = Path.Combine(root, "silero-v5-cis-base");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "v5_cis_base_nostress.pt"), [1]);

        var entries = TtsCatalog.Scan([root]);

        Assert.Equal(28, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.Equal("silero", e.Voice.Engine);
            Assert.Equal(Path.Combine(dir, "v5_cis_base_nostress.pt"), e.Voice.Model);
            Assert.Equal(["ru"], e.Languages);
        });
        Assert.Contains(entries, e => e.Voice.Voice == "ru_marat");
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void ASileroFolderWithoutItsModelIsIgnored()
    {
        var root = Directory.CreateTempSubdirectory("difftts-silero").FullName;
        Directory.CreateDirectory(Path.Combine(root, "silero-v5-cis-base"));
        Assert.Empty(TtsCatalog.Scan([root]));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void StartingWithoutTheRuntimeSaysWhatToInstall()
    {
        using var services = new DiffTTS.Core.Synthesis.ProsodyServices(new ToolPaths());
        var error = Assert.Throws<FileNotFoundException>(() => services.HostFor("silero"));
        Assert.Contains("silero-runtime", error.Message, StringComparison.Ordinal);
    }
}
