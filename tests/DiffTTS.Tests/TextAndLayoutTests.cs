using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class TextAndLayoutTests
{
    [Fact]
    public void SplitsSentencesPausesAndHints()
    {
        var sentences = TextSplitter.Split("Hello, world! Is it {hh ah} ok?\nyes");
        Assert.Equal(3, sentences.Count);
        Assert.Equal(["Hello", ",", "world"], sentences[0].Tokens.Select(t => t.Text));
        Assert.Equal(TokenKind.Pause, sentences[0].Tokens[1].Kind);
        Assert.Equal('!', sentences[0].EndMark);
        Assert.Equal(TokenKind.PhonemeHint, sentences[1].Tokens[2].Kind);
        Assert.Equal("hh ah", sentences[1].Tokens[2].Text);
        Assert.Equal('?', sentences[1].EndMark);
        Assert.Equal(["yes"], sentences[2].Tokens.Select(t => t.Text));
    }

    [Fact]
    public void LanguageTagsApplyToEnclosedWords()
    {
        var sentence = Assert.Single(TextSplitter.Split("one <ru>two three</ru> four"));
        Assert.Equal([null, "ru", "ru", null], sentence.Tokens.Select(t => t.Lang));
    }

    [Fact]
    public void LessThanThatIsNotATagStaysText()
    {
        var sentence = Assert.Single(TextSplitter.Split("a <b c"));
        Assert.Equal(["a", "b", "c"], sentence.Tokens.Select(t => t.Text));
    }

    [Theory]
    [InlineData("word", "ru", false, "en")]
    [InlineData("word", "fr", false, "fr")]
    [InlineData("hangul_ko", "ru", false, "ko")]
    [InlineData("kana_ja", "ru", false, "ja")]
    [InlineData("han_zh", "ru", false, "zh")]
    [InlineData("han_zh", "ru", true, "ja")]
    [InlineData("han_zh", "ja", false, "ja")]
    [InlineData("ru_privet", "en", false, "ru")]
    [InlineData("123", "ru", false, "ru")]
    public void ScriptDecidesLanguageUnlessPrimarySharesIt(string wordKey, string primary, bool sentenceHasKana, string expected)
    {
        var word = wordKey.Contains('_', StringComparison.Ordinal) ? TestText.Get(wordKey) : wordKey;
        Assert.Equal(expected, ScriptLanguage.Detect(word, primary, sentenceHasKana));
    }

    [Fact]
    public void KeepsHyphenatedWordsAndDropsTrailingPauses()
    {
        var sentence = Assert.Single(TextSplitter.Split("well-known, ..."));
        Assert.Equal(["well-known"], sentence.Tokens.Select(t => t.Text));
    }

    [Fact]
    public void GroupsStartAtVowelsAndLeadingConsonantsJoinTheFirstGroup()
    {
        var g2p = DictionaryOnlyG2p();
        // "strap" = s t r a p, "on" = o n; r is a liquid (glide), so t-r-a opens the group at r: [SP s t] [r a p] [o n]
        var layout = PhraseLayout.Build(new Sentence([new("strap", TokenKind.Word), new("on", TokenKind.Word)], '.'), g2p);
        Assert.Equal(["SP", "s", "t", "r", "a", "p", "o", "n"], layout.Phonemes.Select(p => p.Symbol));
        Assert.Equal([[0, 1, 2], [3, 4, 5], [6, 7]], layout.Groups.Select(g => g.PhonemeIndexes.ToArray()));
        Assert.True(layout.Groups[0].IsRest);
        Assert.False(layout.Groups[1].IsRest);
    }

    [Fact]
    public void GlideBeforeVowelOpensTheGroup()
    {
        var g2p = DictionaryOnlyG2p();
        // "twin" = t w i n: consonant-glide-vowel, so the glide starts the group.
        var layout = PhraseLayout.Build(new Sentence([new("twin", TokenKind.Word)], '.'), g2p);
        Assert.Equal([[0, 1], [2, 3, 4]], layout.Groups.Select(g => g.PhonemeIndexes.ToArray()));
    }

    [Fact]
    public void PauseInsideSentenceIsARestGroupThatTakesNextConsonants()
    {
        var g2p = DictionaryOnlyG2p();
        var layout = PhraseLayout.Build(new Sentence([new("on", TokenKind.Word), new(",", TokenKind.Pause), new("strap", TokenKind.Word)], '.'), g2p);
        var pauseGroup = layout.Groups[2];
        Assert.Equal(["SP", "s", "t"], pauseGroup.PhonemeIndexes.Select(i => layout.Phonemes[i].Symbol));
        Assert.True(pauseGroup.IsRest);
    }

    private static DsG2p DictionaryOnlyG2p()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-dict").FullName;
        File.WriteAllText(Path.Combine(dir, "dsdict.yaml"), """
            symbols:
              - {symbol: a, type: vowel}
              - {symbol: o, type: vowel}
              - {symbol: i, type: vowel}
              - {symbol: s, type: fricative}
              - {symbol: t, type: stop}
              - {symbol: p, type: stop}
              - {symbol: n, type: nasal}
              - {symbol: r, type: liquid}
              - {symbol: w, type: semivowel}
            entries:
              - {grapheme: strap, phonemes: [s, t, r, a, p]}
              - {grapheme: on, phonemes: [o, n]}
              - {grapheme: twin, phonemes: [t, w, i, n]}
            """);
        return new DsG2p(dir, LanguageProfiles.Generic, _ => true, useLangId: false);
    }
}
