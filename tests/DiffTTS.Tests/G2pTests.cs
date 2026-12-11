using OpenUtau.Core.G2p;

namespace DiffTTS.Tests;

public class G2pTests
{
    [Fact]
    public void RussianDictionaryWord()
    {
        var g2p = new RussianG2p();
        Assert.Equal(["p", "rr", "i", "vv", "je", "t", "ay"], g2p.Query(TestText.Get("ru_priveta")));
    }

    [Fact]
    public void RussianOutOfVocabularyWordUsesOnnxModel()
    {
        var g2p = new RussianG2p();
        Assert.Equal(["p", "rr", "i", "vv", "je", "t"], g2p.Query(TestText.Get("ru_privet")));
        var phonemes = g2p.Query(TestText.Get("ru_oov"));
        Assert.NotNull(phonemes);
        Assert.NotEmpty(phonemes);
        Assert.All(phonemes, p => Assert.True(g2p.IsValidSymbol(p), p));
    }

    [Fact]
    public void ArpabetWord()
    {
        var g2p = new ArpabetG2p();
        Assert.Equal(["hh", "ah", "l", "ow"], g2p.Query("hello"));
    }

    [Fact]
    public void PunctuationReturnsNull()
    {
        Assert.Null(new RussianG2p().Query(","));
    }
}
