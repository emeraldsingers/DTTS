using System.Text.Json.Nodes;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class VoicevoxTests
{
    private static (List<VoicevoxRunReader.Mora> Moras, List<double> Starts) Query() =>
        VoicevoxRunReader.Timeline(JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "voicevox_query.json")))!);

    private static DsG2p JapaneseG2p()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-ja").FullName;
        File.WriteAllText(Path.Combine(dir, "dsdict-ja.yaml"), """
            symbols:
              - {symbol: ja/a, type: vowel}
              - {symbol: ja/o, type: vowel}
              - {symbol: ja/U, type: vowel}
              - {symbol: ja/ky, type: stop}
              - {symbol: ja/w, type: stop}
              - {symbol: ja/s, type: stop}
              - {symbol: ja/t, type: stop}
              - {symbol: cl, type: stop}
            """);
        return new DsG2p(dir, LanguageProfiles.Japanese, _ => true, useLangId: true);
    }

    [Fact]
    public void TimelineAddsPausesAndStartsAfterThePrePhoneme()
    {
        var (moras, starts) = Query();
        Assert.Equal(6, moras.Count);
        Assert.Equal(0.1, starts[0], 6);
        Assert.Equal(0.1 + 0.2 + 0.1 + 0.15, starts[3] - 0.3, 6);
    }

    [Fact]
    public void MorasGoToWordsAndNameTheirPhonemes()
    {
        var (moras, starts) = Query();
        var words = new[]
        {
            new LaidWord(TestText.Get("ja_kyou"), TokenKind.Word, ["x"], [], "ja", "\u304D\u3087\u30FC"),
            new LaidWord(TestText.Get("ja_wa"), TokenKind.Word, ["x"], [], "ja", "\u308F"),
            new LaidWord(TestText.Get("ja_sutto"), TokenKind.Word, ["x"], [], "ja", "\u3059\u3063\u3068"),
        };
        var timings = VoicevoxRunReader.AssignMoras(words, moras, starts, JapaneseG2p());
        Assert.Equal(["ja/ky", "ja/o", "ja/o"], timings[0]!.Override!.Phonemes);
        Assert.Equal(["ja/w", "ja/a"], timings[1]!.Override!.Phonemes);
        Assert.Equal(["ja/s", "ja/U", "cl", "ja/t", "ja/o"], timings[2]!.Override!.Phonemes);
        Assert.Equal((0.1, 0.18), timings[0]!.Phonemes[0]);
        Assert.Equal(timings[2]!.Phonemes.Length, timings[2]!.Override!.Phonemes.Length);
        Assert.True(timings[2]!.Start > timings[1]!.End + 0.29, "pause between accent phrases");
    }

    [Fact]
    public void DifferentReadingStillGetsItsMoras()
    {
        var (moras, starts) = Query();
        // MeCab read the first word differently from the engine; the engine's moras still go to it.
        var words = new[]
        {
            new LaidWord(TestText.Get("ja_kyou"), TokenKind.Word, ["x"], [], "ja", TestText.Get("ja_kyouwa_reading")),
            new LaidWord(TestText.Get("ja_sutto"), TokenKind.Word, ["x"], [], "ja", "\u3059\u3063\u3068"),
        };
        var timings = VoicevoxRunReader.AssignMoras(words, moras, starts, JapaneseG2p());
        Assert.Equal(5, timings[1]!.Override!.Phonemes.Length);
        Assert.NotNull(timings[0]);
    }

    [Fact]
    public void CharAlignmentMapsEqualPrefixes()
    {
        Assert.Equal([0, 1, -1, 2], VoicevoxRunReader.AlignChars("abxc", "abc"));
    }
}
