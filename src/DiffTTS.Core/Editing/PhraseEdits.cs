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
    public static TimedPhrase SetWordPhonemes(TimedPhrase timed, int wordIndex, string[] symbols, G2pSet g2p) => SetWordPhonemes(timed, wordIndex, symbols, g2p, null);

    /// <summary>
    /// Cuts one phoneme in two at <paramref name="fraction"/> (0..1) of its length. Both halves are the same symbol; the second is meant to be replaced next
    /// (for example a Russian vowel followed by a j glide). The word keeps its total duration and every other phoneme its own, and the pitch contour is kept.
    /// </summary>
    public static TimedPhrase SplitPhoneme(TimedPhrase timed, int index, double fraction, G2pSet g2p)
    {
        var phoneme = timed.Layout.Phonemes[index];
        if (index < 1 || phoneme.WordIndex < 0 || timed.Layout.Words[phoneme.WordIndex].Kind == Text.TokenKind.Pause || phoneme.IsPause)
        {
            throw new ArgumentException("Pauses cannot be split.", nameof(index));
        }
        var length = timed.DurationsMs[index];
        if (length < 2 * MinPhonemeMs)
        {
            throw new ArgumentException($"The phoneme is shorter than {2 * MinPhonemeMs} ms and cannot be split.", nameof(index));
        }
        var first = Math.Clamp(length * Math.Clamp(fraction, 0, 1), MinPhonemeMs, length - MinPhonemeMs);
        var word = phoneme.WordIndex;
        var wordStart = FirstIndexOfWord(timed.Layout, word);
        var at = index - wordStart;
        var symbols = timed.Layout.Words[word].Phonemes.ToList();
        symbols.Insert(at, symbols[at]);
        var durations = Enumerable.Range(wordStart, symbols.Count - 1).Select(i => timed.DurationsMs[i]).ToList();
        durations[at] = first;
        durations.Insert(at + 1, length - first);
        return SetWordPhonemes(timed, word, [.. symbols], g2p, [.. durations]);
    }

    private static TimedPhrase SetWordPhonemes(TimedPhrase timed, int wordIndex, string[] symbols, G2pSet g2p, double[]? durationsOverride)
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
        if (durationsOverride is not null && durationsOverride.Length == newIndexes.Count)
        {
            wordDurations = durationsOverride;
        }
        else if (newIndexes.Count == oldIndexes.Count)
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
        return new TimedPhrase(newLayout, durations, groupMidi) { Pitch = pitch is null ? null : new AnchoredPitch(pitch), PitchOffsets = offsets, WordColors = timed.WordColors, PhonemeColors = RemapPhonemeColors(timed.PhonemeColors, newIndexes, firstOld, shift, newLayout.Phonemes.Count), Curves = RemapCurves(timed.Curves, oldIndexes, [.. oldIndexes.Select(i => timed.DurationsMs[i])], newIndexes, wordDurations, firstOld, shift) };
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

    /// <summary>
    /// Draws a straight stretch of a curve from (<paramref name="fromMs"/>, <paramref name="fromValue"/>) to (<paramref name="toMs"/>, <paramref name="toValue"/>), times counted from the start of phoneme 1.
    /// Points of the curve inside the stretch are replaced, the way OpenUtau's UCurve.Set does; points are kept on a <see cref="PhraseCurves.GridMs"/> grid.
    /// </summary>
    public static TimedPhrase DrawCurve(TimedPhrase timed, CurveInfo curve, double fromMs, float fromValue, double toMs, float toValue)
    {
        if (toMs < fromMs)
        {
            (fromMs, toMs) = (toMs, fromMs);
            (fromValue, toValue) = (toValue, fromValue);
        }
        var grid = PhraseCurves.GridMs;
        var a = Math.Round(fromMs / grid) * grid;
        var b = Math.Round(toMs / grid) * grid;
        var begin = PhraseCurves.Begins(timed);
        var end = begin.Length > 1 ? begin[^1] + timed.DurationsMs[^1] : 0;
        var kept = (timed.Curves is { } all && all.TryGetValue(curve.Abbr, out var existing) ? existing : [])
            .Where(p => p.Phoneme < 1 || p.Phoneme >= begin.Length || begin[p.Phoneme] + p.Pos * timed.DurationsMs[p.Phoneme] is var t && (t < a - 1e-6 || t > b + 1e-6))
            .ToList();
        var added = new List<(double Ms, float Value)> { (a, fromValue) };
        for (var t = a + grid; t < b - 1e-6; t += grid)
        {
            added.Add((t, fromValue + (toValue - fromValue) * (float)((t - a) / Math.Max(1e-6, b - a))));
        }
        if (b > a)
        {
            added.Add((b, toValue));
        }
        foreach (var (ms, value) in added.Where(p => p.Ms >= 0 && p.Ms <= end))
        {
            var (phoneme, pos) = PhraseCurves.Anchor(timed, ms);
            kept.Add(new CurvePoint(phoneme, pos, (float)Math.Round(Math.Clamp(value, curve.Min, curve.Max))));
        }
        return WithCurve(timed, curve.Abbr, kept);
    }

    /// <summary>
    /// Zeroes a curve between two times: where the curve was drawn it goes back to its default value, with a clean edge on both sides (the right button in the curve lane works like an eraser).
    /// Nothing is drawn where the curve had no points. A curve left with nothing but default values is dropped.
    /// </summary>
    public static TimedPhrase EraseCurve(TimedPhrase timed, CurveInfo curve, double fromMs, double toMs)
    {
        var points = PhraseCurves.Points(timed, curve.Abbr);
        if (points.Count == 0)
        {
            return timed;
        }
        var (a, b) = fromMs <= toMs ? (fromMs, toMs) : (toMs, fromMs);
        a = Math.Max(a, points[0].Ms);
        b = Math.Min(b, points[^1].Ms);
        if (a > b)
        {
            return timed;
        }
        var erased = DrawCurve(timed, curve, a, curve.Default, b, curve.Default);
        // Points at the default value at the ends of the curve say nothing, drop them; a curve of defaults only is no curve.
        var kept = erased.Curves![curve.Abbr].ToList();
        while (kept.Count > 0 && kept[0].Value == curve.Default)
        {
            kept.RemoveAt(0);
        }
        while (kept.Count > 0 && kept[^1].Value == curve.Default)
        {
            kept.RemoveAt(kept.Count - 1);
        }
        return WithCurve(erased, curve.Abbr, kept);
    }

    /// <summary>Takes a curve's points between two times away, so the curve is at its default there (the right button in the curve lane).</summary>
    public static TimedPhrase ClearCurve(TimedPhrase timed, string abbr, double fromMs, double toMs)
    {
        if (timed.Curves is not { } all || !all.TryGetValue(abbr, out var existing))
        {
            return timed;
        }
        var (a, b) = fromMs <= toMs ? (fromMs, toMs) : (toMs, fromMs);
        var begin = PhraseCurves.Begins(timed);
        var kept = existing.Where(p => p.Phoneme < 1 || p.Phoneme >= begin.Length || begin[p.Phoneme] + p.Pos * timed.DurationsMs[p.Phoneme] is var t && (t < a || t > b)).ToList();
        return WithCurve(timed, abbr, kept);
    }

    private static TimedPhrase WithCurve(TimedPhrase timed, string abbr, List<CurvePoint> points)
    {
        var all = timed.Curves is null ? new Dictionary<string, CurvePoint[]>() : new Dictionary<string, CurvePoint[]>(timed.Curves);
        if (points.Count == 0)
        {
            all.Remove(abbr);
        }
        else
        {
            all[abbr] = [.. points.OrderBy(p => p.Phoneme).ThenBy(p => p.Pos)];
        }
        return timed with { Curves = all.Count == 0 ? null : all };
    }

    /// <summary>
    /// Takes the timing and TTS pitch of one run of words from a freshly timed sentence and leaves everything else of <paramref name="old"/> as it is
    /// (the user's phoneme edits, boundaries, pitch handles, colors, curves). <paramref name="run"/> counts runs of consecutive words of one language from 0.
    /// Null when the two sentences do not line up (other words, pauses moved by the new take, or the run's phonemes changed), so the caller uses the fresh sentence whole.
    /// </summary>
    public static TimedPhrase? MergeRetake(TimedPhrase old, TimedPhrase fresh, int run)
    {
        var (a, b) = (old.Layout, fresh.Layout);
        if (a.Words.Count != b.Words.Count || a.Words.Zip(b.Words).Any(p => p.First.Text != p.Second.Text || p.First.Kind != p.Second.Kind || p.First.Lang != p.Second.Lang))
        {
            return null;
        }
        var runs = ProsodyTransfer.LanguageRuns(a);
        if (run < 0 || run >= runs.Count)
        {
            return null;
        }
        // Spoken-word ordinals of the run back to word indexes of the layout.
        var spoken = Enumerable.Range(0, a.Words.Count).Where(i => a.Words[i].Kind != Text.TokenKind.Pause).ToList();
        var durations = old.DurationsMs.ToArray();
        var pitch = old.Pitch?.PerPhoneme.ToArray();
        foreach (var word in runs[run].Ordinals.Select(o => spoken[o]))
        {
            var oldIndexes = Enumerable.Range(0, a.Phonemes.Count).Where(i => a.Phonemes[i].WordIndex == word).ToList();
            var freshIndexes = Enumerable.Range(0, b.Phonemes.Count).Where(i => b.Phonemes[i].WordIndex == word).ToList();
            if (oldIndexes.Count != freshIndexes.Count)
            {
                return null;
            }
            for (var k = 0; k < oldIndexes.Count; k++)
            {
                durations[oldIndexes[k]] = fresh.DurationsMs[freshIndexes[k]];
                if (pitch is not null && fresh.Pitch is { } freshPitch)
                {
                    pitch[oldIndexes[k]] = freshPitch.PerPhoneme[freshIndexes[k]];
                }
            }
        }
        return old with { DurationsMs = durations, Pitch = pitch is null ? null : new AnchoredPitch(pitch) };
    }

    /// <summary>
    /// Carries curve points over a change of one word's phonemes (the old and new durations are those of the word's phonemes, same total):
    /// points before the word stay, later ones shift, points inside the word keep their time in the word.
    /// </summary>
    internal static IReadOnlyDictionary<string, CurvePoint[]>? RemapCurves(IReadOnlyDictionary<string, CurvePoint[]>? old, List<int> oldIndexes, double[] oldDurations, List<int> newIndexes, double[] newDurations, int firstOld, int shift)
    {
        if (old is null)
        {
            return null;
        }
        var oldStart = Cumulative(oldDurations);
        var newStart = Cumulative(newDurations);
        var result = new Dictionary<string, CurvePoint[]>();
        foreach (var (abbr, points) in old)
        {
            var moved = new List<CurvePoint>();
            foreach (var p in points)
            {
                var inWord = oldIndexes.IndexOf(p.Phoneme);
                if (inWord < 0)
                {
                    moved.Add(p.Phoneme < firstOld ? p : p with { Phoneme = p.Phoneme + shift });
                    continue;
                }
                if (newIndexes.Count == 0)
                {
                    continue;
                }
                var t = oldStart[inWord] + p.Pos * oldDurations[inWord];
                var k = Math.Min(Math.Max(0, Array.FindLastIndex(newStart, s => s <= t + 1e-9)), newIndexes.Count - 1);
                moved.Add(new CurvePoint(newIndexes[k], (float)Math.Clamp(newDurations[k] <= 0 ? 0 : (t - newStart[k]) / newDurations[k], 0, 1), p.Value));
            }
            if (moved.Count > 0)
            {
                result[abbr] = [.. moved];
            }
        }
        return result.Count == 0 ? null : result;
    }

    private static double[] Cumulative(double[] durations)
    {
        var start = new double[durations.Length];
        for (var i = 1; i < start.Length; i++)
        {
            start[i] = start[i - 1] + durations[i - 1];
        }
        return start;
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
