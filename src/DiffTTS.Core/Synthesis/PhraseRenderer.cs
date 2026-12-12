using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Core.Synthesis;

/// <summary>Audio of one phrase and its real variance curves per frame, by curve abbreviation.</summary>
public sealed record RenderedPhrase(float[] Samples, IReadOnlyDictionary<string, float[]> RealCurves);

/// <summary>Lays a timed phrase onto the frame grid, builds pitch and renders audio.</summary>
public static class PhraseRenderer
{
    public static DsPhrase ToFrames(TimedPhrase timed, DsVoice voice, SpeakerSelection speakers, DsRenderSettings settings, PitchSettings? pitchSettings = null, Func<string, SpeakerSelection>? colorSpeaker = null)
    {
        pitchSettings ??= new PitchSettings();
        var layout = timed.Layout;
        var frameMs = voice.Synthesizer.FrameMs;
        // The leading SP of group 0 is model context only; the 8 head frames already give silence.
        var rendered = Enumerable.Range(1, layout.Phonemes.Count - 1).ToList();
        var phrase = DsPhrase.FromMilliseconds([.. rendered.Select(i => (layout.Phonemes[i].Symbol, timed.DurationsMs[i]))], frameMs, timed.GroupMidi[0]);
        phrase.Speakers = speakers;
        if (colorSpeaker is not null)
        {
            phrase.Colors = WordColorCurves(timed, [.. phrase.Segments.Select(s => s.Frames)], colorSpeaker);
        }

        var notes = Notes(timed, phrase);
        float[] FromModel() => voice.Pitch is { } pitchModel
            ? pitchModel.Predict(phrase, notes, null, settings.PitchSteps)
            : SmoothSteps(notes, 6);
        if (timed.Pitch is null || pitchSettings.Mode == PitchMode.DsPitch)
        {
            phrase.PitchMidi = FromModel();
            return WithOffsets(phrase, timed);
        }
        var fromTts = PitchCurve.FromAnchors(phrase, timed.Pitch, pitchSettings);
        if (pitchSettings.Mode == PitchMode.Blend)
        {
            var fromDs = FromModel();
            var w = pitchSettings.BlendTts;
            fromTts = [.. fromTts.Select((v, i) => w * v + (1 - w) * fromDs[i])];
        }
        phrase.PitchMidi = fromTts;
        return WithOffsets(phrase, timed);
    }

    private static DsPhrase WithOffsets(DsPhrase phrase, TimedPhrase timed)
    {
        phrase.PitchMidi = PitchCurve.ApplyOffsets(phrase.PitchMidi, [.. phrase.Segments.Select(s => s.Frames)], timed.PitchOffsets);
        return WithCurves(phrase, timed);
    }

    /// <summary>Puts the hand-drawn curves of a phrase on its frame grid: pitch deviation moves the pitch, the others are read by the models.</summary>
    public static DsPhrase WithCurves(DsPhrase phrase, TimedPhrase timed)
    {
        var frames = phrase.Segments.Select(s => s.Frames).ToArray();
        if (timed.Curves is { } curves)
        {
            foreach (var (abbr, points) in curves)
            {
                if (PhraseCurves.Info(abbr) is not { } info)
                {
                    continue;
                }
                var values = PhraseCurves.ToFrames(points, frames, info.Default);
                if (abbr == DiffSinger.Curves.PitchDeviation)
                {
                    // PITD is in cents, added to the pitch (OpenUtau RenderPhrase).
                    phrase.PitchMidi = [.. phrase.PitchMidi.Select((m, i) => m + values[i] / 100f)];
                }
                else
                {
                    phrase.Curves[abbr] = values;
                }
            }
        }
        return phrase;
    }

    /// <summary>The voice color lookup the renderer needs, or null when no word or phoneme of the phrase has a color of its own (the renderer then skips color mixing).</summary>
    public static Func<string, SpeakerSelection>? ColorMapFor(TimedPhrase timed, Func<string, SpeakerSelection> colorSpeaker) => timed.HasColors ? colorSpeaker : null;

    /// <summary>Frames of the head, of layout phonemes 1..n-1 and of the tail, as <see cref="ToFrames"/> lays them out.</summary>
    public static int[] SegmentFrames(TimedPhrase timed, double frameMs) =>
        DsTimeline.DurationsMsToFrames([DsPhrase.HeadFrames * frameMs, .. timed.DurationsMs.Skip(1), DsPhrase.TailFrames * frameMs], frameMs);

    /// <summary>
    /// Pitch of a phrase for display, one value per frame of its phonemes (head and tail left out): the TTS curve moved into the voice range,
    /// or the group tones when the phrase has no TTS pitch, plus the phoneme offsets. The pitch model is not run, so this is the curve the renderer starts from.
    /// </summary>
    public static float[] PreviewPitch(TimedPhrase timed, PitchSettings settings, double frameMs, bool withOffsets = true)
    {
        var frames = SegmentFrames(timed, frameMs);
        float[] curve;
        if (timed.Pitch is not null)
        {
            curve = PitchCurve.FromAnchors(frames, timed.Pitch, settings);
        }
        else
        {
            var groupOf = new int[timed.Layout.Phonemes.Count];
            for (var g = 0; g < timed.Layout.Groups.Count; g++)
            {
                foreach (var i in timed.Layout.Groups[g].PhonemeIndexes)
                {
                    groupOf[i] = g;
                }
            }
            var steps = new List<float>();
            for (var k = 0; k < frames.Length; k++)
            {
                steps.AddRange(Enumerable.Repeat(timed.GroupMidi[groupOf[Math.Min(k, groupOf.Length - 1)]], frames[k]));
            }
            curve = PitchCurve.Smooth([.. steps], 6);
        }
        if (withOffsets)
        {
            curve = PitchCurve.ApplyOffsets(curve, frames, timed.PitchOffsets);
        }
        return curve[frames[0]..^frames[^1]];
    }

