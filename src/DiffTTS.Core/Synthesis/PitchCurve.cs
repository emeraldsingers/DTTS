using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Prosody;

namespace DiffTTS.Core.Synthesis;

public enum PitchMode
{
    /// <summary>TTS pitch moved into the voice range.</summary>
    Tts,
    /// <summary>DiffSinger pitch model driven by notes from the TTS pitch (or by DS-only intonation).</summary>
    DsPitch,
    /// <summary>Weighted mix of the two.</summary>
    Blend,
}

public sealed record PitchSettings
{
    public PitchMode Mode { get; init; } = PitchMode.Tts;

    /// <summary>Center of the voice in MIDI; the median of the TTS pitch is moved here.</summary>
    public float CenterMidi { get; init; } = 57;

    /// <summary>Scale of pitch movement around the center, 1 = as spoken by the TTS.</summary>
    public float Range { get; init; } = 1;

    /// <summary>Share of the TTS curve in Blend mode.</summary>
    public float BlendTts { get; init; } = 0.5f;

    /// <summary>Moving-average radius in frames applied to the TTS curve.</summary>
    public int SmoothFrames { get; init; } = 2;
}

public static class PitchCurve
{
    /// <summary>Lays anchored pitch onto the frames of a phrase: segment k (k &gt;= 1) is layout phoneme k, head and tail have no pitch. Unvoiced gaps are bridged linearly.</summary>
    public static float[] FromAnchors(DsPhrase phrase, AnchoredPitch pitch, PitchSettings settings) =>
        FromAnchors([.. phrase.Segments.Select(s => s.Frames)], pitch, settings);

    /// <summary>The same on frame counts alone: head, phonemes 1..n-1 of the layout, tail.</summary>
    public static float[] FromAnchors(IReadOnlyList<int> segmentFrames, AnchoredPitch pitch, PitchSettings settings)
    {
        var median = pitch.MedianMidi();
        var result = new List<float>(segmentFrames.Sum());
        for (var k = 0; k < segmentFrames.Count; k++)
        {
            var frames = segmentFrames[k];
            var inner = k > 0 && k < segmentFrames.Count - 1 ? pitch.PerPhoneme[k] : null;
            for (var f = 0; f < frames; f++)
            {
                result.Add(inner is null ? float.NaN : Sample(inner, (f + 0.5f) / frames));
            }
        }
        var curve = result.ToArray();
        var center = float.IsNaN(median) ? settings.CenterMidi : median;
        for (var i = 0; i < curve.Length; i++)
        {
            if (!float.IsNaN(curve[i]))
            {
                curve[i] = settings.CenterMidi + (curve[i] - center) * settings.Range;
            }
        }
        FillGaps(curve, settings.CenterMidi);
        return Smooth(curve, settings.SmoothFrames);
    }

    /// <summary>
    /// Per-phoneme semitone offsets laid on frames. A phoneme holds its offset over its middle half and the curve ramps linearly to the next phoneme's plateau,
    /// so a dragged phoneme reaches its offset and joins its neighbours without a jump. Head and tail frames get none.
    /// </summary>
    public static float[] OffsetCurve(IReadOnlyList<int> segmentFrames, IReadOnlyList<float> offsets)
    {
        var curve = new float[segmentFrames.Sum()];
        var xs = new List<float>();
        var ys = new List<float>();
        var start = 0;
        for (var k = 0; k < segmentFrames.Count; k++)
        {
            var n = segmentFrames[k];
            if (k > 0 && k < segmentFrames.Count - 1 && n > 0)
            {
                var offset = k < offsets.Count ? offsets[k] : 0;
                xs.Add(start + n * 0.25f);
                ys.Add(offset);
                xs.Add(start + n * 0.75f);
                ys.Add(offset);
            }
            start += n;
        }
        if (xs.Count == 0)
        {
            return curve;
        }
        var next = 0;
        for (var f = 0; f < curve.Length; f++)
        {
            var x = f + 0.5f;
            while (next < xs.Count && xs[next] < x)
            {
                next++;
            }
            if (next == 0)
            {
                curve[f] = ys[0];
            }
            else if (next == xs.Count)
            {
                curve[f] = ys[^1];
            }
            else
            {
                var t = xs[next] > xs[next - 1] ? (x - xs[next - 1]) / (xs[next] - xs[next - 1]) : 1;
                curve[f] = ys[next - 1] + (ys[next] - ys[next - 1]) * t;
            }
        }
        return Smooth(curve, 1);
    }

    /// <summary><paramref name="curve"/> plus the offset curve; the input is returned as it is when no phoneme has an offset.</summary>
    public static float[] ApplyOffsets(float[] curve, IReadOnlyList<int> segmentFrames, float[]? offsets)
    {
        if (offsets is null || offsets.All(o => o == 0))
        {
            return curve;
        }
        var shift = OffsetCurve(segmentFrames, offsets);
        return [.. curve.Select((v, i) => i < shift.Length ? v + shift[i] : v)];
    }

    /// <summary>Replaces NaN runs by linear interpolation between neighbours; ends hold the nearest value.</summary>
    public static void FillGaps(float[] values, float fallback)
    {
        var known = Enumerable.Range(0, values.Length).Where(i => !float.IsNaN(values[i])).ToArray();
        if (known.Length == 0)
        {
            Array.Fill(values, fallback);
            return;
        }
        for (var i = 0; i < values.Length; i++)
        {
            if (!float.IsNaN(values[i]))
            {
                continue;
            }
            var next = Array.BinarySearch(known, i);
            next = next < 0 ? ~next : next;
            if (next == 0)
            {
                values[i] = values[known[0]];
            }
            else if (next == known.Length)
            {
                values[i] = values[known[^1]];
            }
            else
            {
                var a = known[next - 1];
                var b = known[next];
                values[i] = values[a] + (values[b] - values[a]) * (i - a) / (b - a);
            }
        }
    }

    public static float[] Smooth(float[] values, int radius)
    {
        if (radius <= 0)
        {
            return values;
        }
        var result = new float[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            var from = Math.Max(0, i - radius);
            var to = Math.Min(values.Length - 1, i + radius);
            var sum = 0f;
            for (var j = from; j <= to; j++)
            {
                sum += values[j];
            }
            result[i] = sum / (to - from + 1);
        }
        return result;
    }

    /// <summary>Linear interpolation over samples placed at (s + 0.5) / count.</summary>
    private static float Sample(float[] samples, float position)
    {
        var x = position * samples.Length - 0.5f;
        var a = Math.Clamp((int)Math.Floor(x), 0, samples.Length - 1);
        var b = Math.Min(a + 1, samples.Length - 1);
        var t = Math.Clamp(x - a, 0, 1);
        if (float.IsNaN(samples[a]) || float.IsNaN(samples[b]))
        {
            return t < 0.5f ? samples[a] : samples[b];
        }
        return samples[a] + (samples[b] - samples[a]) * t;
    }
}
