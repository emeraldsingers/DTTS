namespace DiffTTS.Core.DiffSinger;

/// <summary>Different names for the same phoneme across voicebank generations. A model that lacks one name is fed the other.</summary>
public static class PhonemeAliases
{
    private static readonly (string A, string B)[] Pairs =
    [
        // Russian: newer smok banks use the left names, older models the right ones.
        ("ru/A", "ru/ax"),
        ("ru/E", "ru/x"),
        ("ru/Y", "ru/ex"),
        ("ru/pj", "ru/py"),
        ("ru/bj", "ru/by"),
        ("ru/tj", "ru/ty"),
        ("ru/dj", "ru/dy"),
        ("ru/kj", "ru/ky"),
        ("ru/gj", "ru/gy"),
        ("ru/fj", "ru/fy"),
        ("ru/vj", "ru/vy"),
        ("ru/shj", "ru/shy"),
        ("ru/zj", "ru/zy"),
        ("ru/hj", "ru/hy"),
        ("ru/mj", "ru/my"),
        ("ru/nj", "ru/ny"),
        ("ru/lj", "ru/ly"),
        ("ru/rj", "ru/ry"),
        ("ru/c", "ru/ts"),
        ("ru/sj", "ru/sy"),
    ];

    private static readonly Dictionary<string, string[]> Map = Pairs
        .SelectMany(p => new[] { (p.A, p.B), (p.B, p.A) })
        .GroupBy(p => p.Item1, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Select(p => p.Item2).ToArray(), StringComparer.Ordinal);

    public static IReadOnlyList<string> Of(string phoneme) => Map.TryGetValue(phoneme, out var aliases) ? aliases : [];
}
