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
        >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= 'À' and <= 'ɏ' => Script.Latin,
        >= 'Ѐ' and <= 'ӿ' => Script.Cyrillic,
        >= '぀' and <= 'ヿ' or >= 'ㇰ' and <= 'ㇿ' or >= 'ｦ' and <= 'ﾟ' => Script.Kana,
        >= '一' and <= '鿿' or >= '㐀' and <= '䶿' or '々' => Script.Han,
        >= '가' and <= '힯' or >= 'ᄀ' and <= 'ᇿ' or >= '㄰' and <= '㆏' => Script.Hangul,
        _ => Script.Other,
    };
}