    public static float[] Render(TimedPhrase timed, DsVoice voice, SpeakerSelection speakers, DsRenderSettings settings, PitchSettings? pitchSettings = null, Func<string, SpeakerSelection>? colorSpeaker = null) =>
        RenderWithCurves(timed, voice, speakers, settings, pitchSettings, colorSpeaker).Samples;

    /// <summary>Renders a phrase and also returns the variance values the acoustic model was fed (prediction plus the user's curve), which the editor shows as real curves.</summary>
    public static RenderedPhrase RenderWithCurves(TimedPhrase timed, DsVoice voice, SpeakerSelection speakers, DsRenderSettings settings, PitchSettings? pitchSettings = null, Func<string, SpeakerSelection>? colorSpeaker = null)
    {
        var phrase = ToFrames(timed, voice, speakers, settings, pitchSettings, colorSpeaker);
        var samples = voice.Synthesizer.Render(phrase, settings);
        return new RenderedPhrase(samples, RealCurves(phrase, voice.Synthesizer.Acoustic.RequiredVariances));
    }

    /// <summary>Final variance values per frame by curve abbreviation, as fed to the acoustic model (OpenUtau's real curves).</summary>
    public static IReadOnlyDictionary<string, float[]> RealCurves(DsPhrase phrase, IEnumerable<string> required)
    {
        var result = new Dictionary<string, float[]>();
        foreach (var name in required.Where(phrase.PredictedVariances.ContainsKey))
        {
            var (abbr, userDefault) = DiffSinger.Curves.UserCurveFor(name);
            var user = phrase.Curve(abbr, userDefault);
            result[abbr] = [.. phrase.PredictedVariances[name].Select((p, i) => DiffSinger.Curves.ApplyVarianceDelta(abbr, p, user[i]))];
        }
        return result;
    }

    /// <summary>
    /// One weight curve per color used by the words and phonemes: 1 over the words of that color, ramping to its neighbours' colors across the phoneme joins
    /// (the same plateaus and ramps as pitch offsets), so voices cross-fade instead of switching.
    /// </summary>
    public static IReadOnlyList<SpeakerColor> WordColorCurves(TimedPhrase timed, IReadOnlyList<int> segmentFrames, Func<string, SpeakerSelection> colorSpeaker)
    {
        if (!timed.HasColors)
        {
            return [];
        }
        var perPhoneme = Enumerable.Range(0, timed.Layout.Phonemes.Count).Select(timed.ColorOf).ToArray();
        var result = new List<SpeakerColor>();
        foreach (var color in perPhoneme.Where(c => c is not null).Distinct())
        {
            var values = new float[perPhoneme.Length];
            for (var k = 1; k < values.Length; k++)
            {
                values[k] = perPhoneme[k] == color ? 1 : 0;
            }
            result.Add(new SpeakerColor(colorSpeaker(color!), PitchCurve.OffsetCurve(segmentFrames, values)));
        }
        return result;
    }

    /// <summary>One note per group from its first phoneme; the head padding and group 0 consonants form a leading rest, like OpenUtau's PaddedNoteTimeline.</summary>
    private static DsNotes Notes(TimedPhrase timed, DsPhrase phrase)
    {
        var layout = timed.Layout;
        // Segment k of the phrase is layout phoneme k (head SP is segment 0, layout phoneme 0 is the dropped SP).
        var midi = new List<float>();
        var frames = new List<long>();
        var rest = new List<bool>();
        for (var g = 0; g < layout.Groups.Count; g++)
        {
            var length = layout.Groups[g].PhonemeIndexes.Sum(i => (long)phrase.Segments[i].Frames);
            midi.Add(timed.GroupMidi[g]);
            frames.Add(length);
            rest.Add(g == 0 || layout.Groups[g].IsRest);
        }
        midi.Add(timed.GroupMidi[^1]);
        frames.Add(phrase.Segments[^1].Frames);
        rest.Add(true);
        return new DsNotes([.. midi], [.. frames], [.. rest]);
    }

    private static float[] SmoothSteps(DsNotes notes, int radius)
    {
        var steps = new List<float>();
        for (var n = 0; n < notes.Midi.Length; n++)
        {
            steps.AddRange(Enumerable.Repeat(notes.Midi[n], (int)notes.Frames[n]));
        }
        var result = new float[steps.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var from = Math.Max(0, i - radius);
            var to = Math.Min(result.Length - 1, i + radius);
            var sum = 0f;
            for (var j = from; j <= to; j++)
            {
                sum += steps[j];
            }
            result[i] = sum / (to - from + 1);
        }
        return result;
    }
}
