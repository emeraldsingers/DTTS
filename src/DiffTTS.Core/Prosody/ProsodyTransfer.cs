using DiffTTS.Core.Audio;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Prosody;

/// <summary>
/// A TTS rendering of a sentence, aligned word by word (possibly stitched from several languages). Words are indexed by their ordinal among the sentence's spoken tokens (pauses excluded), so the take stays valid when pauses are added to the layout.
/// </summary>
public sealed record SourceTake(string Label, IReadOnlyList<AlignedWord?> Words, F0Track F0);

/// <summary>Pitch tied to phonemes: for every layout phoneme, MIDI samples spread evenly over the phoneme (NaN where unvoiced).</summary>
public sealed record AnchoredPitch(float[][] PerPhoneme)
{
    public float MedianMidi()
    {
        var voiced = PerPhoneme.SelectMany(p => p).Where(v => !float.IsNaN(v)).Order().ToArray();
        return voiced.Length == 0 ? float.NaN : voiced[voiced.Length / 2];
    }
}

/// <summary>Aligner model and phoneme table of one language.</summary>
public sealed record LanguageAligner(string AcousticModel, IAlignerLexicon Lexicon);

/// <summary>Synthesizes and aligns sentences. A sentence with words in several languages is read run by run, each run by the TTS voice and aligner of its language.</summary>
public sealed class TakeBuilder(TtsHostClient tts, MfaAligner aligner, Rmvpe rmvpe, Func<string, LanguageAligner> alignerFor)
{
    /// <summary>Gap between stitched runs, without and with a pause between them.</summary>
    private const double JoinGapSec = 0.03;
    private const double JoinPauseSec = 0.25;

    public SourceTake Take(PhraseLayout layout, Func<string, TtsVoice> voiceFor)
    {
        var runs = ProsodyTransfer.LanguageRuns(layout);
        var words = new AlignedWord?[ProsodyTransfer.SpokenWords(layout).Count];
        var hz = new List<float>();
        var voiced = new List<bool>();
        var labels = new List<string>();
        float? referenceMedian = null;
        var cursor = 0.0;
        foreach (var run in runs)
        {
            var voice = voiceFor(run.Lang);
            labels.Add(voice.Label);
            var (runWords, f0) = TakeRun(run, voice, alignerFor(run.Lang), layout.EndMark);
            var aligned = runWords.Where(w => w is not null).Select(w => w!).ToList();
            if (aligned.Count == 0)
            {
                continue;
            }
            var first = aligned[0].Start;
            var last = aligned[^1].End;
            var offset = hz.Count == 0 ? 0 : cursor + (run.PauseBefore ? JoinPauseSec : JoinGapSec) - first;
            var copyFrom = hz.Count == 0 ? 0 : Math.Max(0, first - 0.05);
            var median = MedianMidi(f0, first, last);
            referenceMedian ??= median;
            var semitones = float.IsNaN(median) || float.IsNaN(referenceMedian.Value) ? 0f : referenceMedian.Value - median;
            var factor = (float)Math.Pow(2, semitones / 12.0);
            for (var t = copyFrom; t < Math.Min(last + 0.05, f0.DurationSec); t += f0.FrameSec)
            {
                var src = (int)Math.Round(t / f0.FrameSec);
                var dst = (int)Math.Round((t + offset) / f0.FrameSec);
                if (src >= f0.Hz.Length || dst < 0)
                {
                    continue;
                }
                while (hz.Count <= dst)
                {
                    hz.Add(0);
                    voiced.Add(false);
                }
                hz[dst] = f0.Hz[src] * factor;
                voiced[dst] = f0.Voiced[src];
            }
            for (var k = 0; k < run.Ordinals.Count; k++)
            {
                if (runWords[k] is { } w)
                {
                    words[run.Ordinals[k]] = Shift(w, offset);
                }
            }
            cursor = last + offset;
        }
        return new SourceTake(string.Join(" + ", labels.Distinct()), words, new F0Track([.. hz], [.. voiced], Rmvpe.Hop / (double)Rmvpe.SampleRate));
    }

    private (AlignedWord?[] Words, F0Track F0) TakeRun(LanguageRun run, TtsVoice voice, LanguageAligner lang, char endMark)
    {
        var audio = tts.Synthesize(run.Text + (run.IsLast ? (endMark is '?' or '!' ? endMark.ToString() : ".") : ""), voice);
        var request = new List<(string Id, IReadOnlyList<string> Phones)>();
        for (var k = 0; k < run.Words.Count; k++)
        {
            var phones = lang.Lexicon.PhonesFor(run.Words[k]).SelectMany(p => p).ToList();
            if (phones.Count > 0)
            {
                request.Add(($"w{k}", phones));
            }
        }
        var result = new AlignedWord?[run.Words.Count];
        var wav = Path.Combine(Path.GetTempPath(), $"difftts-align-{Guid.NewGuid():N}.wav");
        try
        {
            Wav.WriteMono16(wav, Resample.To(audio.Samples, audio.SampleRate, 16000), 16000);
            foreach (var w in aligner.Align(wav, lang.AcousticModel, request))
            {
                result[int.Parse(w.Id.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture)] = w;
            }
        }
        finally
        {
            File.Delete(wav);
        }
        return (result, rmvpe.Extract(audio.Samples, audio.SampleRate));
    }

