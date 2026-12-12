namespace DiffTTS.Core.DiffSinger;

/// <summary>OpenUtau expression abbreviations used by DiffSinger and how user values combine with predictions (OpenUtau DiffSingerUtils).</summary>
public static class Curves
{
    public const string PitchDeviation = "pitd";
    public const string Gender = "genc";
    public const string Velocity = "velc";
    public const string ToneShift = "shfc";
    public const string Tension = "tenc";
    public const string Breathiness = "brec";
    public const string Voicing = "voic";
    public const string Energy = "ene";
    public const string PitchExpressiveness = "pexp";

    /// <summary>Maps a variance channel name to its user curve abbreviation and default user value.</summary>
    public static (string Abbr, float Default) UserCurveFor(string variance) => variance switch
    {
        "energy" => (Energy, 0),
        "breathiness" => (Breathiness, 0),
        "voicing" => (Voicing, 100),
        "tension" => (Tension, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(variance), variance, null),
    };

    /// <summary>Ported from OpenUtau DiffSingerUtils.ApplyVarianceDelta.</summary>
    public static float ApplyVarianceDelta(string abbr, float predicted, float user)
    {
        var value = abbr switch
        {
            Energy or Breathiness => predicted + user * 12 / 100,
            Voicing => predicted + (user - 100) * 12 / 100,
            Tension => predicted + user / 20,
            _ => throw new ArgumentOutOfRangeException(nameof(abbr), abbr, null),
        };
        return abbr == Tension ? Math.Clamp(value, -10f, 10f) : Math.Clamp(value, -96f, 0f);
    }
}
