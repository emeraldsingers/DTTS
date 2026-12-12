using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Editing;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class VoiceColorTests
{
    private static DsG2p G2p()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-color").FullName;
        File.WriteAllText(Path.Combine(dir, "dsdict.yaml"), """
            symbols:
              - {symbol: a, type: vowel}
              - {symbol: o, type: vowel}
              - {symbol: t, type: stop}
              - {symbol: n, type: nasal}
            entries:
              - {grapheme: ta, phonemes: [t, a]}
              - {grapheme: on, phonemes: [o, n]}
            """);
        return new DsG2p(dir, LanguageProfiles.Generic, _ => true, false);
    }

    /// <summary>SP t a o n, 100 ms each; words "ta" (0) and "on" (1).</summary>
    private static (TimedPhrase Timed, DsG2p G2p) Phrase()
    {
        var g2p = G2p();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new("on", TokenKind.Word)], '.'), g2p);
        return (new TimedPhrase(layout, [0, 100, 100, 100, 100], [.. layout.Groups.Select(_ => 60f)]), g2p);
    }

    private static SpeakerTable Table()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-spk").FullName;
        string[] names = ["base", "power", "soft"];
        for (var s = 0; s < names.Length; s++)
        {
            var bytes = new byte[2 * sizeof(float)];
            BitConverter.GetBytes((float)(s + 1)).CopyTo(bytes, 0);
            BitConverter.GetBytes(10f * (s + 1)).CopyTo(bytes, sizeof(float));
            File.WriteAllBytes(Path.Combine(dir, names[s] + ".emb"), bytes);
        }
        return SpeakerTable.Load(dir, names, 2);
    }

    private static DsPhrase Frames(TimedPhrase timed) =>
        DsPhrase.FromMilliseconds([.. Enumerable.Range(1, timed.Layout.Phonemes.Count - 1).Select(i => (timed.Layout.Phonemes[i].Symbol, timed.DurationsMs[i]))], 10, 60);

    [Fact]
    public void WordColorsCrossFadeWithTheBaseSpeakerAndEveryFrameSumsToOne()
    {
        var (timed, _) = Phrase();
        timed = PhraseEdits.SetWordColor(timed, 1, "power");
        var phrase = Frames(timed);
        phrase.Speakers = new SpeakerSelection("base");
        phrase.Colors = PhraseRenderer.WordColorCurves(timed, [.. phrase.Segments.Select(s => s.Frames)], n => new SpeakerSelection(n));
        var table = Table();
        var rows = DsSpeakers.Weights(table, phrase, ModelRole.Acoustic, 0);
        Assert.Equal(phrase.TotalFrames, rows.Count);
        Assert.All(rows, r => Assert.Equal(1f, r.Sum(), 4));
        Assert.Equal(0f, rows[0][1], 3);
        Assert.True(rows[^1][1] > 0.99f, "the last word is fully 'power'");
        Assert.True(rows[12][0] > 0.99f, "the first word keeps the base speaker");
        // Across the join the weight of "power" rises monotonically between 0 and 1.
        var power = rows.Select(r => r[1]).ToArray();
        Assert.Equal(power.Order(), power);
        Assert.Contains(power, w => w is > 0.1f and < 0.9f);
        // The embedding of a fully colored frame is that speaker's embedding.
        var embed = DsSpeakers.ByFrame(table, phrase, ModelRole.Acoustic);
        Assert.Equal(phrase.TotalFrames * 2, embed.Length);
        Assert.Equal(2f, embed[(phrase.TotalFrames - 1) * 2], 2);
        Assert.Equal(20f, embed[(phrase.TotalFrames - 1) * 2 + 1], 2);
    }

    [Fact]
    public void ColorsAboveOneAreNormalized()
    {
        var (timed, _) = Phrase();
        var phrase = Frames(timed);
        phrase.Colors = [new SpeakerColor(new SpeakerSelection("power"), Enumerable.Repeat(0.9f, phrase.TotalFrames).ToArray()), new SpeakerColor(new SpeakerSelection("soft"), Enumerable.Repeat(0.9f, phrase.TotalFrames).ToArray())];
        var rows = DsSpeakers.Weights(Table(), phrase, ModelRole.Acoustic, 0);
        Assert.All(rows, r =>
        {
            Assert.Equal(0f, r[0], 4);
            Assert.Equal(0.5f, r[1], 4);
            Assert.Equal(0.5f, r[2], 4);
        });
    }

    [Fact]
    public void WithoutColorsTheBaseSpeakerIsRepeated()
    {
        var (timed, _) = Phrase();
        var phrase = Frames(timed);
        phrase.Speakers = new SpeakerSelection("soft");
        var embed = DsSpeakers.ByFrame(Table(), phrase, ModelRole.Acoustic);
        Assert.All(Enumerable.Range(0, phrase.TotalFrames), f => Assert.Equal(3f, embed[f * 2]));
    }

    [Fact]
    public void WordColorEditsSurviveWordEditsAndSaving()
    {
        var (timed, g2p) = Phrase();
        Assert.Null(timed.WordColors);
        var colored = PhraseEdits.SetWordColor(timed, 0, "soft");
        Assert.Equal("soft,", string.Join(",", colored.WordColors!));
        Assert.Null(PhraseEdits.SetWordColor(colored, 0, null).WordColors);
        var longer = PhraseEdits.SetWordPhonemes(colored, 0, ["t", "a", "n", "a"], g2p);
        Assert.Equal("soft,", string.Join(",", longer.WordColors!));
        var restored = ProjectPhrase.From(longer).ToTimed(g2p);
        Assert.Equal("soft,", string.Join(",", restored.WordColors!));
    }

    [Fact]
    public void APhonemeColorMixesOnlyOverThatPhoneme()
    {
        var (timed, _) = Phrase();
        timed = PhraseEdits.SetPhonemeColor(timed, 3, "power"); // the "o" of "on"
        var phrase = Frames(timed);
        phrase.Speakers = new SpeakerSelection("base");
        phrase.Colors = PhraseRenderer.WordColorCurves(timed, [.. phrase.Segments.Select(s => s.Frames)], n => new SpeakerSelection(n));
        var rows = DsSpeakers.Weights(Table(), phrase, ModelRole.Acoustic, 0);

        Assert.All(rows, r => Assert.Equal(1f, r.Sum(), 4));
        // Phonemes t, a, o, n take 10 frames each after the 8 head frames; "o" is frames 28..37 after the 8 head frames, its middle half is fully "power".
        Assert.True(rows[33][1] > 0.99f, "the colored phoneme is fully power");
        Assert.True(rows[22][1] < 0.01f && rows[22][0] > 0.99f, "the first phoneme keeps the base speaker");
        Assert.True(rows[43][1] < 0.01f, "the next phoneme of the same word keeps the base speaker");
    }

    [Fact]
    public void APhonemeColorOverridesItsWordAndAWordColorClearsPhonemeColors()
    {
        var (timed, _) = Phrase();
        var edited = PhraseEdits.SetWordColor(timed, 1, "soft");
        edited = PhraseEdits.SetPhonemeColor(edited, 4, "power");
        Assert.Equal("soft", edited.ColorOf(3));
        Assert.Equal("power", edited.ColorOf(4));
        Assert.Null(edited.ColorOf(1));

        var again = PhraseEdits.SetWordColor(edited, 1, "soft");
        Assert.Null(again.PhonemeColors);
        Assert.Equal("soft", again.ColorOf(4));
        Assert.Null(PhraseEdits.SetPhonemeColor(PhraseEdits.SetPhonemeColor(timed, 2, "x"), 2, null).PhonemeColors);
    }

    [Fact]
    public void PhonemeColorsSurviveEditsOfOtherWordsAndSaving()
    {
        var (timed, g2p) = Phrase();
        var colored = PhraseEdits.SetPhonemeColor(timed, 4, "power"); // the "n" of "on"
        // Lengthening the first word moves "on" back by two phonemes; the color moves with it.
        var longer = PhraseEdits.SetWordPhonemes(colored, 0, ["t", "a", "n", "a"], g2p);
        Assert.Equal("power", longer.ColorOf(longer.Layout.Phonemes.Count - 1));
        Assert.Null(longer.ColorOf(longer.Layout.Phonemes.Count - 2));
        // Rewriting the colored word itself starts its phoneme colors over.
        var rewritten = PhraseEdits.SetWordPhonemes(colored, 1, ["o", "n", "a"], g2p);
        Assert.Null(rewritten.PhonemeColors);

        var restored = ProjectPhrase.From(longer).ToTimed(g2p);
        Assert.Equal(longer.PhonemeColors, restored.PhonemeColors);
    }

    [Fact]
    public void TheCanvasSetsSeveralPhonemesAtOnceAndNullMeansTheLineColor()
    {
        var (timed, _) = Phrase();
        var soft = PhraseEdits.SetPhonemeColors(timed, [1, 2, 4], "soft");
        Assert.Equal(["soft", "soft", null, "soft"], Enumerable.Range(1, 4).Select(soft.ColorOf));

        // Back to the line's color: nothing is left to store.
        Assert.Null(PhraseEdits.SetPhonemeColors(soft, [1, 2, 4], null).PhonemeColors);
        // The leading SP has no point.
        Assert.Null(PhraseEdits.SetPhonemeColors(timed, [0], "soft").PhonemeColors);
    }

    [Fact]
    public void ALineColorPointOverridesAWordColor()
    {
        var (timed, _) = Phrase();
        var word = PhraseEdits.SetWordColor(timed, 1, "power");
        Assert.Equal("power", word.ColorOf(3));

        var overridden = PhraseEdits.SetPhonemeColors(word, [3], null);

        Assert.Null(overridden.ColorOf(3));
        Assert.Equal("power", overridden.ColorOf(4));
        // The canvas draws it on the line-color row, and rendering takes no power weight there.
        var phrase = Frames(overridden);
        phrase.Speakers = new SpeakerSelection("base");
        phrase.Colors = PhraseRenderer.WordColorCurves(overridden, [.. phrase.Segments.Select(s => s.Frames)], n => new SpeakerSelection(n));
        var rows = DsSpeakers.Weights(Table(), phrase, ModelRole.Acoustic, 0);
        Assert.True(rows[33][1] < 0.01f);
        Assert.True(rows[43][1] > 0.99f);
    }

    [Fact]
    public void ResettingPhonemeColorsFallsBackToTheWordAndTheLineAndColorIsSetTellsThemApart()
    {
        var (timed, _) = Phrase();
        var word = PhraseEdits.SetWordColor(timed, 1, "power");
        var own = PhraseEdits.SetPhonemeColors(word, [3], "soft");
        Assert.Equal("soft", own.ColorOf(3));
        Assert.True(own.ColorIsSet(3));
        Assert.False(own.ColorIsSet(1));

        var back = PhraseEdits.ResetPhonemeColors(own, [3]);
        Assert.Equal("power", back.ColorOf(3));
        Assert.Null(back.PhonemeColors);
        Assert.Null(PhraseEdits.ResetPhonemeColors(timed, [1, 2]).PhonemeColors);
    }

    [Fact]
    public void TheRendererOnlyGetsAColorLookupWhenSomethingHasAColor()
    {
        var (timed, _) = Phrase();
        Func<string, SpeakerSelection> lookup = n => new SpeakerSelection(n);
        Assert.Null(PhraseRenderer.ColorMapFor(timed, lookup));
        // A phoneme color alone must switch color mixing on (it was ignored once: only word colors counted).
        Assert.Same(lookup, PhraseRenderer.ColorMapFor(PhraseEdits.SetPhonemeColors(timed, [2], "soft"), lookup));
        Assert.Same(lookup, PhraseRenderer.ColorMapFor(PhraseEdits.SetWordColor(timed, 0, "soft"), lookup));
    }
}
