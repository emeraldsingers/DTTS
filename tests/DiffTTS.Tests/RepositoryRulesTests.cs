namespace DiffTTS.Tests;

public class RepositoryRulesTests
{
    /// <summary>
    /// CLAUDE.md: source code and views are ASCII only; non-ASCII text belongs in data or resource files (UI strings in Assets/Strings.*.axaml).
    /// Ported third-party code is exempt.
    /// </summary>
    [Fact]
    public void SourceFilesAreAscii()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DiffTTS.slnx")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        var offenders = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.axaml", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).StartsWith("Strings.", StringComparison.Ordinal)))
            .Concat(Directory.EnumerateFiles(Path.Combine(root.FullName, "tests"), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}ThirdParty{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Any(c => c > 127))
            .Select(f => Path.GetRelativePath(root.FullName, f))
            .ToList();
        Assert.Empty(offenders);
    }

    private static string[] StringKeys(string root) =>
        [.. System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(root, "src", "DiffTTS.App", "Assets", "Strings.ru.axaml")), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];

    private static string RepoRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DiffTTS.slnx")))
        {
            root = root.Parent;
        }
        return root!.FullName;
    }

    /// <summary>A duplicate key crashes the app at startup, and nothing else notices before the app is run.</summary>
    [Fact]
    public void UiStringKeysAreUnique()
    {
        var keys = StringKeys(RepoRoot());
        Assert.Empty(keys.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void EveryLiteralUiStringKeyIsDefined()
    {
        var root = RepoRoot();
        var defined = Directory.EnumerateFiles(Path.Combine(root, "src", "DiffTTS.App", "Assets"), "*.axaml")
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value))
            .ToHashSet();
        var used = Directory.EnumerateFiles(Path.Combine(root, "src", "DiffTTS.App"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal)) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !Path.GetFileName(f).StartsWith("Strings.", StringComparison.Ordinal))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "(?:Strings\\.(?:Get|Format)\\(\"|DynamicResource )([A-Za-z]+\\.[A-Za-z0-9.]*[A-Za-z0-9])[\"}]").Select(m => m.Groups[1].Value))
            .Distinct();
        Assert.Empty(used.Where(k => !defined.Contains(k)).Order());
    }

    /// <summary>A language file may not define keys the base (Russian) file lacks, and should translate every key.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("uk")]
    public void TranslationsHaveTheSameKeysAsTheRussianFile(string code)
    {
        var root = RepoRoot();
        var ru = StringKeys(root).ToHashSet();
        var other = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(root, "src", "DiffTTS.App", "Assets", $"Strings.{code}.axaml")), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Empty(other.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(ru.Except(other).Order());
        Assert.Empty(other.Except(ru).Order());
    }
}
