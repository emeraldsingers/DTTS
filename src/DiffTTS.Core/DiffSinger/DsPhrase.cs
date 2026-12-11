namespace DiffTTS.Core.DiffSinger;

/// <summary>One phoneme (or SP/AP) and its length in frames.</summary>
public readonly record struct DsSegment(string Phoneme, int Frames);

/// <summary>A speaker (per model) and how much of it each frame takes, 0 to 1.</summary>
public sealed record SpeakerColor(SpeakerSelection Speaker, float[] Weights);

/// <summary>A phrase laid out on the DiffSinger frame grid, including the 8 head and 8 tail SP frames. All curves have one value per frame.</summary>
public sealed class DsPhrase
{
    public const int HeadFrames = 8;
    public const int TailFrames = 8;

    public DsPhrase(IReadOnlyList<DsSegment> segments, float[] pitchMidi)
    {
        Segments = segments;
        TotalFrames = segments.Sum(s => s.Frames);
        if (pitchMidi.Length != TotalFrames)
        {
            throw new ArgumentException($"Pitch has {pitchMidi.Length} frames, segments have {TotalFrames}.", nameof(pitchMidi));
        }
        PitchMidi = pitchMidi;
    }

    public IReadOnlyList<DsSegment> Segments { get; }
    public int TotalFrames { get; }

    /// <summary>Pitch in MIDI semitones (fractional) per frame.</summary>
    public float[] PitchMidi { get; set; }

    /// <summary>Speaker of each model; names are matched exactly, then by <see cref="SpeakerTable.Key"/>.</summary>
    public SpeakerSelection Speakers { get; set; } = SpeakerSelection.Same(null);

    /// <summary>
    /// Voice colors that replace part of the base speaker per frame (OpenUtau's CLR curves). Each frame mixes the colors by their weights;
    /// what is left of 1 goes to <see cref="Speakers"/>, and weights summing above 1 are normalized.
    /// </summary>
    public IReadOnlyList<SpeakerColor> Colors { get; set; } = [];

    /// <summary>OpenUtau curve values per frame (GENC, VELC, SHFC, TENC, BREC, VOIC, ENE). Missing curves use OpenUtau defaults.</summary>
    public Dictionary<string, float[]> Curves { get; } = new(StringComparer.Ordinal);

    /// <summary>Variance model outputs per frame, keyed by "energy", "breathiness", "voicing", "tension".</summary>
    public Dictionary<string, float[]> PredictedVariances { get; } = new(StringComparer.Ordinal);

    public long[] Durations => [.. Segments.Select(s => (long)s.Frames)];

    public float[] Curve(string abbr, float defaultValue)
    {
        if (Curves.TryGetValue(abbr, out var values))
        {
            return values;
        }
        var result = new float[TotalFrames];
        Array.Fill(result, defaultValue);
        return result;
    }

    /// <summary>Builds a padded phrase from phoneme durations in milliseconds and a constant pitch.</summary>
    public static DsPhrase FromMilliseconds(IReadOnlyList<(string Phoneme, double DurationMs)> phones, double frameMs, float pitchMidi)
    {
        var durationsMs = new List<double> { HeadFrames * frameMs };
        durationsMs.AddRange(phones.Select(p => p.DurationMs));
        durationsMs.Add(TailFrames * frameMs);
        var frames = DsTimeline.DurationsMsToFrames(durationsMs, frameMs);
        var segments = new List<DsSegment>();
        for (var i = 0; i < frames.Length; i++)
        {
            var phoneme = i == 0 || i == frames.Length - 1 ? "SP" : phones[i - 1].Phoneme;
            segments.Add(new DsSegment(phoneme, frames[i]));
        }
        var total = frames.Sum();
        var pitch = new float[total];
        Array.Fill(pitch, pitchMidi);
        return new DsPhrase(segments, pitch);
    }
}

public static class DsTimeline
{
    /// <summary>Ported from OpenUtau DiffSingerUtils.DurationsMsToFrames: rounds cumulative boundaries so rounding error does not accumulate.</summary>
    public static int[] DurationsMsToFrames(IEnumerable<double> durationsMs, double frameMs)
    {
        var result = new List<int>();
        double accumulatedMs = 0;
        var previousFrame = 0;
        foreach (var durationMs in durationsMs)
        {
            if (durationMs < 0)
            {
                throw new InvalidDataException($"Negative DiffSinger duration: {durationMs} ms.");
            }
            accumulatedMs += durationMs;
            var frame = (int)Math.Round(accumulatedMs / frameMs + 0.5, MidpointRounding.ToEven);
            result.Add(frame - previousFrame);
            previousFrame = frame;
        }
        return [.. result];
    }

    public static float MidiToHz(float midi) => (float)(440.0 * Math.Pow(2, (midi - 69) / 12.0));

    public static float HzToMidi(float hz) => (float)(69 + 12 * Math.Log2(hz / 440.0));

    /// <summary>Largest speedup not above 1000 / steps that divides 1000 (OpenUtau acoustic and variance, non-continuous acceleration).</summary>
    public static long SpeedupForSteps(int steps)
    {
        long speedup = Math.Max(1, 1000 / steps);
        while (1000 % speedup != 0 && speedup > 1)
        {
            speedup--;
        }
        return speedup;
    }
}
