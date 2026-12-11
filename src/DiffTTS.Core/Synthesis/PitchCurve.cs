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
    public static float[] FromAnchors(DsPhrase phrase, AnchoredPitch pitch, PitchSettings settings)
    {
        var median = pitch.MedianMidi();
        var result = new List<float>(phrase.TotalFrames);
        for (var k = 0; k < phrase.Segments.Count; k++)
        {
            var frames = phrase.Segments[k].Frames;
            var inner = k > 0 && k < phrase.Segments.Count - 1 ? pitch.PerPhoneme[k] : null;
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
