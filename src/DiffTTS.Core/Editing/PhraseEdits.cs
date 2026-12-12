using DiffTTS.Core.G2p;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;

namespace DiffTTS.Core.Editing;

/// <summary>
/// Edits of a timed phrase. Every edit returns a new phrase; the input is never changed, so undo is keeping the old value.
/// Phoneme indexes are layout indexes (0 is the leading SP, which has no duration).
/// </summary>
public static class PhraseEdits
{
    public const double MinPhonemeMs = 10;

    /// <summary>Replaces one phoneme; its duration and pitch stay.</summary>
    public static TimedPhrase ReplacePhoneme(TimedPhrase timed, int index, string symbol, G2pSet g2p)
    {
        var phoneme = timed.Layout.Phonemes[index];
        if (phoneme.WordIndex < 0 || timed.Layout.Words[phoneme.WordIndex].Kind == Text.TokenKind.Pause)
        {
            throw new ArgumentException("Pauses cannot be replaced; edit the word instead.", nameof(index));
        }
        var wordStart = FirstIndexOfWord(timed.Layout, phoneme.WordIndex);
        var symbols = timed.Layout.Words[phoneme.WordIndex].Phonemes.ToArray();
        symbols[index - wordStart] = symbol;
        return SetWordPhonemes(timed, phoneme.WordIndex, symbols, g2p);
    }

    /// <summary>
    /// Gives a word new phonemes. The word keeps its total duration (split with vowels twice as long as consonants unless the count is unchanged) and its pitch contour.
    /// </summary>
    public static TimedPhrase SetWordPhonemes(TimedPhrase timed, int wordIndex, string[] symbols, G2pSet g2p)
    {
        var layout = timed.Layout;
        var wordG2p = g2p.For(layout.Words[wordIndex].Lang.Length > 0 ? layout.Words[wordIndex].Lang : g2p.Primary);
        var invalid = symbols.Where(s => !wordG2p.IsValidSymbol(s)).ToList();
        if (invalid.Count > 0)
        {
            throw new ArgumentException($"Unknown phonemes: {string.Join(" ", invalid)}.", nameof(symbols));
        }
        var oldIndexes = Enumerable.Range(0, layout.Phonemes.Count).Where(i => layout.Phonemes[i].WordIndex == wordIndex).ToList();
        var words = layout.Words.ToArray();
        words[wordIndex] = words[wordIndex] with { Phonemes = symbols, Rejected = [] };
        var newLayout = PhraseLayout.FromWords(words, g2p, layout.EndMark);
        var newIndexes = Enumerable.Range(0, newLayout.Phonemes.Count).Where(i => newLayout.Phonemes[i].WordIndex == wordIndex).ToList();

        var wordMs = oldIndexes.Sum(i => timed.DurationsMs[i]);
        double[] wordDurations;
        if (newIndexes.Count == oldIndexes.Count)
        {
            wordDurations = [.. oldIndexes.Select(i => timed.DurationsMs[i])];
        }
        else
        {
            var weights = newIndexes.Select(i => newLayout.Phonemes[i].IsVowel ? 2.0 : 1.0).ToArray();
            wordDurations = [.. weights.Select(w => wordMs * w / weights.Sum())];
        }

        // Phonemes before the word keep their index; phonemes after it shift by the size difference.
        var shift = newIndexes.Count - oldIndexes.Count;
        var firstOld = oldIndexes.Count > 0 ? oldIndexes[0] : InsertionPoint(layout, wordIndex);
        int OldIndexOf(int newIndex) => newIndex < firstOld ? newIndex : newIndex - shift;

        var durations = new double[newLayout.Phonemes.Count];
        float[][]? pitch = timed.Pitch is null ? null : new float[newLayout.Phonemes.Count][];
        var wordPitch = timed.Pitch is null ? null
            : newIndexes.Count == oldIndexes.Count ? [.. oldIndexes.Select(i => timed.Pitch.PerPhoneme[i])]
            : ResampleWordPitch(timed, oldIndexes, wordDurations);
        for (var i = 0; i < durations.Length; i++)
        {
            var inWord = newIndexes.IndexOf(i);
            if (inWord >= 0)
            {
                durations[i] = wordDurations[inWord];
                if (pitch is not null)
                {
                    pitch[i] = wordPitch![inWord];
                }
            }
            else
            {
                durations[i] = timed.DurationsMs[OldIndexOf(i)];
                if (pitch is not null)
                {
                    pitch[i] = timed.Pitch!.PerPhoneme[OldIndexOf(i)];
                }
            }
        }
        float[]? offsets = null;
        if (timed.PitchOffsets is { } oldOffsets)
        {
            offsets = new float[newLayout.Phonemes.Count];
            var oldWord = oldIndexes.Select(i => i < oldOffsets.Length ? oldOffsets[i] : 0).ToArray();
            for (var i = 0; i < offsets.Length; i++)
            {
                var inWord = newIndexes.IndexOf(i);
                var old = OldIndexOf(i);
                offsets[i] = inWord >= 0 ? (newIndexes.Count == oldIndexes.Count ? oldWord[inWord] : oldWord.Length > 0 ? oldWord.Average() : 0)
                    : old < oldOffsets.Length ? oldOffsets[old] : 0;
            }
        }
        var phonemeTone = PhonemeTones(timed);
        var groupMidi = newLayout.Groups.Select(g => g.PhonemeIndexes
            .Where(i => newIndexes.IndexOf(i) < 0)
            .Select(i => phonemeTone[OldIndexOf(i)])
            .DefaultIfEmpty(float.NaN).First()).ToArray();
        PitchCurve.FillGaps(groupMidi, timed.GroupMidi.FirstOrDefault(57));
        return new TimedPhrase(newLayout, durations, groupMidi) { Pitch = pitch is null ? null : new AnchoredPitch(pitch), PitchOffsets = offsets, WordColors = timed.WordColors, PhonemeColors = RemapPhonemeColors(timed.PhonemeColors, newIndexes, firstOld, shift, newLayout.Phonemes.Count) };
    }

