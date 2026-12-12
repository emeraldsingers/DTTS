using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Tests;

public class VocoderFallbackTests
{
    [Fact]
    public void OwnVocoderBeatsTheNamedOneAndTheFallback()
    {
        var fallback = Path.Combine(Directory.CreateTempSubdirectory("difftts-voc").FullName, "vocoder.yaml");
        File.WriteAllText(fallback, "");
        Assert.Equal("own", DsVocoder.Pick("own", "named", fallback));
        Assert.Equal("named", DsVocoder.Pick(null, "named", fallback));
        Assert.Equal(fallback, DsVocoder.Pick(null, null, fallback));
    }

    [Fact]
    public void NoFallbackFileMeansNoVocoder()
    {
        Assert.Null(DsVocoder.Pick(null, null, null));
        Assert.Null(DsVocoder.Pick(null, null, "/nonexistent/vocoder.yaml"));
    }
}
