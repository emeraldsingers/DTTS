using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class SupertonicTests
{
    private static string Model(params string[] styles)
    {
        var dir = Directory.CreateTempSubdirectory("difftts-st").FullName;
        var model = Path.Combine(dir, "supertonic-3");
        Directory.CreateDirectory(Path.Combine(model, "onnx"));
        Directory.CreateDirectory(Path.Combine(model, "voice_styles"));
        File.WriteAllText(Path.Combine(model, "onnx", "duration_predictor.onnx"), "x");
        File.WriteAllText(Path.Combine(model, "onnx", "vector_estimator.onnx"), "x");
        foreach (var style in styles)
        {
            File.WriteAllText(Path.Combine(model, "voice_styles", style + ".json"), "{}");
        }
        return dir;
    }

    [Fact]
    public void CatalogListsEveryVoiceStyleWithTheModelLanguages()
    {
        var entries = TtsCatalog.Scan([Model("M2", "F1", "M1")]);
        Assert.Equal(["Supertonic 3 / F1", "Supertonic 3 / M1", "Supertonic 3 / M2"], entries.Select(e => e.Label));
        Assert.All(entries, e => Assert.Equal(ProsodyServices.SupertonicEngine, e.Voice.Engine));
        Assert.All(entries, e => Assert.True(e.Speaks("ja") && e.Speaks("ru") && e.Speaks("fr") && !e.Speaks("zh")));
        Assert.Equal(["F1", "M1", "M2"], entries.Select(e => e.Voice.Voice));
    }

    [Fact]
    public void AFolderWithoutTheModelFilesIsNotListed()
    {
        var root = Directory.CreateTempSubdirectory("difftts-st").FullName;
        Directory.CreateDirectory(Path.Combine(root, "supertonic-3", "voice_styles"));
        Assert.Empty(TtsCatalog.Scan([root]));
    }

    [Fact]
    public void JapaneseRunsAreReadFromTheirHiraganaReadings()
    {
        // "kyou wa ii tenki desu ne": kanji words carry their readings, kana words and punctuation stay as written.
        var words = new LaidWord[]
        {
            new("\u4eca\u65e5", TokenKind.Word, [], [], "ja", "\u304d\u3087\u3046"),
            new("\u306f", TokenKind.Word, [], [], "ja"),
            new("\u5929\u6c17", TokenKind.Word, [], [], "ja", "\u3066\u3093\u304d"),
        };
        var run = new LanguageRun("ja", words, [0, 1, 2], "\u4eca\u65e5\u306f\u5929\u6c17", false, true);
        Assert.Equal("\u304d\u3087\u3046\u306f\u3066\u3093\u304d", ProsodyTransfer.ReadingText(run));
    }

    [Fact]
    public void PunctuationInsideARunSurvivesTheReadingReplacement()
    {
        var words = new LaidWord[]
        {
            new("\u4eca\u65e5", TokenKind.Word, [], [], "ja", "\u304d\u3087\u3046"),
            new("\u5929\u6c17", TokenKind.Word, [], [], "ja", "\u3066\u3093\u304d"),
        };
        var run = new LanguageRun("ja", words, [0, 1], "\u4eca\u65e5\u3001\u5929\u6c17", false, true);
        Assert.Equal("\u304d\u3087\u3046\u3001\u3066\u3093\u304d", ProsodyTransfer.ReadingText(run));
    }
}