    private static AlignedWord Shift(AlignedWord w, double offset) =>
        new(w.Id, w.Start + offset, w.End + offset, [.. w.Phones.Select(p => new AlignedPhone(p.Phone, p.Start + offset, p.End + offset))]);

    private static float MedianMidi(F0Track f0, double from, double to)
    {
        var values = new List<float>();
        for (var i = (int)(from / f0.FrameSec); i < Math.Min(f0.Hz.Length, (int)(to / f0.FrameSec)); i++)
        {
            if (f0.Voiced[i])
            {
                values.Add(DsTimeline.HzToMidi(f0.Hz[i]));
            }
        }
        values.Sort();
        return values.Count == 0 ? float.NaN : values[values.Count / 2];
    }
}

/// <summary>Consecutive spoken words of one language, with their ordinals among the sentence's spoken words.</summary>
public sealed record LanguageRun(string Lang, IReadOnlyList<LaidWord> Words, IReadOnlyList<int> Ordinals, string Text, bool PauseBefore, bool IsLast);

/// <summary>Moves timing and pitch from aligned TTS takes onto a DiffSinger phrase layout.</summary>
public static class ProsodyTransfer
{
    public static IReadOnlyList<LaidWord> SpokenWords(PhraseLayout layout) => [.. layout.Words.Where(w => w.Kind != TokenKind.Pause)];

    /// <summary>Text given to the TTS for a whole one-language sentence: words with commas at pauses, phoneme hints skipped.</summary>
    public static string SpokenText(PhraseLayout layout)
    {
        var runs = LanguageRuns(layout);
        return string.Join(' ', runs.Select(r => r.Text).Where(t => t.Length > 0)) + (layout.EndMark is '?' or '!' ? layout.EndMark.ToString() : ".");
    }

    /// <summary>Splits the spoken words into runs of one language. Pauses stay inside a run as commas or mark a run boundary.</summary>
    public static IReadOnlyList<LanguageRun> LanguageRuns(PhraseLayout layout)
    {
        var runs = new List<LanguageRun>();
        var words = new List<LaidWord>();
        var ordinals = new List<int>();
        var parts = new List<string>();
        string? lang = null;
        var pauseBefore = false;
        var pendingPause = false;
        var ordinal = -1;

        void Flush(bool isLast)
        {
            if (words.Count > 0)
            {
                runs.Add(new LanguageRun(lang!, [.. words], [.. ordinals], string.Join(' ', parts), pauseBefore, isLast));
            }
            words.Clear();
            ordinals.Clear();
            parts.Clear();
        }

        foreach (var w in layout.Words)
        {
            if (w.Kind == TokenKind.Pause)
            {
                pendingPause = true;
                continue;
            }
            ordinal++;
            if (lang is not null && w.Lang != lang)
            {
                Flush(false);
                pauseBefore = pendingPause;
            }
            else if (pendingPause && parts.Count > 0)
            {
                parts[^1] += ",";
            }
            pendingPause = false;
            lang = w.Lang;
            words.Add(w);
            ordinals.Add(ordinal);
            if (w.Kind == TokenKind.Word)
            {
                parts.Add(w.Text);
            }
        }
        Flush(true);
        return runs;
    }

    /// <summary>Adds pauses where the TTS paused between words and drops text pauses the TTS did not make.</summary>
    public static Sentence MatchPauses(PhraseLayout layout, SourceTake take, double minPauseSec = 0.08, double dropPauseSec = 0.02)
    {
        var tokens = new List<TextToken>();
        var ordinal = -1;
        AlignedWord? previous = null;
        var pendingPause = false;
        foreach (var w in layout.Words)
        {
            if (w.Kind == TokenKind.Pause)
            {
                pendingPause = true;
                continue;
            }
            ordinal++;
            var current = take.Words[ordinal];
            if (tokens.Count > 0)
            {
                var gap = previous is not null && current is not null ? current.Start - previous.End : double.NaN;
                var keep = pendingPause ? double.IsNaN(gap) || gap >= dropPauseSec : gap >= minPauseSec;
                if (keep)
                {
                    tokens.Add(new TextToken(",", TokenKind.Pause));
                }
            }
            pendingPause = false;
            tokens.Add(new TextToken(w.Text, w.Kind, w.Lang.Length > 0 ? w.Lang : null));
            previous = current ?? previous;
        }
        return new Sentence(tokens, layout.EndMark);
    }

