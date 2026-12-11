using DiffTTS.Core.Util;
using OpenUtau.Api;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Word mode groups for the variance (and pitch) linguistic encoder: DiffSinger "words" start at each vowel.</summary>
public static class DsWordDivision
{
    /// <summary>
    /// Ported from OpenUtau DiffSingerUtils.WordDivAndDur. The first and last segment are the head and tail padding (OpenUtau PhoneIndex -1): they never count as vowels, and the tail is a word of its own.
    /// </summary>
    public static (long[] WordDiv, long[] WordDur) Compute(IReadOnlyList<string> phonemes, long[] phDur, Func<string, bool> isVowel)
    {
        if (phonemes.Count == 0)
        {
            throw new InvalidDataException("DiffSinger word mode requires at least one phoneme.");
        }
        if (phDur.Length != phonemes.Count)
        {
            throw new InvalidDataException($"DiffSinger word mode duration length mismatch: {phDur.Length} durations for {phonemes.Count} padded tokens.");
        }
        var vowelIds = Enumerable.Range(1, Math.Max(0, phonemes.Count - 2)).Where(i => isVowel(phonemes[i])).ToArray();
        if (vowelIds.Length == 0)
        {
            // The last real phoneme (the tail SP is the last segment).
            vowelIds = [phonemes.Count - 2];
        }
        var tailIndex = phonemes.Count - 1;
        var wordDiv = new List<long> { vowelIds[0] };
        for (var i = 1; i < vowelIds.Length; i++)
        {
            wordDiv.Add(vowelIds[i] - vowelIds[i - 1]);
        }
        wordDiv.Add(tailIndex - vowelIds[^1]);
        wordDiv.Add(1);
        if (wordDiv.Any(d => d <= 0))
        {
            throw new InvalidDataException("DiffSinger word mode generated an empty word division.");
        }
        if (wordDiv.Sum() != phDur.Length)
        {
            throw new InvalidDataException($"DiffSinger word mode division mismatch: word_div sums to {wordDiv.Sum()} for {phDur.Length} padded tokens.");
        }
        var wordDur = new long[wordDiv.Count];
        var offset = 0;
        for (var i = 0; i < wordDiv.Count; i++)
        {
            var length = (int)wordDiv[i];
            long sum = 0;
            for (var j = 0; j < length; j++)
            {
                sum += phDur[offset + j];
            }
            wordDur[i] = sum;
            offset += length;
        }
        return ([.. wordDiv], wordDur);
    }

    /// <summary>Checks that every phrase phoneme (not the padding) has a type in the model's dsdict, then groups the phrase. Ported from OpenUtau DiffSingerVariance.Process / DiffSingerPitch.Process.</summary>
    public static (long[] WordDiv, long[] WordDur) Compute(DsModelFiles files, G2pDictionary dictionary, IReadOnlyList<string> phonemes, long[] phDur)
    {
        foreach (var symbol in phonemes.Skip(1).Take(Math.Max(0, phonemes.Count - 2)))
        {
            if (!dictionary.IsValidSymbol(symbol))
            {
                throw new InvalidDataException($"Type definition of symbol \"{symbol}\" not found. Consider adding it to {Path.Combine(files.Directory, "dsdict.yaml")}.");
            }
        }
        return Compute(phonemes, phDur, dictionary.IsVowel);
    }

    /// <summary>
    /// Vowel table of a variance or pitch model, read from the dsdict.yaml next to its dsconfig.yaml; SP and AP always count as vowels.
    /// Ported from OpenUtau DiffSingerVariance.LoadG2p.
    /// </summary>
    public static G2pDictionary LoadDictionary(DsModelFiles files)
    {
        var path = PathResolver.Resolve(files.Directory, "dsdict.yaml")
            ?? throw new FileNotFoundException($"{files.ConfigPath}: word mode (predict_dur: true) needs dsdict.yaml next to it for vowel types, but it was not found.");
        var data = Yaml.Deserializer.Deserialize<G2pDictionaryData>(File.ReadAllText(path));
        var builder = G2pDictionary.NewBuilder();
        builder.Load(data);
        builder.AddSymbol("SP", true);
        builder.AddSymbol("AP", true);
        return builder.Build();
    }
}
