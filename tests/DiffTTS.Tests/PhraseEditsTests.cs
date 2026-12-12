using DiffTTS.Core.Editing;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class PhraseEditsTests
{
    private static DsG2p G2p()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-edit").FullName;
        File.WriteAllText(Path.Combine(dir, "dsdict.yaml"), """
            symbols:
              - {symbol: a, type: vowel}
              - {symbol: o, type: vowel}
              - {symbol: t, type: stop}
              - {symbol: k, type: stop}
              - {symbol: n, type: nasal}
            entries:
              - {grapheme: ta, phonemes: [t, a]}
              - {grapheme: on, phonemes: [o, n]}
            """);
        return new DsG2p(dir, LanguageProfiles.Generic, _ => true, false);
    }

    /// <summary>SP t a o n with durations 0, 50, 100, 150, 200 ms; each phoneme's pitch is flat at 60 + its index.</summary>
    private static (TimedPhrase Timed, DsG2p G2p) Phrase()
    {
        var g2p = G2p();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new("on", TokenKind.Word)], '.'), g2p);
        var pitch = new AnchoredPitch([.. Enumerable.Range(0, 5).Select(i => new[] { 60f + i, 60f + i })]);
        var timed = new TimedPhrase(layout, [0, 50, 100, 150, 200], [.. layout.Groups.Select((_, g) => 50f + g)]) { Pitch = pitch };
        return (timed, g2p);
    }

    [Fact]
    public void ReplacePhonemeKeepsTimingAndPitch()
    {
        var (timed, g2p) = Phrase();
        var edited = PhraseEdits.ReplacePhoneme(timed, 1, "k", g2p);
        Assert.Equal(["SP", "k", "a", "o", "n"], edited.Layout.Phonemes.Select(p => p.Symbol));
        Assert.Equal(timed.DurationsMs, edited.DurationsMs);
        Assert.Equal(timed.Pitch!.PerPhoneme[1], edited.Pitch!.PerPhoneme[1]);
        Assert.Equal(["k", "a"], edited.Layout.Words[0].Phonemes);
        Assert.Equal(["t", "a"], timed.Layout.Words[0].Phonemes);
    }

    [Fact]
    public void LongerWordKeepsItsTotalAndShiftsFollowingPhonemes()
    {
        var (timed, g2p) = Phrase();
        var edited = PhraseEdits.SetWordPhonemes(timed, 0, ["t", "a", "n", "a"], g2p);
        Assert.Equal(["SP", "t", "a", "n", "a", "o", "n"], edited.Layout.Phonemes.Select(p => p.Symbol));
        Assert.Equal(150, edited.DurationsMs[1..5].Sum(), 6);
        Assert.Equal(edited.DurationsMs[2], 2 * edited.DurationsMs[1], 6);
        Assert.Equal([150.0, 200.0], edited.DurationsMs[5..]);
        Assert.Equal(timed.Pitch!.PerPhoneme[3], edited.Pitch!.PerPhoneme[5]);
        Assert.Equal(edited.Layout.Groups.Count, edited.GroupMidi.Length);
        // The word pitch keeps its shape: the first new phoneme sits where "t" was, the last where "a" was.
        Assert.Equal(61f, edited.Pitch.PerPhoneme[1][0]);
        Assert.Equal(62f, edited.Pitch.PerPhoneme[4][^1]);
    }

    [Fact]
    public void SplitPhonemeCutsOneIntoTwoAndKeepsEverythingElse()
    {
        var (timed, g2p) = Phrase();
        var edited = PhraseEdits.SplitPhoneme(timed, 3, 0.25, g2p);
        Assert.Equal(["SP", "t", "a", "o", "o", "n"], edited.Layout.Phonemes.Select(p => p.Symbol));
        Assert.Equal([0, 50, 100, 37.5, 112.5, 200], edited.DurationsMs);
        Assert.Equal(edited.Layout.Phonemes.Count, edited.Pitch!.PerPhoneme.Length);
        // The halves follow the old pitch of "o" (63) in time; phonemes of other words are untouched.
        Assert.InRange(edited.Pitch.PerPhoneme[3][0], 62.9f, 63.5f);
        Assert.InRange(edited.Pitch.PerPhoneme[4][^1], 62.9f, 63.8f);
        Assert.Equal(timed.Pitch!.PerPhoneme[2], edited.Pitch.PerPhoneme[2]);
    }

    [Fact]
    public void SplitPhonemeRefusesTooShortPhonemesAndTheLeadingSp()
    {
        var (timed, g2p) = Phrase();
        var short15 = PhraseEdits.SetDuration(timed, 2, 15);
        Assert.Throws<ArgumentException>(() => PhraseEdits.SplitPhoneme(short15, 2, 0.5, g2p));
        Assert.Throws<ArgumentException>(() => PhraseEdits.SplitPhoneme(timed, 0, 0.5, g2p));
    }

    [Fact]
    public void MergeRetakeTakesOnlyTheChosenRunFromTheFreshSentence()
    {
        var (old, _) = Phrase();
        var edited = PhraseEdits.SetPitchOffset(PhraseEdits.MoveBoundary(old, 1, 10), 1, 2f);
        var fresh = old with { DurationsMs = [0, 11, 22, 300, 400], Pitch = new AnchoredPitch([.. Enumerable.Range(0, 5).Select(i => new[] { 70f + i, 70f + i })]) };
        // Both words are English-less "generic" words of one run, so the run is the whole sentence: everything comes from the fresh take.
        var all = PhraseEdits.MergeRetake(edited, fresh, 0)!;
        Assert.Equal([0, 11, 22, 300, 400], all.DurationsMs);
        Assert.Equal(2f, all.PitchOffsets![1]);
        Assert.Equal(72f, all.Pitch!.PerPhoneme[2][0]);
    }

    [Fact]
    public void MergeRetakeKeepsTheOtherRunsOfTheOldSentence()
    {
        var (old, _) = Phrase();
        var words = old.Layout.Words.ToArray();
        words[0] = words[0] with { Lang = "en" };
        words[1] = words[1] with { Lang = "ru" };
        old = old with { Layout = PhraseLayout.FromWords(words, G2pForTest(), old.Layout.EndMark) };
        var fresh = old with { DurationsMs = [0, 11, 22, 300, 400] };
        var merged = PhraseEdits.MergeRetake(old, fresh, 1)!;
        // Run 1 is the second word (phonemes 3 and 4); the first word keeps its old durations.
        Assert.Equal([0, 50, 100, 300, 400], merged.DurationsMs);
    }

    [Fact]
    public void MergeRetakeGivesUpWhenTheSentencesDoNotLineUp()
    {
        var (old, g2p) = Phrase();
        var other = PhraseEdits.SetWordPhonemes(old, 1, ["o"], g2p);
        Assert.Null(PhraseEdits.MergeRetake(old, other, 0));
        Assert.Null(PhraseEdits.MergeRetake(old, old, 5));
    }

    private static G2pSet G2pForTest() { var g = G2p(); return new G2pSet("generic", _ => g); }

    [Fact]
    public void MoveBoundaryKeepsTotalAndRespectsMinimum()
    {
        var (timed, _) = Phrase();
        var moved = PhraseEdits.MoveBoundary(timed, 2, 40);
        Assert.Equal([0, 50, 140, 110, 200], moved.DurationsMs);
        var clamped = PhraseEdits.MoveBoundary(timed, 2, 1000);
        Assert.Equal(PhraseEdits.MinPhonemeMs, clamped.DurationsMs[3]);
        Assert.Equal(timed.DurationsMs.Sum(), clamped.DurationsMs.Sum(), 6);
    }

    [Fact]
    public void ProjectRoundTripKeepsEditsAndUnvoicedPitch()
    {
        var (timed, g2p) = Phrase();
        var edited = PhraseEdits.ReplacePhoneme(timed, 1, "k", g2p);
        edited = edited with { Pitch = new AnchoredPitch([.. edited.Pitch!.PerPhoneme.Select((p, i) => i == 1 ? new[] { float.NaN, 61f } : p)]) };
        var path = Path.Combine(Directory.CreateTempSubdirectory("difftts-project").FullName, "a.dtts");
        new DttsProject
        {
            Preset = new VoicePreset { Name = "v", Models = new PresetModels { Acoustic = "/a/dsconfig.yaml" } },
            Text = "ta on",
            Phrases = [ProjectPhrase.From(edited)],
        }.Save(path);
        var loaded = DttsProject.Load(path);
        var restored = loaded.Phrases[0].ToTimed(g2p);
        Assert.Equal(edited.Layout.Phonemes.Select(p => p.Symbol), restored.Layout.Phonemes.Select(p => p.Symbol));
        Assert.Equal(edited.DurationsMs, restored.DurationsMs);
        Assert.True(float.IsNaN(restored.Pitch!.PerPhoneme[1][0]));
        Assert.Equal("v", loaded.Preset.Name);
    }

    [Fact]
    public void UnknownPhonemeIsRejected()
    {
        var (timed, g2p) = Phrase();
        Assert.Throws<ArgumentException>(() => PhraseEdits.SetWordPhonemes(timed, 1, ["o", "zz"], g2p));
    }
}
