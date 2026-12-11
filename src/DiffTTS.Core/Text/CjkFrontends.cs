using System.Text;
using DiffTTS.Core.G2p;
using NMeCab.Specialized;

namespace DiffTTS.Core.Text;

/// <summary>A word produced by a language frontend: what was written and how it is read.</summary>
public sealed record FrontendWord(string Surface, string Reading, string? Lang = null);

/// <summary>Japanese: morphemes and their pronunciation from MeCab (IPADIC), then kana to voicebank phonemes through dsdict.</summary>
public static class JapaneseFrontend
{
    private static readonly Lazy<MeCabIpaDicTagger> Tagger = new(() => MeCabIpaDicTagger.Create());
    private static readonly Lock TaggerLock = new();

    /// <summary>Splits Japanese text into morphemes with hiragana pronunciations. Latin morphemes come back with Lang "en".</summary>
    public static IReadOnlyList<FrontendWord> Words(string text)
    {
        MeCabIpaDicNode[] nodes;
        lock (TaggerLock)
        {
            nodes = Tagger.Value.Parse(text);
        }
        var result = new List<FrontendWord>();
        foreach (var node in nodes)
        {
            var surface = node.Surface;
            if (string.IsNullOrEmpty(surface))
            {
                continue;
            }
            if (surface.All(c => c < 0x80))
            {
                result.Add(new FrontendWord(surface, surface, "en"));
                continue;
            }
            var reading = node.Pronounciation is { Length: > 0 } p && p != "*" ? p
                : node.Reading is { Length: > 0 } r && r != "*" ? r
                : surface;
            result.Add(new FrontendWord(surface, ToHiragana(reading)));
        }
        return result;
    }

    /// <summary>Phonemes for a hiragana reading: longest dsdict entries first (they cover combinations like "\u3063\u3057\u3087"), romaji as a fallback, long vowel marks repeat the previous vowel.</summary>
    public static WordPhonemes Phonemize(string hiragana, DsG2p g2p)
    {
        var phonemes = new List<string>();
        var rejected = new List<string>();
        var text = ExpandLongVowels(hiragana);
        var i = 0;
        while (i < text.Length)
        {
            var matched = false;
            for (var length = Math.Min(4, text.Length - i); length >= 1 && !matched; length--)
            {
                var unit = text.Substring(i, length);
                var word = g2p.Word(unit);
                if (!word.FromG2p || word.Phonemes.Length == 0)
                {
                    var romaji = Kana.Kana.KanaToRomaji(unit, Kana.Error.Default, false).ToStr(" ");
                    word = romaji.Length > 0 && !romaji.Equals(unit, StringComparison.Ordinal) ? g2p.Word(romaji) : word;
                }
                if (word.FromG2p && word.Phonemes.Length > 0)
                {
                    phonemes.AddRange(word.Phonemes);
                    i += length;
                    matched = true;
                }
            }
            if (!matched)
            {
                rejected.Add(text[i].ToString());
                i++;
            }
        }
        return new WordPhonemes([.. phonemes], [.. rejected], true);
    }

    /// <summary>Katakana to hiragana; the object particle wo is pronounced o.</summary>
    public static string ToHiragana(string text) =>
        new([.. text.Select(c => c is >= '\u30A1' and <= '\u30F6' ? (char)(c - 0x60) : c).Select(c => c == '\u3092' ? '\u304A' : c)]);

    private static bool IsSmallKana(char c) => c is '\u3041' or '\u3043' or '\u3045' or '\u3047' or '\u3049' or '\u3083' or '\u3085' or '\u3087' or '\u308E';

    /// <summary>Replaces the long vowel mark with the vowel of the preceding kana.</summary>
    private static string ExpandLongVowels(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text)
        {
            if (c == '\u30FC' && sb.Length > 0)
            {
                // Small kana (kyo, sha...) only have a reading together with the kana before them.
                var mora = sb.Length >= 2 && IsSmallKana(sb[^1]) ? sb.ToString(sb.Length - 2, 2) : sb[^1].ToString();
                var romaji = Kana.Kana.KanaToRomaji(mora, Kana.Error.Ignore, false).ToStr("");
                var vowel = romaji.Length > 0 ? romaji[^1] : 'u';
                sb.Append(vowel switch { 'a' => '\u3042', 'i' => '\u3044', 'e' => '\u3048', 'o' => '\u304A', _ => '\u3046' });
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}

/// <summary>Mandarin: one word per character with pinyin from csharp-pinyin, read in the context of the whole run (polyphones).</summary>
public static class ChineseFrontend
{
    public static IReadOnlyList<FrontendWord> Words(string text)
    {
        var chars = text.Select(c => c.ToString()).ToList();
        var pinyin = Pinyin.Pinyin.Instance.HanziToPinyin(text, Pinyin.ManTone.Style.TONE3, Pinyin.Error.Default, false, false, false).ToStrList();
        var result = new List<FrontendWord>();
        for (var i = 0; i < chars.Count; i++)
        {
            var reading = i < pinyin.Count ? pinyin[i] : chars[i];
            if (reading.All(c => c < 0x80) && Pinyin.Pinyin.Instance.IsHanzi(chars[i]))
            {
                result.Add(new FrontendWord(chars[i], reading));
            }
            else if (chars[i].All(c => c < 0x80) && chars[i].Trim().Length > 0)
            {
                result.Add(new FrontendWord(chars[i], chars[i], "en"));
            }
        }
        return result;
    }

    /// <summary>Tone number (1-5) of a TONE3 syllable such as "hao3"; 5 for neutral or missing.</summary>
    public static int Tone(string pinyinTone3) => pinyinTone3.Length > 0 && pinyinTone3[^1] is >= '1' and <= '5' ? pinyinTone3[^1] - '0' : 5;

    public static string WithoutTone(string pinyinTone3) => pinyinTone3.TrimEnd('1', '2', '3', '4', '5');
}
