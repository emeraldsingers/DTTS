using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Core.Synthesis;

public sealed record DsOnlySettings
{
    /// <summary>Center note of the voice in MIDI.</summary>
    public float BaseMidi { get; init; } = 57;

    /// <summary>Tempo multiplier: 1.2 is 20% faster.</summary>
    public double Speed { get; init; } = 1.0;

    public double CommaPauseMs { get; init; } = 250;
    public double BreathMs { get; init; } = 250;

    /// <summary>Starting guess per phoneme, refined by the duration model.</summary>
    public double VowelGuessMs { get; init; } = 130;
    public double ConsonantGuessMs { get; init; } = 70;

    /// <summary>Pitch falls this many semitones from the first to the last syllable.</summary>
    public float Declination { get; init; } = 3;

    /// <summary>Rise on the last syllable of a question.</summary>
    public float QuestionRise { get; init; } = 4;
}

/// <summary>A phrase with timing: every phoneme of the layout (the leading SP has no duration), a tone per group, and optionally pitch tied to phonemes.</summary>
public sealed record TimedPhrase(PhraseLayout Layout, double[] DurationsMs, float[] GroupMidi)
{
    /// <summary>Pitch borrowed from a TTS take; null for DiffSinger-only prosody.</summary>
    public Prosody.AnchoredPitch? Pitch { get; init; }

    /// <summary>Semitones added to the pitch of each layout phoneme by hand; null or shorter than the layout means none.</summary>
    public float[]? PitchOffsets { get; init; }

    /// <summary>Voice color (speaker name as the line's colors are named) of each word of the layout; null entries use the line's color. Null means no word has its own.</summary>
    public string?[]? WordColors { get; init; }

    /// <summary>Voice color of single phonemes, per layout phoneme; an entry overrides the color of its word, and an empty one means the line's own color. Null means no phoneme has its own.</summary>
    public string?[]? PhonemeColors { get; init; }

    /// <summary>Hand-drawn curves by OpenUtau abbreviation (pitd, genc, velc, ene, brec, voic, tenc), as points tied to phonemes; null means none.</summary>
    public IReadOnlyDictionary<string, CurvePoint[]>? Curves { get; init; }

    /// <summary>The voice color of a layout phoneme: its own, else its word's, else null (the line's color).</summary>
    public string? ColorOf(int phoneme)
    {
        if (PhonemeColors is { } own && phoneme < own.Length && own[phoneme] is { } color)
        {
            return color.Length == 0 ? null : color;
        }
        var word = Layout.Phonemes[phoneme].WordIndex;
        return WordColors is { } words && word >= 0 && word < words.Length ? words[word] : null;
    }

    /// <summary>True when the phoneme's voice color was set on purpose (by phoneme or by word), as opposed to following the line's color.</summary>
    public bool ColorIsSet(int phoneme)
    {
        if (PhonemeColors is { } own && phoneme < own.Length && own[phoneme] is not null)
        {
            return true;
        }
        var word = Layout.Phonemes[phoneme].WordIndex;
        return WordColors is { } words && word >= 0 && word < words.Length && words[word] is not null;
    }

    /// <summary>True when any word or phoneme has a voice color of its own.</summary>
    public bool HasColors => WordColors is not null || PhonemeColors is not null;

    /// <summary>The same phrase with every group tone moved by <paramref name="semitones"/> (a change of the voice's pitch shift after the take was made).</summary>
    public TimedPhrase Shifted(float semitones) => semitones == 0 ? this : this with { GroupMidi = [.. GroupMidi.Select(m => m + semitones)] };
}

/// <summary>Prosody from DiffSinger models alone: the duration model sets the rhythm, a simple intonation pattern sets the notes.</summary>
public static class DsOnlyProsody
{
    /// <summary>OpenUtau pads the first group by 500 ms before the first vowel.</summary>
    public const double LeadPaddingMs = 500;

    public static TimedPhrase Time(PhraseLayout layout, DsDuration dur, DsOnlySettings settings, string? speaker)
    {
        var groupMidi = Intonation(layout, settings);
        var budgetsMs = layout.Groups.Select((g, gi) => gi == 0 ? LeadPaddingMs : g.PhonemeIndexes.Sum(i => GuessMs(layout.Phonemes[i], settings))).ToArray();
        return TimeWithBudgets(layout, dur, budgetsMs, groupMidi, settings, speaker, refineBudgets: true);
    }

