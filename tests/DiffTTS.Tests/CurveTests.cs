using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Editing;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class CurveTests
{
    private static DsG2p G2p()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-curve").FullName;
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

    /// <summary>SP t a o n, 100 ms each (phoneme 1 starts at 0 ms, phoneme 3 at 200 ms).</summary>
    private static (TimedPhrase Timed, DsG2p G2p) Phrase()
    {
        var g2p = G2p();
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new("on", TokenKind.Word)], '.'), g2p);
        return (new TimedPhrase(layout, [0, 100, 100, 100, 100], [.. layout.Groups.Select(_ => 60f)]), g2p);
    }

    [Fact]
    public void FramesAreLinearBetweenPointsAndDefaultOutside()
    {
        // Head 8, phonemes 1 and 2 of 10 frames, tail 8: phoneme 1 starts at frame 8, phoneme 2 at frame 18.
        var points = new[] { new CurvePoint(1, 0, 0), new CurvePoint(2, 0, 100) };
        var frames = PhraseCurves.ToFrames(points, [8, 10, 10, 8], defaultValue: 50);
        Assert.Equal(36, frames.Length);
        Assert.Equal(50, frames[7]);
        Assert.Equal(0, frames[8]);
        Assert.Equal(50, frames[13], 3);
        Assert.Equal(100, frames[18]);
        Assert.Equal(50, frames[19]);
    }

    [Fact]
    public void DrawnCurveFollowsTheBoundariesItWasDrawnOver()
    {
        var (timed, _) = Phrase();
        var curve = PhraseCurves.Tension;
        var drawn = PhraseEdits.DrawCurve(timed, curve, 100, 20, 300, 80);
        var before = PhraseCurves.Points(drawn, curve.Abbr);
        Assert.Equal(100, before[0].Ms);
        Assert.Equal(20, before[0].Value);
        Assert.Equal(300, before[^1].Ms);
        Assert.Equal(80, before[^1].Value);
        // Making phoneme 1 longer moves the whole curve later by the same amount.
        var longer = PhraseEdits.SetDuration(drawn, 1, 150);
        var after = PhraseCurves.Points(longer, curve.Abbr);
        Assert.Equal(150, after[0].Ms, 6);
        Assert.Equal(350, after[^1].Ms, 6);
    }

    [Fact]
    public void RedrawingReplacesPointsInsideTheStretchOnly()
    {
        var (timed, _) = Phrase();
        var curve = PhraseCurves.Breathiness;
        var drawn = PhraseEdits.DrawCurve(timed, curve, 0, 10, 300, 10);
        var again = PhraseEdits.DrawCurve(drawn, curve, 100, -50, 200, -50);
        var points = PhraseCurves.Points(again, curve.Abbr);
        Assert.All(points.Where(p => p.Ms is >= 100 and <= 200), p => Assert.Equal(-50, p.Value));
        Assert.Equal(10, points[0].Value);
        Assert.Equal(10, points[^1].Value);
    }

    [Fact]
    public void ValuesAreClampedToTheCurveRange()
    {
        var (timed, _) = Phrase();
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Voicing, 0, 500, 100, -500);
        var points = PhraseCurves.Points(drawn, PhraseCurves.Voicing.Abbr);
        Assert.All(points, p => Assert.InRange(p.Value, 0, 100));
    }

    [Fact]
    public void ClearCurveRestoresTheDefaultAndDropsAnEmptyCurve()
    {
        var (timed, _) = Phrase();
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Gender, 100, 30, 200, 30);
        var cleared = PhraseEdits.ClearCurve(drawn, PhraseCurves.Gender.Abbr, 0, 400);
        Assert.Null(cleared.Curves);
    }

    [Fact]
    public void EditingAWordKeepsCurvePointsInTime()
    {
        var (timed, g2p) = Phrase();
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Tension, 300, 40, 400, 40);
        // Word 0 gets two more phonemes; its total stays 200 ms, so the later curve stays at 300..400 ms.
        var edited = PhraseEdits.SetWordPhonemes(drawn, 0, ["t", "a", "n", "a"], g2p);
        var points = PhraseCurves.Points(edited, PhraseCurves.Tension.Abbr);
        Assert.Equal(300, points[0].Ms, 6);
        Assert.Equal(400, points[^1].Ms, 6);
    }

    [Fact]
    public void CurvesSurviveSavingAndLoading()
    {
        var (timed, g2p) = Phrase();
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Energy, 100, 25, 250, -25);
        var saved = ProjectPhrase.From(drawn);
        var json = System.Text.Json.JsonSerializer.Serialize(saved, DiffTTS.Core.Voices.VoicePreset.JsonOptions);
        var loaded = System.Text.Json.JsonSerializer.Deserialize<ProjectPhrase>(json, DiffTTS.Core.Voices.VoicePreset.JsonOptions)!;
        var back = loaded.ToTimed(new G2pSet("generic", _ => g2p));
        Assert.Equal(PhraseCurves.Points(drawn, "ene"), PhraseCurves.Points(back, "ene"));
    }

    [Fact]
    public void RenderedPhraseGetsFrameCurvesAndPitchDeviation()
    {
        var (timed, _) = Phrase();
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Velocity, 0, 150, 400, 150);
        drawn = PhraseEdits.DrawCurve(drawn, PhraseCurves.PitchDeviation, 0, 100, 400, 100);
        var phrase = PhraseRenderer.WithCurves(new DsPhrase([new DsSegment("SP", 8), new DsSegment("t", 10), new DsSegment("a", 10), new DsSegment("SP", 8)], [.. Enumerable.Repeat(60f, 36)]), drawn);
        Assert.Equal(150, phrase.Curves["velc"][12]);
        Assert.Equal(100, phrase.Curves["velc"][0]);
        Assert.Equal(61, phrase.PitchMidi[12], 3);
    }

    [Fact]
    public void EraseZeroesWhereTheCurveWasDrawnInEitherDirection()
    {
        var (timed, _) = Phrase();
        var curve = PhraseCurves.Tension;
        var drawn = PhraseEdits.DrawCurve(timed, curve, 0, 60, 400, 60);
        // The eraser passes over 150..250 ms; the argument order (right to left) makes no difference.
        foreach (var (from, to) in new[] { (150.0, 250.0), (250.0, 150.0) })
        {
            var erased = PhraseEdits.EraseCurve(drawn, curve, from, to);
            var points = PhraseCurves.Points(erased, curve.Abbr);
            Assert.All(points.Where(p => p.Ms is >= 150 and <= 250), p => Assert.Equal(0, p.Value));
            Assert.Equal(60, points.First(p => p.Ms < 140).Value);
            Assert.Equal(60, points.Last(p => p.Ms > 260).Value);
        }
    }

    [Fact]
    public void ErasingAWholeCurveLeavesNoCurve()
    {
        var (timed, _) = Phrase();
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Gender, 100, 40, 200, 40);
        Assert.Null(PhraseEdits.EraseCurve(drawn, PhraseCurves.Gender, 0, 400).Curves);
    }
}
