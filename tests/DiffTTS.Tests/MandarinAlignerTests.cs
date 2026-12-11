using System.Text.Json;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class MandarinAlignerTests
{
    private static readonly MandarinAlignerLexicon Lexicon = new(Path.Combine(AppContext.BaseDirectory, "data", "aligners", "mfa-zh.tsv"));

    /// <summary>Expected phones are mandarin_mfa dictionary entries (tone marks normalized to the acoustic model's phone set).</summary>
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        var cases = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "mandarin_mfa.json")))!;
        foreach (var (pinyin, phones) in cases)
        {
            data.Add(pinyin, phones);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void SyllableMatchesTheMfaDictionary(string pinyin, string expected)
    {
        var (consonant, final) = Lexicon.Syllable(pinyin);
        Assert.Equal(expected, string.Join(" ", consonant.Concat(final)));
    }

    [Fact]
    public void InitialAndFinalPhonemesShareTheSyllable()
    {
        var word = new LaidWord("x", TokenKind.Word, ["zh/t", "zh/ian"], [], "zh", "tian1");
        var phones = Lexicon.PhonesFor(word);
        Assert.Single(phones[0]);
        Assert.Equal(3, phones[1].Count);
        var glide = Lexicon.PhonesFor(new LaidWord("x", TokenKind.Word, ["zh/y", "zh/ou"], [], "zh", "you3"));
        Assert.Single(glide[0]);
        Assert.Single(glide[1]);
        var bare = Lexicon.PhonesFor(new LaidWord("x", TokenKind.Word, ["zh/y", "zh/in"], [], "zh", "yin2"));
        Assert.Empty(bare[0]);
    }
}
