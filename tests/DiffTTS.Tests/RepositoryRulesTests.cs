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
}
