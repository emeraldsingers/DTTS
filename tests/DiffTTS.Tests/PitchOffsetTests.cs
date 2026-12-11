using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Editing;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class PitchOffsetTests
{
    private static DsG2p G2p()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-offset").FullName;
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

    /// <summary>SP t a o n, 100 ms each, flat TTS pitch at 60.</summary>
    private static (TimedPhrase Timed, DsG2p G2p) Phrase(bool withPitch = true)
    {
        var g2p = G2p();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new("on", TokenKind.Word)], '.'), g2p);
        var pitch = new AnchoredPitch([.. Enumerable.Range(0, 5).Select(_ => Enumerable.Repeat(60f, 2).ToArray())]);
        var timed = new TimedPhrase(layout, [0, 100, 100, 100, 100], [.. layout.Groups.Select(_ => 60f)]) { Pitch = withPitch ? pitch : null };
        return (timed, g2p);
    }

    /// <summary>Head 8 frames, phonemes 1 and 2 of 10 frames each, tail 8.</summary>
    private static readonly int[] Frames = [8, 10, 10, 8];

    [Fact]
    public void ZeroOffsetsGiveAFlatCurveAndNoCopy()
    {
        Assert.All(PitchCurve.OffsetCurve(Frames, new float[4]), v => Assert.Equal(0, v));
        var curve = new float[36];
        Assert.Same(curve, PitchCurve.ApplyOffsets(curve, Frames, null));
        Assert.Same(curve, PitchCurve.ApplyOffsets(curve, Frames, new float[4]));
    }

    [Fact]
    public void OffsetIsHeldInsideItsPhonemeAndEasesOutAtTheEdges()
    {
        var curve = PitchCurve.OffsetCurve(Frames, [0, 0, 3, 0]);
        Assert.Equal(36, curve.Length);
        Assert.Equal(3f, curve[8 + 10 + 5], 3);
        Assert.Equal(0f, curve[0], 3);
        Assert.Equal(0f, curve[8 + 2], 1);
        // Between the plateaus the curve rises monotonically, without a jump bigger than a third of the offset per frame.
        var rise = curve[(8 + 10 - 2)..(8 + 10 + 3)];
        Assert.Equal(rise.Order(), rise);
        for (var i = 1; i < curve.Length; i++)
        {
            Assert.InRange(Math.Abs(curve[i] - curve[i - 1]), 0, 1.0f);
        }
        // The tail past the last phoneme keeps no offset of its own.
        var tail = PitchCurve.OffsetCurve(Frames, [0, 0, 0, 5]);
        Assert.All(tail, v => Assert.Equal(0, v));
    }

    [Fact]
    public void PreviewPitchAddsOffsetsOnlyOverTheirPhonemes()
    {
        var (timed, _) = Phrase();
        var settings = new PitchSettings { CenterMidi = 60, SmoothFrames = 0 };
        var edited = PhraseEdits.SetPitchOffset(timed, 3, 4);
        var plain = PhraseRenderer.PreviewPitch(edited, settings, 10, withOffsets: false);
        var moved = PhraseRenderer.PreviewPitch(edited, settings, 10);
        Assert.Equal(plain.Length, moved.Length);
        Assert.Equal(40, plain.Length);
        Assert.All(plain, v => Assert.Equal(60f, v, 3));
        Assert.Equal(60f, moved[0], 3);
        Assert.Equal(64f, moved[25], 3);
        Assert.Equal(60f, moved[^1], 2);
        Assert.Null(timed.PitchOffsets);
    }

    [Fact]
    public void PreviewWithoutTtsPitchFollowsGroupTones()
    {
        var (timed, _) = Phrase(withPitch: false);
        var tones = timed with { GroupMidi = [.. timed.Layout.Groups.Select((_, g) => 60f + g * 2)] };
        var curve = PhraseRenderer.PreviewPitch(tones, new PitchSettings(), 10);
        Assert.True(curve[^1] > curve[0]);
    }

    [Fact]
    public void SetPitchOffsetClampsAndLeavesTheOriginalAlone()
    {
        var (timed, _) = Phrase();
        var edited = PhraseEdits.SetPitchOffset(timed, 2, 30);
        Assert.Null(timed.PitchOffsets);
        Assert.Equal(PhraseEdits.MaxOffsetSemitones, edited.PitchOffsets![2]);
        var again = PhraseEdits.SetPitchOffset(edited, 4, -2);
        Assert.Equal([0, 0, PhraseEdits.MaxOffsetSemitones, 0, -2], again.PitchOffsets!);
        Assert.Equal(0f, PhraseEdits.SetPitchOffset(again, 2, 0).PitchOffsets![2]);
    }

    [Fact]
    public void OffsetsFollowPhonemesThroughWordEdits()
    {
        var (timed, g2p) = Phrase();
        timed = PhraseEdits.SetPitchOffset(PhraseEdits.SetPitchOffset(timed, 1, 2), 4, -3);
        var replaced = PhraseEdits.ReplacePhoneme(timed, 3, "a", g2p);
        Assert.Equal(timed.PitchOffsets, replaced.PitchOffsets);
        // "ta" becomes t a n a: the extra phonemes take the word's mean offset, the second word keeps its own.
        var longer = PhraseEdits.SetWordPhonemes(timed, 0, ["t", "a", "n", "a"], g2p);
        Assert.Equal(7, longer.PitchOffsets!.Length);
        Assert.Equal(-3f, longer.PitchOffsets[6]);
        Assert.Equal(0f, longer.PitchOffsets[5]);
        Assert.Equal(1f, longer.PitchOffsets[1..5].Average(), 3);
        // Moving a boundary does not touch pitch.
        Assert.Equal(timed.PitchOffsets, PhraseEdits.MoveBoundary(timed, 1, 20).PitchOffsets);
    }

    [Fact]
    public void ShiftedMovesEveryGroupTone()
    {
        var (timed, _) = Phrase();
        var shifted = timed.Shifted(2.5f);
        Assert.Equal(timed.GroupMidi.Select(m => m + 2.5f), shifted.GroupMidi);
        Assert.Same(timed, timed.Shifted(0));
    }

    [Fact]
    public void ScriptKeepsTimingsAndEditsOfALine()
    {
        var (timed, g2p) = Phrase();
        var edited = PhraseEdits.SetPitchOffset(PhraseEdits.MoveBoundary(timed, 1, 30), 3, 2);
        edited = edited with { Pitch = new AnchoredPitch([.. edited.Pitch!.PerPhoneme.Select((p, i) => i == 2 ? new[] { float.NaN, 61f } : p)]) };
        var path = Path.Combine(Directory.CreateTempSubdirectory("difftts-script").FullName, "a" + DttsScript.Extension);
        new DttsScript { Lines = [new ScriptLine("v", "ta on", new LineSettings(), [ProjectPhrase.From(edited)], 1.5f), new ScriptLine("v", "x", new LineSettings())] }.Save(path);
        var loaded = DttsScript.Load(path);
        Assert.Equal(DttsScript.CurrentVersion, loaded.Version);
        Assert.Null(loaded.Lines[1].Phrases);
        Assert.Equal(1.5f, loaded.Lines[0].TakePitchShift);
        var restored = loaded.Lines[0].Phrases![0].ToTimed(g2p);
        Assert.Equal(edited.DurationsMs, restored.DurationsMs);
        Assert.Equal(edited.PitchOffsets, restored.PitchOffsets);
        Assert.True(float.IsNaN(restored.Pitch!.PerPhoneme[2][0]));
    }

    [Fact]
    public void ScriptsOfVersionOneStillLoadAndNewerOnesAreRefused()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-script").FullName;
        var old = Path.Combine(dir, "old.dttsx");
        File.WriteAllText(old, """{"version":1,"lines":[{"voice":"v","text":"hi","settings":{"speed":1.2}}]}""");
        var loaded = DttsScript.Load(old);
        Assert.Equal("hi", loaded.Lines[0].Text);
        Assert.Null(loaded.Lines[0].Phrases);
        Assert.Equal(1.2, loaded.Lines[0].Settings.Speed);
        var future = Path.Combine(dir, "new.dttsx");
        File.WriteAllText(future, $$"""{"version":{{DttsScript.CurrentVersion + 1}},"lines":[]}""");
        Assert.Throws<InvalidDataException>(() => DttsScript.Load(future));
    }
}
