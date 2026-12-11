namespace DiffTTS.Core.Text;

/// <summary>Guesses the language of a word from its script when the text has no language tag.</summary>
public static class ScriptLanguage
{
    private enum Script
    {
        Other,
        Latin,
        Cyrillic,
        Kana,
        Han,
        Hangul,
    }

    /// <summary>Script default languages; the primary language wins when it uses the same script.</summary>
    private static readonly Dictionary<Script, string[]> Languages = new()
    {
        [Script.Latin] = ["en", "es", "fr", "de", "it", "pt", "fil"],
        [Script.Cyrillic] = ["ru", "uk"],
        [Script.Kana] = ["ja"],
        [Script.Han] = ["zh", "ja"],
        [Script.Hangul] = ["ko"],
    };

    /// <param name="sentenceHasKana">Han characters in a sentence that also has kana are read as Japanese.</param>
    public static string Detect(string word, string primary, bool sentenceHasKana)
    {
        var script = Dominant(word);
        if (script == Script.Other || !Languages.TryGetValue(script, out var candidates))
        {
            return primary;
        }
        if (candidates.Contains(primary))
        {
            return primary;
        }
        if (script == Script.Han && sentenceHasKana)
        {
            return "ja";
        }
        return candidates[0];
    }

    /// <summary>
    /// Main language of a text when nobody chose one: the language of the script with the most letters, limited to <paramref name="supported"/>
    /// (Han without kana is Chinese if supported). Returns <paramref name="fallback"/> when the text has no letters or no supported language matches.
    /// </summary>
    public static string GuessPrimary(string text, IReadOnlyCollection<string> supported, string fallback)
    {
        var scripts = text.Select(Of).Where(s => s != Script.Other).GroupBy(s => s).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        if (scripts.Contains(Script.Kana) && scripts.Contains(Script.Han))
        {
            scripts.Remove(Script.Han);
            scripts.Insert(scripts.IndexOf(Script.Kana), Script.Han);
        }
        foreach (var script in scripts)
        {
            var candidates = script == Script.Han && scripts.Contains(Script.Kana) ? ["ja"] : Languages[script];
            if (candidates.Contains(fallback))
            {
                return fallback;
            }
            if (candidates.FirstOrDefault(supported.Contains) is { } lang)
            {
                return lang;
            }
        }
        return fallback;
    }

    public static bool HasKana(string text) => text.Any(c => Of(c) == Script.Kana);

    private static Script Dominant(string word)
    {
        var counts = word.GroupBy(Of).Where(g => g.Key != Script.Other).Select(g => (g.Key, Count: g.Count())).ToList();
        if (counts.Count == 0)
        {
            return Script.Other;
        }
        // Kanji with okurigana is Japanese.
        if (counts.Any(c => c.Key == Script.Kana))
        {
            return Script.Kana;
        }
        return counts.MaxBy(c => c.Count).Key;
    }

    private static Script Of(char c) => c switch
    {
        >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '\u00C0' and <= '\u024F' => Script.Latin,
        >= '\u0400' and <= '\u04FF' => Script.Cyrillic,
        >= '\u3040' and <= '\u30FF' or >= '\u31F0' and <= '\u31FF' or >= '\uFF66' and <= '\uFF9F' => Script.Kana,
        >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or '\u3005' => Script.Han,
        >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F' => Script.Hangul,
        _ => Script.Other,
    };
}
