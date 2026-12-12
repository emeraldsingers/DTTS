namespace DiffTTS.Core.Voices;

/// <summary>Finds OpenUtau DiffSinger singer folders under a folder, the way OpenUtau scans its Singers folder: any depth, a singer being a folder with character.yaml and dsconfig.yaml.</summary>
public static class SingerScanner
{
    public const int MaxDepth = 8;

    public static bool IsSinger(string dir) => HasFile(dir, "character.yaml") && HasFile(dir, "dsconfig.yaml");

    /// <summary>The singer folders at or below <paramref name="root"/>, sorted by path. A singer's own subfolders (dsdur, dsvariance, ...) are not searched.</summary>
    public static IReadOnlyList<string> Find(string root)
    {
        var found = new List<string>();
        Walk(root, 0, found);
        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    private static void Walk(string dir, int depth, List<string> found)
    {
        if (IsSinger(dir))
        {
            found.Add(dir);
            return;
        }
        if (depth >= MaxDepth)
        {
            return;
        }
        try
        {
            foreach (var child in Directory.EnumerateDirectories(dir).Where(d => !Path.GetFileName(d).StartsWith('.')))
            {
                Walk(child, depth + 1, found);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read has no singers for us.
        }
    }

    private static bool HasFile(string dir, string name)
    {
        try
        {
            return Directory.EnumerateFiles(dir).Any(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