    /// <summary>Splits given group budgets among phonemes with the duration model. With <paramref name="refineBudgets"/>, absolute models replace the budgets by their own prediction.</summary>
    public static TimedPhrase TimeWithBudgets(PhraseLayout layout, DsDuration dur, double[] budgetsMs, float[] groupMidi, DsOnlySettings settings, string? speaker, bool refineBudgets)
    {
        var frameMs = dur.Files.Config.FrameMs;
        var phonemes = layout.Phonemes.Select(p => p.Symbol).ToList();
        var wordDiv = layout.Groups.Select(g => (long)g.PhonemeIndexes.Count).ToArray();
        var phMidi = new long[phonemes.Count];
        for (var g = 0; g < layout.Groups.Count; g++)
        {
            foreach (var i in layout.Groups[g].PhonemeIndexes)
            {
                phMidi[i] = (long)Math.Round(groupMidi[g]);
            }
        }
        var predicted = dur.Predict(phonemes, wordDiv, Frames(budgetsMs, frameMs), phMidi, speaker);
        if (refineBudgets && !dur.IsGroupAware)
        {
            // Absolute models: second pass with group budgets taken from the first prediction.
            budgetsMs = GroupBudgets(layout, predicted, frameMs, settings);
            predicted = dur.Predict(phonemes, wordDiv, Frames(budgetsMs, frameMs), phMidi, speaker);
            budgetsMs = GroupBudgets(layout, predicted, frameMs, settings);
        }
        return new TimedPhrase(layout, Align(layout, predicted, budgetsMs, frameMs, settings), groupMidi);
    }

    /// <summary>
    /// Phoneme durations in ms. Pause groups (SP/AP first) keep the predicted consonants and give the rest to the pause, like OpenUtau keeps leading consonants; other groups are scaled to their budget.
    /// </summary>
    private static double[] Align(PhraseLayout layout, float[] predicted, double[] budgetsMs, double frameMs, DsOnlySettings settings)
    {
        var result = new double[layout.Phonemes.Count];
        for (var g = 0; g < layout.Groups.Count; g++)
        {
            var indexes = layout.Groups[g].PhonemeIndexes;
            var first = layout.Phonemes[indexes[0]];
            if (first.IsPause)
            {
                var consonantsMs = 0.0;
                foreach (var i in indexes.Skip(1))
                {
                    result[i] = predicted[i] * frameMs / settings.Speed;
                    consonantsMs += result[i];
                }
                result[indexes[0]] = g == 0 ? 0 : Math.Max(50, budgetsMs[g] - consonantsMs);
                continue;
            }
            var sum = indexes.Sum(i => (double)predicted[i]);
            var ratio = sum > 0 ? budgetsMs[g] / sum : 0;
            foreach (var i in indexes)
            {
                result[i] = predicted[i] * ratio;
            }
        }
        return result;
    }

    private static double[] GroupBudgets(PhraseLayout layout, float[] predicted, double frameMs, DsOnlySettings settings) =>
        [.. layout.Groups.Select((g, gi) =>
        {
            if (gi == 0)
            {
                return LeadPaddingMs;
            }
            var first = layout.Phonemes[g.PhonemeIndexes[0]];
            var consonants = g.PhonemeIndexes.Skip(first.IsPause ? 1 : 0).Sum(i => predicted[i] * frameMs / settings.Speed);
            return first.IsPause ? PauseMs(first, settings) + consonants : consonants;
        })];

    private static double GuessMs(LaidPhoneme p, DsOnlySettings settings) =>
        (p.IsPause ? PauseMs(p, settings) : p.IsVowel ? settings.VowelGuessMs : settings.ConsonantGuessMs) / (p.IsPause ? 1 : settings.Speed);

    private static double PauseMs(LaidPhoneme p, DsOnlySettings settings) => p.Symbol == "AP" ? settings.BreathMs : settings.CommaPauseMs;

    private static long[] Frames(double[] ms, double frameMs) => [.. DsTimeline.DurationsMsToFrames(ms, frameMs).Select(f => (long)Math.Max(1, f))];

    /// <summary>Linear declination over the sentence, a rise at the end of questions. Rest groups take the tone of their neighbour.</summary>
    private static float[] Intonation(PhraseLayout layout, DsOnlySettings settings)
    {
        var voiced = Enumerable.Range(0, layout.Groups.Count).Where(g => !layout.Groups[g].IsRest).ToList();
        var midi = new float[layout.Groups.Count];
        Array.Fill(midi, settings.BaseMidi);
        for (var k = 0; k < voiced.Count; k++)
        {
            var t = voiced.Count == 1 ? 0.5f : k / (float)(voiced.Count - 1);
            midi[voiced[k]] = settings.BaseMidi + settings.Declination * (0.5f - t);
        }
        if (layout.EndMark == '?' && voiced.Count > 0)
        {
            midi[voiced[^1]] += settings.QuestionRise;
        }
        for (var g = 0; g < midi.Length; g++)
        {
            if (layout.Groups[g].IsRest && voiced.Count > 0)
            {
                var next = voiced.FirstOrDefault(v => v > g, voiced[^1]);
                midi[g] = midi[next];
            }
        }
        return midi;
    }
}
