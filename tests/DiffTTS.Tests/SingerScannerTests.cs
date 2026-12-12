using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class SingerScannerTests
{
    private static void Singer(string root, string relative, string character = "character.yaml")
    {
        var dir = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.Combine(dir, "dsdur"));
        File.WriteAllText(Path.Combine(dir, character), "name: x");
        File.WriteAllText(Path.Combine(dir, "dsconfig.yaml"), "");
        File.WriteAllText(Path.Combine(dir, "dsdur", "character.yaml"), "name: inner");
        File.WriteAllText(Path.Combine(dir, "dsdur", "dsconfig.yaml"), "");
    }

    [Fact]
    public void FindsSingersAtAnyDepthAndNotInsideASinger()
    {
        var root = Directory.CreateTempSubdirectory("difftts-singers").FullName;
        Singer(root, "A");
        Singer(root, "Bank/singers/B");
        Singer(root, "Deep/x/y/z/C", "Character.YAML");
        Directory.CreateDirectory(Path.Combine(root, "Empty/none"));
        var found = SingerScanner.Find(root).Select(p => Path.GetRelativePath(root, p)).ToList();
        Assert.Equal(["A", Path.Combine("Bank", "singers", "B"), Path.Combine("Deep", "x", "y", "z", "C")], found);
    }

    [Fact]
    public void TheRootItselfCanBeASinger()
    {
        var root = Directory.CreateTempSubdirectory("difftts-singer").FullName;
        Singer(root, ".");
        Assert.Equal([root], SingerScanner.Find(root));
    }
}
