namespace DiffTTS.Core.DiffSinger;

public enum ModelRole
{
    Acoustic,
    Variance,
    Pitch,
    Dur,
}

/// <summary>Speaker name for each model of a voice. Unset entries fall back to the acoustic speaker name.</summary>
public sealed record SpeakerSelection(string? Acoustic, string? Variance = null, string? Pitch = null, string? Dur = null)
{
    public static SpeakerSelection Same(string? name) => new(name);

    public string? For(ModelRole role) => role switch
    {
        ModelRole.Acoustic => Acoustic,
        ModelRole.Variance => Variance ?? Acoustic,
        ModelRole.Pitch => Pitch ?? Acoustic,
        ModelRole.Dur => Dur ?? Acoustic,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}

/// <summary>Builds spk_embed inputs for a model.</summary>
internal static class DsSpeakers
{
    /// <summary>One embedding per frame.</summary>
    public static float[] ByFrame(SpeakerTable speakers, DsPhrase phrase, ModelRole role) =>
        speakers.Repeat(Resolve(speakers, phrase.Speakers.For(role), role), phrase.TotalFrames);

    /// <summary>One embedding per phoneme (duration model).</summary>
    public static float[] ByPhone(SpeakerTable speakers, string? speaker, int count) => speakers.Repeat(Resolve(speakers, speaker, ModelRole.Dur), count);

    /// <summary>Exact name, then normalized name; otherwise the first speaker (a warning except for the duration model, where it matters little).</summary>
    public static int Resolve(SpeakerTable speakers, string? speaker, ModelRole role)
    {
        if (speaker is null)
        {
            return 0;
        }
        var index = speakers.IndexOf(speaker);
        if (index >= 0)
        {
            return index;
        }
        if (role != ModelRole.Dur)
        {
            Serilog.Log.Warning("{Role} model has no speaker {Speaker} among [{Candidates}], using the first one", role, speaker, string.Join(", ", speakers.Names));
        }
        return 0;
    }
}
