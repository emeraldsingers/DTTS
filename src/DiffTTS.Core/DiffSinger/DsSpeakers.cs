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
public static class DsSpeakers
{
    /// <summary>One embedding per frame; frames with voice colors get a mix of speaker embeddings.</summary>
    public static float[] ByFrame(SpeakerTable speakers, DsPhrase phrase, ModelRole role)
    {
        var basic = Resolve(speakers, phrase.Speakers.For(role), role);
        return phrase.Colors.Count == 0
            ? speakers.Repeat(basic, phrase.TotalFrames)
            : speakers.Mix(Weights(speakers, phrase, role, basic));
    }

    /// <summary>Per-frame speaker weights as in OpenUtau's PhraseSpeakerEmbedByFrame: colors add up, above 1 they are normalized, below 1 the base speaker fills the rest.</summary>
    public static IReadOnlyList<float[]> Weights(SpeakerTable speakers, DsPhrase phrase, ModelRole role, int basic)
    {
        var indexes = phrase.Colors.Select(c => Resolve(speakers, c.Speaker.For(role), role)).ToList();
        var rows = new float[phrase.TotalFrames][];
        for (var f = 0; f < rows.Length; f++)
        {
            var row = new float[speakers.Names.Count];
            var sum = 0f;
            for (var c = 0; c < indexes.Count; c++)
            {
                var weight = f < phrase.Colors[c].Weights.Length ? Math.Clamp(phrase.Colors[c].Weights[f], 0, 1) : 0;
                row[indexes[c]] += weight;
                sum += weight;
            }
            if (sum > 1)
            {
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] /= sum;
                }
            }
            else
            {
                row[basic] += 1 - sum;
            }
            rows[f] = row;
        }
        return rows;
    }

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
