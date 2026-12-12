using DiffTTS.Core.Prosody;

namespace DiffTTS.Tests;

public class TtsCatalogSileroTests
{
    [Fact]
    public void ASileroFolderWithItsModelListsFiveRussianVoices()
    {
        var root = Directory.CreateTempSubdirectory("difftts-silero").FullName;
        var dir = Path.Combine(root, "silero-v5-ru");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "v5_ru.pt"), [1]);

        var entries = TtsCatalog.Scan([root]);

        Assert.Equal(5, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.Equal("silero", e.Voice.Engine);
            Assert.Equal(Path.Combine(dir, "v5_ru.pt"), e.Voice.Model);
            Assert.Equal(["ru"], e.Languages);
        });
        Assert.Contains(entries, e => e.Voice.Voice == "xenia");
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void ASileroFolderWithoutItsModelIsIgnored()
    {
        var root = Directory.CreateTempSubdirectory("difftts-silero").FullName;
        Directory.CreateDirectory(Path.Combine(root, "silero-v5-ru"));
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
