using DiffTTS.Core.G2p;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Synthesis;

/// <summary>A phoneme placed in a phrase. WordIndex is -1 for pauses added between words.</summary>
public sealed record LaidPhoneme(string Symbol, int WordIndex, bool IsVowel, bool IsPause);

/// <summary>
/// DiffSinger "word": phonemes from one vowel onset to the next. Consonants before a vowel belong to the previous group; group 0 is SP plus the leading consonants of the phrase.
/// </summary>
public sealed record PhonemeGroup(IReadOnlyList<int> PhonemeIndexes, bool IsRest);

/// <param name="Lang">Language the word was converted with (its G2P and aligner).</param>
/// <param name="Reading">How the word is read when it differs from the text: hiragana for Japanese, pinyin with tone numbers for Mandarin.</param>
public sealed record LaidWord(string Text, TokenKind Kind, string[] Phonemes, string[] Rejected, string Lang = "", string? Reading = null);

/// <summary>Phonemes of one sentence and their grouping, before any timing is known.</summary>
public sealed class PhraseLayout
{
    private PhraseLayout(IReadOnlyList<LaidWord> words, IReadOnlyList<LaidPhoneme> phonemes, IReadOnlyList<PhonemeGroup> groups, char endMark)
    {
        Words = words;
        Phonemes = phonemes;
        Groups = groups;
        EndMark = endMark;
    }

    public IReadOnlyList<LaidWord> Words { get; }
    public IReadOnlyList<LaidPhoneme> Phonemes { get; }
    public IReadOnlyList<PhonemeGroup> Groups { get; }
    public char EndMark { get; }

    /// <summary>Converts a sentence to phonemes and groups them the way OpenUtau DiffSingerBasePhonemizer does (ProcessWord / ProcessPart).</summary>
    /// <remarks>Each word uses the G2P of its language: the tag in the text, else the language of its script.</remarks>
    public static PhraseLayout Build(Sentence sentence, G2pSet g2p)
    {
        var hasKana = sentence.Tokens.Any(t => ScriptLanguage.HasKana(t.Text));
        var words = new List<LaidWord>();
        LaidWord Convert(string text, TokenKind kind, string lang, string? reading = null)
        {
            var wordG2p = g2p.TryFor(lang) ?? g2p.For(g2p.Primary);
            lang = wordG2p.Profile.LangCode.Length > 0 ? wordG2p.Profile.LangCode : lang;
            var result = kind == TokenKind.PhonemeHint ? wordG2p.Hint(text)
                : lang == "ja" ? JapaneseFrontend.Phonemize(reading ?? JapaneseFrontend.ToHiragana(text), wordG2p)
                : lang == "zh" ? wordG2p.Word(ChineseFrontend.WithoutTone(reading ?? text))
                : wordG2p.Word(text);
            return new LaidWord(text, kind, result.Phonemes, result.Rejected, lang, reading);
        }
        foreach (var token in sentence.Tokens)
        {
            if (token.Kind == TokenKind.Pause)
            {
                words.Add(new LaidWord(token.Text, token.Kind, ["SP"], [], token.Lang ?? g2p.Primary));
                continue;
            }
            var lang = token.Lang ?? (token.Kind == TokenKind.Word ? ScriptLanguage.Detect(token.Text, g2p.Primary, hasKana) : g2p.Primary);
            if (token.Kind == TokenKind.Word && lang is "ja" or "zh")
            {
                // Unspaced CJK text: the language frontend splits it into words and gives their readings.
                var parts = lang == "ja" ? JapaneseFrontend.Words(token.Text) : ChineseFrontend.Words(token.Text);
                words.AddRange(parts.Select(p => Convert(p.Surface, TokenKind.Word, p.Lang ?? lang, p.Lang is null ? p.Reading : null)));
                continue;
            }
            words.Add(Convert(token.Text, token.Kind, lang));
        }
        return FromWords(words, g2p, sentence.EndMark);
    }

    /// <summary>Groups words whose phonemes are already known (for example after the user edited them).</summary>
    public static PhraseLayout FromWords(IReadOnlyList<LaidWord> words, G2pSet g2pSet, char endMark)
    {
        var phonemes = new List<LaidPhoneme> { new("SP", -1, true, true) };
        var isStart = new List<bool> { true };
        for (var w = 0; w < words.Count; w++)
        {
            var symbols = words[w].Phonemes;
            if (words[w].Kind == TokenKind.Pause)
            {
                phonemes.Add(new LaidPhoneme("SP", w, true, true));
                isStart.Add(true);
                continue;
            }
            if (symbols.Length == 0)
            {
                continue;
            }
            var g2p = g2pSet.For(words[w].Lang.Length > 0 ? words[w].Lang : g2pSet.Primary);
            foreach (var symbol in symbols)
            {
                if (!g2p.IsValidSymbol(symbol))
                {
                    throw new InvalidDataException($"Type of symbol \"{symbol}\" is not defined. Add it to {g2p.DictionaryPath}.");
                }
            }
            var vowel = symbols.Select(g2p.IsVowel).ToArray();
            var glide = symbols.Select(g2p.IsGlide).ToArray();
            var starts = new bool[vowel.Length];
            if (!vowel.Any(v => v))
            {
                starts[0] = true;
            }
            for (var i = 0; i < vowel.Length; i++)
            {
                if (!vowel[i])
                {
                    continue;
                }
                // Consonant-glide-vowel: the glide opens the group.
                if (i >= 2 && glide[i - 1] && !vowel[i - 2])
                {
                    starts[i - 1] = true;
                }
                else
                {
                    starts[i] = true;
                }
            }
            for (var i = 0; i < symbols.Length; i++)
            {
                phonemes.Add(new LaidPhoneme(symbols[i], w, vowel[i], symbols[i] is "SP" or "AP"));
                isStart.Add(starts[i]);
            }
        }

        var groups = new List<PhonemeGroup>();
        var current = new List<int>();
        for (var i = 0; i < phonemes.Count; i++)
        {
            if (isStart[i] && current.Count > 0)
            {
                groups.Add(MakeGroup(current, phonemes));
                current = [];
            }
            current.Add(i);
        }
        groups.Add(MakeGroup(current, phonemes));
        return new PhraseLayout(words, phonemes, groups, endMark);
    }

    private static PhonemeGroup MakeGroup(List<int> indexes, List<LaidPhoneme> phonemes) =>
        new(indexes, indexes.All(i => phonemes[i].IsPause || !phonemes[i].IsVowel));
}
