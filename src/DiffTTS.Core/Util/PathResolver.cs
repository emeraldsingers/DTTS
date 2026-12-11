namespace DiffTTS.Core.Util;

/// <summary>Resolves paths written on Windows (any letter case, either slash) against the real file system.</summary>
public static class PathResolver
{
    /// <summary>Returns the existing path for <paramref name="relative"/> under <paramref name="baseDir"/>, matching each segment case-insensitively when the exact name does not exist. Returns null when nothing matches.</summary>
    public static string? Resolve(string baseDir, string relative)
    {
        var exact = Path.GetFullPath(Path.Combine(baseDir, relative.Replace('\\', '/')));
        if (File.Exists(exact) || Directory.Exists(exact))
        {
            return exact;
        }
        var current = Path.GetFullPath(baseDir);
        foreach (var segment in relative.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }
            var candidate = Path.Combine(current, segment);
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                current = candidate;
                continue;
            }
            if (!Directory.Exists(current))
            {
                return null;
            }
            var match = Directory.EnumerateFileSystemEntries(current)
                .FirstOrDefault(e => string.Equals(Path.GetFileName(e), segment, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                return null;
            }
            current = match;
        }
        return current;
    }

    public static string ResolveOrThrow(string baseDir, string relative, string what) =>
        Resolve(baseDir, relative) ?? throw new FileNotFoundException($"{what} not found: {relative} (relative to {baseDir})");
}
