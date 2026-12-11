using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Prosody;

namespace DiffTTS.Core.Synthesis;

public enum DurationMode
{
    /// <summary>Phoneme durations straight from the aligned TTS take.</summary>
    Aligned,
    /// <summary>Group (vowel to vowel) budgets from the take, split among phonemes by the DiffSinger duration model.</summary>
    Groups,
}

/// <summary>Timing for a layout from aligned TTS takes. The layout must already contain the pauses of the rhythm take (<see cref="ProsodyTransfer.MatchPauses"/>).</summary>
public static class TtsProsody
{
    public static TimedPhrase Time(PhraseLayout layout, SourceTake rhythm, SourceTake pitch, Func<string, IAlignerLexicon> mapFor, DurationMode mode, DsDuration? dur, DsOnlySettings settings, string? durSpeaker)
    {
        var spans = ProsodyTransfer.Spans(layout, rhythm, mapFor);
        var anchored = ProsodyTransfer.Anchor(ReferenceEquals(rhythm, pitch) ? spans : ProsodyTransfer.Spans(layout, pitch, mapFor), pitch.F0);
        var groupMidi = GroupMidi(layout, anchored, settings.BaseMidi);
        var durationsMs = new double[layout.Phonemes.Count];
        for (var i = 1; i < durationsMs.Length; i++)
        {
            durationsMs[i] = Math.Max(0, spans.End[i] - spans.Start[i]) * 1000 / settings.Speed;
        }
        if (mode == DurationMode.Groups)
        {
            if (dur is null)
            {
                throw new InvalidOperationException("Duration mode Groups needs a duration model in the voice.");
            }
            var budgets = layout.Groups.Select((g, gi) =>
                gi == 0 ? DsOnlyProsody.LeadPaddingMs : g.PhonemeIndexes.Sum(i => durationsMs[i])).ToArray();
            var timed = DsOnlyProsody.TimeWithBudgets(layout, dur, budgets, groupMidi, settings, durSpeaker, refineBudgets: false);
            return timed with { Pitch = anchored };
        }
        return new TimedPhrase(layout, durationsMs, groupMidi) { Pitch = anchored };
    }

    /// <summary>Median pitch of each group's voiced samples, mapped into the voice range; groups without pitch take a neighbour's.</summary>
    private static float[] GroupMidi(PhraseLayout layout, AnchoredPitch pitch, float baseMidi)
    {
        var median = pitch.MedianMidi();
        var result = new float[layout.Groups.Count];
        for (var g = 0; g < result.Length; g++)
        {
            var values = layout.Groups[g].PhonemeIndexes.SelectMany(i => pitch.PerPhoneme[i]).Where(v => !float.IsNaN(v)).Order().ToArray();
            result[g] = values.Length == 0 || float.IsNaN(median) ? float.NaN : baseMidi + values[values.Length / 2] - median;
        }
        PitchCurve.FillGaps(result, baseMidi);
        return result;
    }
}
