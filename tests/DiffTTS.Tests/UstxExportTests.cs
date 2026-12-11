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
        new(@"C:\OpenUtau\Singers\bank\singers\emerald", Banks, color, "DiffSingerRussianPhonemizer", "ta on", [Phrase(midi)], pause);

    [Fact]
    public void NotesFollowGroupsAndPullLeadingConsonantsIn()
    {
        var root = Parse(UstxExport.Build([Line([60, 62.25f, 64])], "demo"));
        var part = (Dictionary<object, object>)((List<object>)root["voice_parts"])[0];
        var notes = ((List<object>)part["notes"]).Cast<Dictionary<object, object>>().ToList();
        Assert.Equal(2, notes.Count);
        Assert.Equal(["0", "150"], notes.Select(n => (string)n["position"]));
        Assert.Equal(["150", "350"], notes.Select(n => (string)n["duration"]));
        Assert.Equal(["[t a]", "[o n]"], notes.Select(n => (string)n["lyric"]));
        Assert.Equal(["62", "64"], notes.Select(n => (string)n["tone"]));
        Assert.Equal("25", (string)notes[0]["tuning"]);
        Assert.Equal("500", (string)part["duration"]);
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
        Assert.Equal(2, expressions.Count);
        Assert.All(expressions, e => Assert.Equal(("clr", "1"), ((string)e["abbr"], (string)e["value"])));
        var track = (Dictionary<object, object>)((List<object>)root["tracks"])[0];
        Assert.Equal(["Power", "Soft"], ((List<object>)track["voice_color_names"]).Cast<string>());
        Assert.Equal("OpenUtau.Core.DiffSinger.DiffSingerRussianPhonemizer", (string)track["phonemizer"]);
    }
}
