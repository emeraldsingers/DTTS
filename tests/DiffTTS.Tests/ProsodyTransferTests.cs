using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class ProsodyTransferTests
{
    private static readonly TtsVoice Voice = new() { Engine = "test", Model = "test" };

    private static (DsG2p G2p, AlignerPhoneMap Map) Setup()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-transfer").FullName;
        File.WriteAllText(Path.Combine(dir, "dsdict.yaml"), """
            symbols:
              - {symbol: a, type: vowel}
              - {symbol: o, type: vowel}
              - {symbol: t, type: stop}
              - {symbol: n, type: nasal}
              - {symbol: cl, type: stop}
            entries:
              - {grapheme: ta, phonemes: [t, a]}
              - {grapheme: on, phonemes: [o, n]}
              - {grapheme: cla, phonemes: [cl, a]}
              - {grapheme: tna, phonemes: [t, n, a]}
            """);
        File.WriteAllText(Path.Combine(dir, "map.tsv"), "a\tA\no\tO\nt\tT S\nn\tN\ncl\nSP\n");
        return (new DsG2p(dir, LanguageProfiles.Generic, _ => true, false), AlignerPhoneMap.Load(Path.Combine(dir, "map.tsv")));
    }

    private static SourceTake Take(params AlignedWord?[] words) => new(Voice.Label, words, new F0Track([], [], 0.01));

    private static AlignedWord Word(string id, params (string P, double S, double E)[] phones) =>
        new(id, phones[0].S, phones[^1].E, [.. phones.Select(p => new AlignedPhone(p.P, p.S, p.E))]);

    [Fact]
    public void SpansFollowTheAlignmentAndPausesFillGaps()
    {
        var (g2p, map) = Setup();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new(",", TokenKind.Pause), new("on", TokenKind.Word)], '.'), g2p);
        var take = Take(Word("w0", ("T", 0.1, 0.15), ("S", 0.15, 0.2), ("A", 0.2, 0.4)), Word("w1", ("O", 0.7, 0.9), ("N", 0.9, 1.0)));
        var (start, end) = ProsodyTransfer.Spans(layout, take, _ => map);
        // layout: SP t a SP o n
        Assert.Equal(["SP", "t", "a", "SP", "o", "n"], layout.Phonemes.Select(p => p.Symbol));
        Assert.Equal([0.1, 0.2, 0.4, 0.7, 0.9], start.Skip(1));
        Assert.Equal([0.2, 0.4, 0.7, 0.9, 1.0], end.Skip(1));
        Assert.Equal(0.1, end[0], 6);
    }

    [Fact]
    public void UnmappedPhonemeTakesHalfOfTheNextPhone()
    {
        var (g2p, map) = Setup();
        var layout = PhraseLayout.Build(new Sentence([new("cla", TokenKind.Word)], '.'), g2p);
        var (start, end) = ProsodyTransfer.Spans(layout, Take(Word("w0", ("A", 0.2, 0.6))), _ => map);
        Assert.Equal((0.2, 0.4), (start[1], end[1]));
        Assert.Equal((0.4, 0.6), (start[2], end[2]));
    }

    [Fact]
    public void MatchPausesAddsTtsPausesAndDropsSkippedOnes()
    {
        var (g2p, _) = Setup();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new(",", TokenKind.Pause), new("on", TokenKind.Word), new("ta", TokenKind.Word)], '.'), g2p);
        // No gap where the text has a comma; a 200 ms gap where it has none.
        var take = Take(Word("w0", ("T", 0.0, 0.05), ("S", 0.05, 0.1), ("A", 0.1, 0.3)), Word("w1", ("O", 0.3, 0.4), ("N", 0.4, 0.5)), Word("w2", ("T", 0.7, 0.75), ("S", 0.75, 0.8), ("A", 0.8, 0.9)));
        var sentence = ProsodyTransfer.MatchPauses(layout, take);
        Assert.Equal(["ta", "on", ",", "ta"], sentence.Tokens.Select(t => t.Text));
    }

    [Fact]
    public void OnePhonemeCanCoverSeveralAlignerPhones()
    {
        var (g2p, map) = Setup();
        var layout = PhraseLayout.Build(new Sentence([new("tna", TokenKind.Word)], '.'), g2p);
        var take = Take(Word("w0", ("T", 0.1, 0.15), ("S", 0.15, 0.25), ("N", 0.25, 0.3), ("A", 0.3, 0.5)));
        var (start, end) = ProsodyTransfer.Spans(layout, take, _ => map);
        Assert.Equal((0.1, 0.25), (start[1], end[1]));
        Assert.Equal((0.25, 0.3), (start[2], end[2]));
    }

    [Fact]
    public void LanguageRunsSplitAtLanguageChanges()
    {
        var (g2p, _) = Setup();
        var layout = PhraseLayout.Build(new Sentence([
            new("ta", TokenKind.Word, "ru"), new("on", TokenKind.Word, "ru"), new(",", TokenKind.Pause),
            new("ta", TokenKind.Word, "en"), new(",", TokenKind.Pause), new("on", TokenKind.Word, "en"),
            new("ta", TokenKind.Word, "ru")], '!'), g2p);
        var runs = ProsodyTransfer.LanguageRuns(layout);
        Assert.Equal(["ru", "en", "ru"], runs.Select(r => r.Lang));
        Assert.Equal(["ta on", "ta, on", "ta"], runs.Select(r => r.Text));
        Assert.Equal([false, true, false], runs.Select(r => r.PauseBefore));
        Assert.Equal([[0, 1], [2, 3], [4]], runs.Select(r => r.Ordinals.ToArray()));
        Assert.True(runs[^1].IsLast);
    }

    [Fact]
    public void SpokenTextKeepsCommasAndEndMark()
    {
        var (g2p, _) = Setup();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new(",", TokenKind.Pause), new("on", TokenKind.Word), new("t a", TokenKind.PhonemeHint)], '?'), g2p);
        Assert.Equal("ta, on?", ProsodyTransfer.SpokenText(layout));
    }

    [Fact]
    public void AnchoredPitchFollowsPhonemesWhenTheyStretch()
    {
        // One phoneme rising from MIDI 60 to 64 over its span; rendered twice as long it must still rise 60 -> 64.
        var f0Hz = Enumerable.Range(0, 100).Select(i => DsTimeline.MidiToHz(60 + 4 * i / 99f)).ToArray();
        var track = new F0Track(f0Hz, [.. f0Hz.Select(_ => true)], 0.01);
        var anchored = ProsodyTransfer.Anchor(([0.0, 0.0], [0.0, 1.0]), track);
        var phrase = new DsPhrase([new("SP", 8), new("a", 200), new("SP", 8)], new float[216]);
        var curve = PitchCurve.FromAnchors(phrase, anchored, new PitchSettings { CenterMidi = 62, SmoothFrames = 0 });
        Assert.InRange(curve[8], 59.8f, 60.3f);
        Assert.InRange(curve[207], 63.7f, 64.2f);
        Assert.InRange(curve[108], 61.8f, 62.2f);
        Assert.Equal(curve[8], curve[0]);
    }

    [Fact]
    public void PitchIsMovedToTheVoiceCenterAndScaled()
    {
        var anchored = new AnchoredPitch([[float.NaN, float.NaN], [48, 50, 52]]);
        var phrase = new DsPhrase([new("SP", 2), new("a", 3), new("SP", 2)], new float[7]);
        var curve = PitchCurve.FromAnchors(phrase, anchored, new PitchSettings { CenterMidi = 60, Range = 0.5f, SmoothFrames = 0 });
        Assert.Equal([59, 59, 59, 60, 61, 61, 61], curve.Select(v => (float)Math.Round(v, 3)));
    }

    [Fact]
    public void FillGapsInterpolatesAndHoldsEnds()
    {
        var values = new[] { float.NaN, 1f, float.NaN, float.NaN, 4f, float.NaN };
        PitchCurve.FillGaps(values, 0);
        Assert.Equal([1f, 1f, 2f, 3f, 4f, 4f], values);
    }
}
