using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Core.Synthesis;

/// <summary>A curve value tied to a phoneme: <see cref="Pos"/> is 0..1 inside the layout phoneme, so the point moves with its boundaries.</summary>
public readonly record struct CurvePoint(int Phoneme, float Pos, float Value);

/// <summary>What the user can draw: an OpenUtau expression curve with its range (OpenUtau USTx.cs and DiffSingerRenderer.GetSuggestedExpressions).</summary>
public sealed record CurveInfo(string Abbr, string Name, float Min, float Max, float Default);

/// <summary>Curves drawn by hand over a phrase, kept as points tied to phonemes (like pitch offsets) and sampled to frames for the renderer.</summary>
public static class PhraseCurves
{
    /// <summary>Points are placed on this grid in ms, like OpenUtau's 5-tick curve step, so a long stroke stays a short list.</summary>
    public const double GridMs = 10;

    public static readonly CurveInfo PitchDeviation = new(Curves.PitchDeviation, "Pitch deviation", -1200, 1200, 0);
    public static readonly CurveInfo Gender = new(Curves.Gender, "Gender", -100, 100, 0);
    public static readonly CurveInfo Velocity = new(Curves.Velocity, "Velocity", 0, 200, 100);
    public static readonly CurveInfo Energy = new(Curves.Energy, "Energy", -100, 100, 0);
    public static readonly CurveInfo Breathiness = new(Curves.Breathiness, "Breathiness", -100, 100, 0);
    public static readonly CurveInfo Voicing = new(Curves.Voicing, "Voicing", 0, 100, 100);
    public static readonly CurveInfo Tension = new(Curves.Tension, "Tension", -100, 100, 0);

    /// <summary>The curves a voice takes, as its acoustic model declares them (pitch is edited with the handles, so pitch deviation is not offered) (variance channels need a variance model).</summary>
    public static IReadOnlyList<CurveInfo> For(DsConfig acoustic, bool hasVarianceModel)
    {
        var list = new List<CurveInfo>();
        if (acoustic.UseKeyShiftEmbed)
        {
            list.Add(Gender);
        }
        if (acoustic.UseSpeedEmbed)
        {
            list.Add(Velocity);
        }
        if (hasVarianceModel)
        {
            if (acoustic.UseEnergyEmbed) { list.Add(Energy); }
            if (acoustic.UseBreathinessEmbed) { list.Add(Breathiness); }
            if (acoustic.UseVoicingEmbed) { list.Add(Voicing); }
            if (acoustic.UseTensionEmbed) { list.Add(Tension); }
        }
        return list;
    }

    /// <summary>Position 0..1 in the lane of a real (final) variance value, like OpenUtau's real curve display; null for curves that have none.</summary>
    public static double? RealPosition(string abbr, float value) => abbr switch
    {
        Curves.Energy or Curves.Breathiness or Curves.Voicing => Math.Clamp(value, -96f, 0f) / 96.0 + 1,
        Curves.Tension => Math.Clamp(value, -10f, 10f) / 20.0 + 0.5,
        _ => null,
    };

    public static CurveInfo? Info(string abbr) => new[] { PitchDeviation, Gender, Velocity, Energy, Breathiness, Voicing, Tension }.FirstOrDefault(c => c.Abbr == abbr);

    /// <summary>Start of every layout phoneme in ms from the start of phoneme 1 (index 0 is the leading SP and has no length).</summary>
    public static double[] Begins(TimedPhrase timed)
    {
        var begin = new double[timed.DurationsMs.Length];
        var at = 0.0;
        for (var j = 1; j < begin.Length; j++)
        {
            begin[j] = at;
            at += timed.DurationsMs[j];
        }
        return begin;
    }

    /// <summary>The points of a curve as (ms, value), ms counted like <see cref="Begins"/>.</summary>
    public static IReadOnlyList<(double Ms, float Value)> Points(TimedPhrase timed, string abbr)
    {
        if (timed.Curves is not { } curves || !curves.TryGetValue(abbr, out var points))
        {
            return [];
        }
        var begin = Begins(timed);
        return [.. points.Where(p => p.Phoneme >= 1 && p.Phoneme < begin.Length).Select(p => (begin[p.Phoneme] + p.Pos * timed.DurationsMs[p.Phoneme], p.Value)).OrderBy(p => p.Item1)];
    }

    /// <summary>
    /// Samples a curve to one value per frame of the rendered phrase. <paramref name="segmentFrames"/> are the frames of the head, of layout phonemes 1..n-1 and of the tail
    /// (segment k is layout phoneme k). Between points the value is linear; before the first and after the last it is the default, as in OpenUtau's UCurve.Sample.
    /// </summary>
    public static float[] ToFrames(IReadOnlyList<CurvePoint> points, IReadOnlyList<int> segmentFrames, float defaultValue)
    {
        var total = segmentFrames.Sum();
        var result = new float[total];
        Array.Fill(result, defaultValue);
        var starts = new int[segmentFrames.Count];
        for (var k = 1; k < starts.Length; k++)
        {
            starts[k] = starts[k - 1] + segmentFrames[k - 1];
        }
        var placed = points
            .Where(p => p.Phoneme >= 1 && p.Phoneme < segmentFrames.Count - 1)
            .Select(p => (X: starts[p.Phoneme] + p.Pos * segmentFrames[p.Phoneme], p.Value))
            .OrderBy(p => p.X)
            .ToList();
        if (placed.Count == 0)
        {
            return result;
        }
        for (var f = 0; f < total; f++)
        {
            if (f < placed[0].X || f > placed[^1].X)
            {
                continue;
            }
            var i = placed.FindLastIndex(p => p.X <= f);
            if (i == placed.Count - 1)
            {
                result[f] = placed[i].Value;
                continue;
            }
            var (a, b) = (placed[i], placed[i + 1]);
            result[f] = b.X - a.X < 1e-6 ? b.Value : (float)(a.Value + (b.Value - a.Value) * (f - a.X) / (b.X - a.X));
        }
        return result;
    }

    /// <summary>The (phoneme, position) at a time in ms; times past the end land at the end of the last phoneme, before the start at the start of the first.</summary>
    public static (int Phoneme, float Pos) Anchor(TimedPhrase timed, double ms)
    {
        var begin = Begins(timed);
        var last = begin.Length - 1;
        if (last < 1)
        {
            return (1, 0);
        }
        for (var j = last; j >= 1; j--)
        {
            if (ms >= begin[j] || j == 1)
            {
                var length = timed.DurationsMs[j];
                return (j, (float)Math.Clamp(length <= 0 ? 0 : (ms - begin[j]) / length, 0, 1));
            }
        }
        return (1, 0);
    }
}
