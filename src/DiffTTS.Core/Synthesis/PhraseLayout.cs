using DiffTTS.Core.G2p;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Synthesis;

/// <summary>A phoneme placed in a phrase. WordIndex is -1 for pauses added between words.</summary>
public sealed record LaidPhoneme(string Symbol, int WordIndex, bool IsVowel, bool IsPause);

/// <summary>
/// DiffSinger "word": phonemes from one vowel onset to the next. Consonants before a vowel belong to the previous group; group 0 is SP plus the leading consonants of the phrase.
/// </summary>
public sealed record PhonemeGroup(IReadOnlyList<int> PhonemeIndexes, bool IsRest);

public sealed record LaidWord(string Text, TokenKind Kind, string[] Phonemes, string[] Rejected);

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
    public static PhraseLayout Build(Sentence sentence, DsG2p g2p)
    {
        var words = new List<LaidWord>();
        var phonemes = new List<LaidPhoneme> { new("SP", -1, true, true) };
        var isStart = new List<bool> { true };
        foreach (var token in sentence.Tokens)
        {
            if (token.Kind == TokenKind.Pause)
            {
                words.Add(new LaidWord(token.Text, token.Kind, ["SP"], []));
                phonemes.Add(new LaidPhoneme("SP", words.Count - 1, true, true));
                isStart.Add(true);
                continue;
            }
            var result = token.Kind == TokenKind.PhonemeHint ? g2p.Hint(token.Text) : g2p.Word(token.Text);
            words.Add(new LaidWord(token.Text, token.Kind, result.Phonemes, result.Rejected));
            if (result.Phonemes.Length == 0)
            {
                continue;
            }
            foreach (var symbol in result.Phonemes)
            {
                if (!g2p.IsValidSymbol(symbol))
                {
                    throw new InvalidDataException($"Type of symbol \"{symbol}\" is not defined. Add it to {g2p.DictionaryPath}.");
                }
            }
            var vowel = result.Phonemes.Select(g2p.IsVowel).ToArray();
            var glide = result.Phonemes.Select(g2p.IsGlide).ToArray();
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
            for (var i = 0; i < result.Phonemes.Length; i++)
            {
                var symbol = result.Phonemes[i];
                phonemes.Add(new LaidPhoneme(symbol, words.Count - 1, vowel[i], symbol is "SP" or "AP"));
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
        return new PhraseLayout(words, phonemes, groups, sentence.EndMark);
    }

    private static PhonemeGroup MakeGroup(List<int> indexes, List<LaidPhoneme> phonemes) =>
        new(indexes, indexes.All(i => phonemes[i].IsPause || !phonemes[i].IsVowel));
}
