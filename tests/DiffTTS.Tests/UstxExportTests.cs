using DiffTTS.Core.Editing;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;
using YamlDotNet.Serialization;

namespace DiffTTS.Tests;

public class UstxExportTests
{
    /// <summary>SP t a o n: groups [SP t] [a] [o n]; 50/100/150/200 ms.</summary>
    private static TimedPhrase Phrase(float[] midi)
    {
        var dir = Directory.CreateTempSubdirectory("difftts-ustx").FullName;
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
        var layout = PhraseLayout.Build(new Sentence([new("ta", TokenKind.Word), new("on", TokenKind.Word)], '.'), new DsG2p(dir, LanguageProfiles.Generic, _ => true, false));
        return new TimedPhrase(layout, [0, 50, 100, 150, 200], midi);
    }

    private static Dictionary<string, object> Parse(string yaml) => new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml);

    private static readonly Subbank[] Banks = [new("Soft", "soft"), new("Power", "power")];

    private static UstxLine Line(float[] midi, string? color = null, double pause = 400) =>
        new(@"C:\OpenUtau\Singers\bank\singers\emerald", Banks, color, "DiffSingerRussianPhonemizer", "ta on", [Phrase(midi)], pause, new PitchSettings(), 10);

    [Fact]
    public void EveryPhonemeIsItsOwnNote()
    {
        var root = Parse(UstxExport.Build([Line([60, 62.25f, 64])], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        var notes = ((List<object>)part["notes"]).Cast<Dictionary<object, object>>().ToList();
        Assert.Equal(["[t]", "[a]", "[o]", "[n]"], notes.Select(n => (string)n["lyric"]));
        Assert.Equal(["0", "50", "150", "300"], notes.Select(n => (string)n["position"]));
        Assert.Equal(["50", "100", "150", "200"], notes.Select(n => (string)n["duration"]));
        Assert.Equal("500", (string)part["duration"]);
    }

    [Fact]
    public void PitchIsWrittenAsPitdAgainstTheNoteTones()
    {
        var root = Parse(UstxExport.Build([Line([60, 62.25f, 64])], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        var curve = (Dictionary<object, object>)((List<object>)part["curves"])[0];
        Assert.Equal("pitd", (string)curve["abbr"]);
        var xs = ((List<object>)curve["xs"]).Select(x => int.Parse((string)x, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var ys = ((List<object>)curve["ys"]).Select(y => int.Parse((string)y, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(xs.Count, ys.Count);
        Assert.Equal(0, xs[0]);
        Assert.Equal(500, xs[^1]);
        Assert.All(xs.Zip(xs.Skip(1)), pair => Assert.Equal(5, pair.Second - pair.First));
        Assert.All(ys, y => Assert.InRange(y, -1200, 1200));
    }

    private static (List<(int Start, int End, int Tone)> Spans, List<int> Xs, List<int> Ys) Exported(float[] midi)
    {
        var root = Parse(UstxExport.Build([Line(midi)], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        int Int(object o) => int.Parse((string)o, System.Globalization.CultureInfo.InvariantCulture);
        var spans = ((List<object>)part["notes"]).Cast<Dictionary<object, object>>().Select(n => (Start: Int(n["position"]), End: Int(n["position"]) + Int(n["duration"]), Tone: Int(n["tone"]))).ToList();
        var curve = (Dictionary<object, object>)((List<object>)part["curves"])[0];
        return (spans, ((List<object>)curve["xs"]).Select(Int).ToList(), ((List<object>)curve["ys"]).Select(Int).ToList());
    }

    [Fact]
    public void NotesFollowTheMelodySoPitdStaysSmallEvenAcrossThreeOctaves()
    {
        // Group tones 48, 60 and 84: with one tone for the phrase PITD would need +-2400 cents and be cut at 1200.
        var (spans, _, ys) = Exported([48, 60, 84]);
        // The contour is smoothed between groups, so a short group sits a little toward its neighbours.
        var tones = spans.Select(n => n.Tone).ToList();
        Assert.InRange(tones[0], 48, 56);
        Assert.InRange(tones[1], 57, 62);
        Assert.InRange(tones[2], 82, 84);
        Assert.Equal(tones[2], tones[3]);
        // Only the glides between tones are left for PITD; a jump of two octaves is as hard as it gets, and nothing is cut at the limit.
        Assert.DoesNotContain(ys, y => Math.Abs(y) >= 1100);
    }

    [Fact]
    public void BaseAndPitdTogetherAreTheSmoothContourWithNoSpikesAtNoteBoundaries()
    {
        var (spans, xs, ys) = Exported([48, 60, 84]);
        var total = xs.Zip(ys, (x, y) => UstxExport.BaseCents(spans, x) + y).ToList();
        // The contour of the model moves at most a few semitones in 5 ms; a base that steps against PITD would show a jump of the whole interval.
        Assert.All(total.Zip(total.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, -250, 250));
    }

    [Fact]
    public void BaseCentsGlideBetweenTouchingNotesLikeOpenUtau()
    {
        (int Start, int End, int Tone)[] notes = [(0, 100, 60), (100, 200, 72)];
        Assert.Equal(6000, UstxExport.BaseCents(notes, 50), 6);
        Assert.Equal(6000, UstxExport.BaseCents(notes, 74), 6);
        Assert.Equal(6600, UstxExport.BaseCents(notes, 100), 6);
        Assert.Equal(7200, UstxExport.BaseCents(notes, 125), 6);
        Assert.Equal(7200, UstxExport.BaseCents(notes, 180), 6);
        // A gap takes the tone of the note after it, no glide.
        (int Start, int End, int Tone)[] apart = [(0, 100, 60), (150, 250, 72)];
        Assert.Equal(7200, UstxExport.BaseCents(apart, 120), 6);
    }

    [Fact]
    public void SecondLineStartsAfterFirstPlusPause()
    {
        var root = Parse(UstxExport.Build([Line([60, 62, 64], pause: 250), Line([60, 62, 64])], "demo"));
        var parts = ((List<object>)root["voice_parts"]).Cast<Dictionary<object, object>>().ToList();
        Assert.Equal(["0", "750"], parts.Select(p => (string)p["position"]));
        Assert.Single((List<object>)root["tracks"]);
    }

    [Fact]
    public void APhonemeColorOverridesTheLineColorInItsNote()
    {
        var timed = PhraseEdits.SetPhonemeColor(Phrase([60, 60, 60]), 3, "power");
        var line = Line([60, 60, 60], "Soft") with { Phrases = [timed] };
        var root = Parse(UstxExport.Build([line], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        var values = ((List<object>)part["notes"]).Cast<Dictionary<object, object>>()
            .Select(n => (string)((Dictionary<object, object>)((List<object>)n["phoneme_expressions"])[0])["value"]).ToList();
        // Colors sort as Power (0), Soft (1); the "o" note is Power, the others keep the line's Soft.
        Assert.Equal(["1", "1", "0", "1"], values);
    }

    [Fact]
    public void RoundedNotesNeverOverlap()
    {
        // Durations that do not land on whole ticks: 33.3 ms each.
        var timed = Phrase([60, 60, 60]);
        timed = timed with { DurationsMs = [0, 33.3, 33.3, 33.3, 33.3] };
        var line = Line([60, 60, 60]) with { Phrases = [timed] };
        var root = Parse(UstxExport.Build([line], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        var notes = ((List<object>)part["notes"]).Cast<Dictionary<object, object>>().Select(n => (Start: int.Parse((string)n["position"], System.Globalization.CultureInfo.InvariantCulture), Length: int.Parse((string)n["duration"], System.Globalization.CultureInfo.InvariantCulture))).ToList();
        Assert.All(notes.Zip(notes.Skip(1)), pair => Assert.True(pair.First.Start + pair.First.Length <= pair.Second.Start));
    }

    [Fact]
    public void SingerIdIsThePathBelowSingers()
    {
        Assert.Equal(@"bank\singers\emerald", UstxExport.SingerId("/home/u/OpenUtau/Singers/bank/singers/emerald"));
        Assert.Equal("bank/singers/emerald", UstxExport.SingerId("/home/u/OpenUtau/Singers/bank/singers/emerald", '/'));
    }

    [Fact]
    public void VoiceColorIsWrittenAsClrExpressionOfEveryPhoneme()
    {
        var root = Parse(UstxExport.Build([Line([60, 62, 64], "Soft")], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        var note = (Dictionary<object, object>)((List<object>)part["notes"])[0];
        var expressions = ((List<object>)note["phoneme_expressions"]).Cast<Dictionary<object, object>>().ToList();
        Assert.Single(expressions);
        Assert.Equal(("clr", "1"), ((string)expressions[0]["abbr"], (string)expressions[0]["value"]));
        var track = (Dictionary<object, object>)((List<object>)root["tracks"])[0];
        Assert.Equal(["Power", "Soft"], ((List<object>)track["voice_color_names"]).Cast<string>());
        Assert.Equal("OpenUtau.Core.DiffSinger.DiffSingerRussianPhonemizer", (string)track["phonemizer"]);
    }
}
