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
    public void CapitalizedWordUsesTheDictionaryEntry()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-case").FullName;
        File.WriteAllText(Path.Combine(dir, "dsdict-en.yaml"), "symbols:\n  - {symbol: en/dh, type: stop}\n  - {symbol: en/ih, type: vowel}\n  - {symbol: en/s, type: stop}\n  - {symbol: en/th, type: stop}\n");
        var g2p = new DiffTTS.Core.G2p.DsG2p(dir, DiffTTS.Core.G2p.LanguageProfiles.ForLanguage("en"), _ => true, useLangId: true);
        Assert.Equal(["en/dh", "en/ih", "en/s"], g2p.Word("This").Phonemes);
    }

    [Fact]
    public void PunctuationReturnsNull()
    {
        Assert.Null(new RussianG2p().Query(","));
    }
}
