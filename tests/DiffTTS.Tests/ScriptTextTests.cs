using DiffTTS.Core.Text;

namespace DiffTTS.Tests;

public class ScriptTextTests
{
    [Fact]
    public void EveryNonEmptyRowBecomesALineAndEmptyRowsAreDropped()
    {
        Assert.Equal(["one", "two", "three"], ScriptText.ToLines("one\r\n\r\n  \ntwo\rthree\n"));
        Assert.Empty(ScriptText.ToLines("\n \r\n\t"));
    }

    [Fact]
    public void ALongRowIsSplitAtSentenceEndsWithEachLinePackedUpToTheLimit()
    {
        var text = "First sentence here. Second one is a bit longer! Is the third a question? Fourth ends it.";
        var lines = ScriptText.ToLines(text, 45);

        Assert.Equal(["First sentence here.", "Second one is a bit longer!", "Is the third a question? Fourth ends it."], lines);
        Assert.All(lines, l => Assert.True(l.Length <= 45));
        Assert.Equal(text, string.Join(" ", lines));
    }

    [Fact]
    public void ASentenceWithoutEndMarksIsCutAtCommasThenSpaces()
    {
        var text = "alpha beta, gamma delta, epsilon zeta eta theta iota kappa lambda mu";
        var lines = ScriptText.ToLines(text, 30);

        Assert.All(lines, l => Assert.True(l.Length <= 30, l));
        Assert.Equal("alpha beta, gamma delta,", lines[0]);
        Assert.Equal(text, string.Join(" ", lines));
    }

    [Fact]
    public void ATextWithoutSpacesIsCutAtTheLimitAndCjkSentencesSplitAtTheirEndMarks()
    {
        Assert.Equal([new string('a', 10), new string('a', 10), new string('a', 5)], ScriptText.ToLines(new string('a', 25), 10));
        Assert.Equal(["\u4eca\u65e5\u306f\u3002", "\u3044\u3044\u5929\u6c17\u3067\u3059\u306d\uff01"], ScriptText.ToLines("\u4eca\u65e5\u306f\u3002\u3044\u3044\u5929\u6c17\u3067\u3059\u306d\uff01", 8));
    }

    [Fact]
    public void ShortSingleRowsArePastedAsTheyAre()
    {
        Assert.False(ScriptText.NeedsSplitting("just a line"));
        Assert.True(ScriptText.NeedsSplitting("two\nlines"));
        Assert.True(ScriptText.NeedsSplitting(new string('x', ScriptText.DefaultMaxChars + 1)));
    }
}
