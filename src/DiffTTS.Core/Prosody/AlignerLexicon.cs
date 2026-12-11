using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Prosody;

/// <summary>Turns a word's voicebank phonemes into aligner phones, one list per phoneme (empty when the phoneme has no counterpart).</summary>
public interface IAlignerLexicon
{
    IReadOnlyList<string>[] PhonesFor(LaidWord word);
}

/// <summary>
/// Mandarin for the MFA mandarin_mfa model, built from the word's pinyin (with tone) because the model marks tone on the vowel.
/// The rule tables live in data/aligners/mfa-zh.tsv. The initial phoneme gets the consonant, the final gets the rest; y/w initials take the glide.
/// </summary>
public sealed class MandarinAlignerLexicon : IAlignerLexicon
{
    private readonly Dictionary<string, string> initials = [];
    private readonly Dictionary<string, string> glides = [];
    private readonly Dictionary<string, string> finals = [];
    private readonly List<(string Final, string[] After, string Phones)> finalsAfter = [];
    private readonly Dictionary<int, string> tones = [];
    private readonly Dictionary<string, string> neutral = [];
    private string onset = "";

    public MandarinAlignerLexicon(string tablePath)
    {
        var section = "";
        foreach (var raw in File.ReadAllLines(tablePath))
        {
            if (raw.Length == 0 || raw[0] == '#')
            {
                continue;
            }
            if (raw[0] == '[')
            {
                section = raw.Trim('[', ']');
                continue;
            }
            var parts = raw.Split('\t');
            switch (section)
            {
                case "initial": initials[parts[0]] = parts[1]; break;
                case "glide": glides[parts[0]] = parts[1]; break;
                case "final": finals[parts[0]] = parts[1]; break;
                case "final-after": finalsAfter.Add((parts[0], parts[1].Split(' '), parts[2])); break;
                case "tone": tones[int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture)] = parts[1]; break;
                case "neutral": neutral[parts[0]] = parts[1]; break;
                case "onset": onset = parts[0]; break;
                default: throw new InvalidDataException($"{tablePath}: unknown section [{section}].");
            }
        }
    }

    public IReadOnlyList<string>[] PhonesFor(LaidWord word)
    {
        var result = word.Phonemes.Select(_ => (IReadOnlyList<string>)[]).ToArray();
        if (word.Phonemes.Length == 0)
        {
            return result;
        }
        var (consonant, final) = Syllable(word.Reading ?? word.Text);
        if (word.Phonemes.Length == 1)
        {
            result[0] = [.. consonant, .. final];
            return result;
        }
        // Zero-initial y/w syllables: the glide belongs to the y/w phoneme.
        if (consonant.Count == 0 && final.Count > 1 && glides.Values.Count > 0 && IsGlidePhone(final[0]))
        {
            consonant = [final[0]];
            final = final[1..];
        }
        result[0] = consonant;
        result[^1] = final;
        return result;
    }

    /// <summary>MFA phones of a TONE3 pinyin syllable, split into the initial consonant (or glottal onset) and the rest.</summary>
    public (List<string> Consonant, List<string> Final) Syllable(string pinyinTone3)
    {
        var tone = ChineseFrontend.Tone(pinyinTone3);
        var syllable = ChineseFrontend.WithoutTone(pinyinTone3).ToLowerInvariant().Replace('\u00FC', 'v');
        var initial = "";
        var isGlideSyllable = glides.TryGetValue(syllable, out var glideFinal);
        string final;
        if (isGlideSyllable)
        {
            final = glideFinal!;
        }
        else
        {
            initial = initials.Keys.Where(i => syllable.StartsWith(i, StringComparison.Ordinal) && syllable.Length > i.Length).MaxBy(i => i.Length) ?? "";
            final = syllable[initial.Length..];
            if (initial is "j" or "q" or "x" && final.StartsWith('u'))
            {
                final = "v" + final[1..];
            }
        }
        var ipa = finalsAfter.FirstOrDefault(f => f.Final == final && f.After.Contains(initial)).Phones
            ?? (tone == 5 ? neutral.GetValueOrDefault(final) : null)
            ?? finals.GetValueOrDefault(final)
            ?? throw new ArgumentException($"Unknown pinyin final \"{final}\" in \"{pinyinTone3}\".", nameof(pinyinTone3));
        var finalPhones = ipa.Replace("T", tones.GetValueOrDefault(tone, ""), StringComparison.Ordinal).Split(' ').ToList();
        var consonant = initials.TryGetValue(initial, out var c) ? [c]
            : initial.Length == 0 && !isGlideSyllable && onset.Length > 0 ? [onset]
            : new List<string>();
        return (consonant, finalPhones);
    }

    /// <summary>Glides are the first phones of the y/w spellings' finals (j, w, the rounded glide).</summary>
    private bool IsGlidePhone(string phone) =>
        glides.Values.Select(f => finals.GetValueOrDefault(f)?.Split(' ')[0]).Any(p => p == phone && !p.Contains('T', StringComparison.Ordinal));
}