    /// <summary>Start and end (seconds in the take) of every layout phoneme. Unaligned spans are interpolated from neighbours.</summary>
    public static (double[] Start, double[] End) Spans(PhraseLayout layout, SourceTake take, Func<string, IAlignerLexicon> lexiconFor)
    {
        var n = layout.Phonemes.Count;
        var start = Enumerable.Repeat(double.NaN, n).ToArray();
        var end = Enumerable.Repeat(double.NaN, n).ToArray();
        var wordOrdinal = new int[layout.Words.Count];
        var k = -1;
        for (var w = 0; w < layout.Words.Count; w++)
        {
            wordOrdinal[w] = layout.Words[w].Kind == TokenKind.Pause ? -1 : ++k;
        }

        for (var w = 0; w < layout.Words.Count; w++)
        {
            if (wordOrdinal[w] < 0 || take.Words[wordOrdinal[w]] is not { } aligned)
            {
                continue;
            }
            var indexes = Enumerable.Range(0, n).Where(i => layout.Phonemes[i].WordIndex == w).ToList();
            var counts = lexiconFor(layout.Words[w].Lang).PhonesFor(layout.Words[w]).Select(p => p.Count).ToList();
            if (counts.Count != indexes.Count)
            {
                throw new InvalidDataException($"Word \"{layout.Words[w].Text}\" has {indexes.Count} phonemes in the layout but {counts.Count} in the word.");
            }
            if (counts.Sum() != aligned.Phones.Count)
            {
                throw new InvalidDataException($"Aligner returned {aligned.Phones.Count} phones for \"{layout.Words[w].Text}\", expected {counts.Sum()}.");
            }
            var mapped = new List<int>();
            var phone = 0;
            for (var m = 0; m < indexes.Count; m++)
            {
                if (counts[m] == 0)
                {
                    continue;
                }
                start[indexes[m]] = aligned.Phones[phone].Start;
                end[indexes[m]] = aligned.Phones[phone + counts[m] - 1].End;
                phone += counts[m];
                mapped.Add(indexes[m]);
            }
            // Phonemes without an aligner counterpart take half of the neighbouring aligned phone.
            foreach (var i in indexes.Except(mapped))
            {
                var next = mapped.FirstOrDefault(m => m > i, -1);
                var prev = mapped.LastOrDefault(m => m < i, -1);
                if (next >= 0)
                {
                    var mid = (start[next] + end[next]) / 2;
                    (start[i], end[i], start[next]) = (start[next], mid, mid);
                }
                else if (prev >= 0)
                {
                    var mid = (start[prev] + end[prev]) / 2;
                    (start[i], end[i], end[prev]) = (mid, end[prev], mid);
                }
            }
        }

        // Pauses and anything left: from the end of the previous known phoneme to the start of the next.
        for (var i = 0; i < n; i++)
        {
            if (!double.IsNaN(start[i]))
            {
                continue;
            }
            var prevEnd = Enumerable.Range(0, i).Reverse().Select(j => end[j]).FirstOrDefault(v => !double.IsNaN(v), double.NaN);
            var nextStart = Enumerable.Range(i + 1, n - i - 1).Select(j => start[j]).FirstOrDefault(v => !double.IsNaN(v), double.NaN);
            if (double.IsNaN(prevEnd))
            {
                prevEnd = double.IsNaN(nextStart) ? 0 : Math.Max(0, nextStart - 0.3);
            }
            if (double.IsNaN(nextStart))
            {
                nextStart = prevEnd;
            }
            // Consecutive unknown phonemes share the gap evenly.
            var run = 1;
            while (i + run < n && double.IsNaN(start[i + run]))
            {
                run++;
            }
            var step = Math.Max(0, nextStart - prevEnd) / run;
            for (var r = 0; r < run; r++)
            {
                start[i + r] = prevEnd + r * step;
                end[i + r] = prevEnd + (r + 1) * step;
            }
            i += run - 1;
        }
        return (start, end);
    }

    /// <summary>F0 of the take resampled into each phoneme span (about one sample per 5 ms, at least two).</summary>
    public static AnchoredPitch Anchor((double[] Start, double[] End) spans, F0Track f0)
    {
        var result = new float[spans.Start.Length][];
        for (var i = 0; i < result.Length; i++)
        {
            var t0 = spans.Start[i];
            var t1 = spans.End[i];
            var count = Math.Max(2, (int)Math.Round((t1 - t0) / 0.005));
            var samples = new float[count];
            for (var s = 0; s < count; s++)
            {
                samples[s] = MidiAt(f0, t0 + (s + 0.5) / count * (t1 - t0));
            }
            result[i] = samples;
        }
        return new AnchoredPitch(result);
    }

    private static float MidiAt(F0Track f0, double t)
    {
        var x = t / f0.FrameSec;
        var a = (int)Math.Floor(x);
        if (a < 0 || a + 1 >= f0.Hz.Length || !f0.Voiced[a] || !f0.Voiced[a + 1])
        {
            return float.NaN;
        }
        var hz = f0.Hz[a] + (float)(x - a) * (f0.Hz[a + 1] - f0.Hz[a]);
        return DsTimeline.HzToMidi(hz);
    }
}
