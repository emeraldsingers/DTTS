namespace DiffTTS.Core.DiffSinger;

/// <summary>Builds spk_embed inputs for a model from the phrase speaker.</summary>
internal static class DsSpeakers
{
    /// <summary>One embedding per frame. Falls back to the first speaker when the phrase speaker is not in this model.</summary>
    public static float[] ByFrame(SpeakerTable speakers, DsPhrase phrase) => speakers.Repeat(Resolve(speakers, phrase.Speaker), phrase.TotalFrames);

    /// <summary>One embedding per phoneme (duration model).</summary>
    public static float[] ByPhone(SpeakerTable speakers, string? speaker, int count) => speakers.Repeat(Resolve(speakers, speaker), count);

    public static int Resolve(SpeakerTable speakers, string? speaker)
    {
        if (speaker is null)
        {
            return 0;
        }
        var index = speakers.IndexOf(speaker);
        if (index < 0)
        {
            Serilog.Log.Warning("Speaker {Speaker} not found among [{Candidates}], using the first one", speaker, string.Join(", ", speakers.Names));
            return 0;
        }
        return index;
    }
}