    /// <summary>Moves the boundary between phoneme <paramref name="index"/> and the next one; the total length stays.</summary>
    public static TimedPhrase MoveBoundary(TimedPhrase timed, int index, double deltaMs)
    {
        if (index < 1 || index + 1 >= timed.DurationsMs.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "No boundary after this phoneme.");
        }
        var durations = timed.DurationsMs.ToArray();
        var delta = Math.Clamp(deltaMs, MinPhonemeMs - durations[index], durations[index + 1] - MinPhonemeMs);
        durations[index] += delta;
        durations[index + 1] -= delta;
        return timed with { DurationsMs = durations };
    }

    /// <summary>Sets one phoneme's length; everything after it moves.</summary>
    public static TimedPhrase SetDuration(TimedPhrase timed, int index, double durationMs)
    {
        var durations = timed.DurationsMs.ToArray();
        durations[index] = Math.Max(MinPhonemeMs, durationMs);
        return timed with { DurationsMs = durations };
    }

    public const float MaxOffsetSemitones = 12;

    /// <summary>Sets the pitch offset of one phoneme in semitones (0 removes it).</summary>
    public static TimedPhrase SetPitchOffset(TimedPhrase timed, int index, float semitones)
    {
        var offsets = new float[timed.Layout.Phonemes.Count];
        timed.PitchOffsets?.AsSpan(0, Math.Min(offsets.Length, timed.PitchOffsets.Length)).CopyTo(offsets);
        offsets[index] = Math.Clamp(semitones, -MaxOffsetSemitones, MaxOffsetSemitones);
        return timed with { PitchOffsets = offsets };
    }

    /// <summary>Gives one word a voice color (null: the line's color); colors of single phonemes in the word are dropped.</summary>
    public static TimedPhrase SetWordColor(TimedPhrase timed, int wordIndex, string? color)
    {
        var colors = new string?[timed.Layout.Words.Count];
        timed.WordColors?.AsSpan(0, Math.Min(colors.Length, timed.WordColors.Length)).CopyTo(colors);
        colors[wordIndex] = color;
        var own = timed.PhonemeColors?.ToArray();
        if (own is not null)
        {
            for (var i = 0; i < own.Length && i < timed.Layout.Phonemes.Count; i++)
            {
                if (timed.Layout.Phonemes[i].WordIndex == wordIndex)
                {
                    own[i] = null;
                }
            }
        }
        return timed with { WordColors = colors.All(c => c is null) ? null : colors, PhonemeColors = own is null || own.All(c => c is null) ? null : own };
    }

    /// <summary>Gives one phoneme a voice color of its own (null: the color of its word).</summary>
    public static TimedPhrase SetPhonemeColor(TimedPhrase timed, int index, string? color)
    {
        var colors = new string?[timed.Layout.Phonemes.Count];
        timed.PhonemeColors?.AsSpan(0, Math.Min(colors.Length, timed.PhonemeColors.Length)).CopyTo(colors);
        colors[index] = color;
        return timed with { PhonemeColors = colors.All(c => c is null) ? null : colors };
    }

    /// <summary>
    /// Gives every listed phoneme the voice color <paramref name="color"/>; null means the line's own color, even for a phoneme whose word has a color.
    /// This is what the color canvas does: a point per phoneme, moved to a color.
    /// </summary>
    public static TimedPhrase SetPhonemeColors(TimedPhrase timed, IEnumerable<int> indexes, string? color)
    {
        var colors = new string?[timed.Layout.Phonemes.Count];
        timed.PhonemeColors?.AsSpan(0, Math.Min(colors.Length, timed.PhonemeColors.Length)).CopyTo(colors);
        foreach (var index in indexes.Where(i => i >= 1 && i < colors.Length && !timed.Layout.Phonemes[i].IsPause))
        {
            colors[index] = color ?? "";
        }
        // An explicit "line color" only matters where a word color would otherwise show through.
        for (var i = 0; i < colors.Length; i++)
        {
            if (colors[i]?.Length == 0 && !(timed.WordColors is { } words && timed.Layout.Phonemes[i].WordIndex is var w and >= 0 && w < words.Length && words[w] is not null))
            {
                colors[i] = null;
            }
        }
        return timed with { PhonemeColors = colors.All(c => c is null) ? null : colors };
    }

    /// <summary>Takes the phonemes' own voice colors away: they follow their word's color, or the line's (the right button in the color canvas).</summary>
    public static TimedPhrase ResetPhonemeColors(TimedPhrase timed, IEnumerable<int> indexes)
    {
        if (timed.PhonemeColors is not { } own)
        {
            return timed;
        }
        var colors = own.ToArray();
        foreach (var index in indexes.Where(i => i >= 0 && i < colors.Length))
        {
            colors[index] = null;
        }
        return timed with { PhonemeColors = colors.All(c => c is null) ? null : colors };
    }

    /// <summary>Carries per-phoneme colors over a change of one word's phonemes: phonemes before it keep their place, later ones move by <paramref name="shift"/>, the word's own start over.</summary>
    private static string?[]? RemapPhonemeColors(string?[]? old, List<int> newIndexes, int firstOld, int shift, int count)
    {
        if (old is null)
        {
            return null;
        }
        var colors = new string?[count];
        for (var i = 0; i < count; i++)
        {
            var from = i < firstOld ? i : i - shift;
            colors[i] = newIndexes.Contains(i) || from < 0 || from >= old.Length ? null : old[from];
        }
        return colors.All(c => c is null) ? null : colors;
    }

    /// <summary>Scales every duration (tempo) by <paramref name="factor"/>.</summary>
    public static TimedPhrase Stretch(TimedPhrase timed, double factor) =>
        timed with { DurationsMs = [.. timed.DurationsMs.Select(d => d * factor)] };

    private static int FirstIndexOfWord(PhraseLayout layout, int wordIndex) =>
        Enumerable.Range(0, layout.Phonemes.Count).First(i => layout.Phonemes[i].WordIndex == wordIndex);

    /// <summary>Layout index where a word without phonemes would start.</summary>
    private static int InsertionPoint(PhraseLayout layout, int wordIndex) =>
        Enumerable.Range(0, layout.Phonemes.Count).FirstOrDefault(i => layout.Phonemes[i].WordIndex > wordIndex, layout.Phonemes.Count);

    private static float[] PhonemeTones(TimedPhrase timed)
    {
        var tones = new float[timed.Layout.Phonemes.Count];
        for (var g = 0; g < timed.Layout.Groups.Count; g++)
        {
            foreach (var i in timed.Layout.Groups[g].PhonemeIndexes)
            {
                tones[i] = timed.GroupMidi[g];
            }
        }
        return tones;
    }

    /// <summary>Joins the word's pitch samples on a word-time axis and cuts them again at the new phoneme boundaries.</summary>
    private static float[][] ResampleWordPitch(TimedPhrase timed, List<int> oldIndexes, double[] newDurations)
    {
        var times = new List<double>();
        var values = new List<float>();
        var t = 0.0;
        foreach (var i in oldIndexes)
        {
            var samples = timed.Pitch!.PerPhoneme[i];
            var d = timed.DurationsMs[i];
            for (var s = 0; s < samples.Length; s++)
            {
                times.Add(t + (s + 0.5) / samples.Length * d);
                values.Add(samples[s]);
            }
            t += d;
        }
        var result = new float[newDurations.Length][];
        var start = 0.0;
        for (var k = 0; k < newDurations.Length; k++)
        {
            var count = Math.Max(2, (int)Math.Round(newDurations[k] / 5));
            result[k] = new float[count];
            for (var s = 0; s < count; s++)
            {
                result[k][s] = Nearest(times, values, start + (s + 0.5) / count * newDurations[k]);
            }
            start += newDurations[k];
        }
        return result;
    }

    private static float Nearest(List<double> times, List<float> values, double t)
    {
        if (times.Count == 0)
        {
            return float.NaN;
        }
        var index = times.BinarySearch(t);
        index = index < 0 ? ~index : index;
        if (index == 0)
        {
            return values[0];
        }
        if (index >= times.Count)
        {
            return values[^1];
        }
        var (a, b) = (index - 1, index);
        if (float.IsNaN(values[a]) || float.IsNaN(values[b]))
        {
            return t - times[a] < times[b] - t ? values[a] : values[b];
        }
        return (float)(values[a] + (values[b] - values[a]) * (t - times[a]) / (times[b] - times[a]));
    }
}
