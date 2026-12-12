using DiffTTS.Core.Audio;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Prosody;

/// <summary>Timing of one spoken word in a take: its span and the span of each of its voicebank phonemes (null where the aligner had no counterpart).</summary>
/// <param name="Override">The word as the TTS actually read it, when that differs from the layout (VOICEVOX readings); null to keep the layout word.</param>
public sealed record WordTiming(double Start, double End, (double Start, double End)?[] Phonemes, LaidWord? Override = null)
{
    public WordTiming Shift(double offset) =>
        new(Start + offset, End + offset, [.. Phonemes.Select(p => p is { } v ? (v.Start + offset, v.End + offset) : ((double, double)?)null)], Override);
}

/// <summary>
/// A TTS rendering of a sentence, aligned word by word (possibly stitched from several languages). Words are indexed by their ordinal among the sentence's spoken tokens (pauses excluded), so the take stays valid when pauses are added to the layout.
/// </summary>
public sealed record SourceTake(string Label, IReadOnlyList<WordTiming?> Words, F0Track F0);

/// <summary>One run of a sentence read and timed by a TTS engine.</summary>
public sealed record RunTake(WordTiming?[] Words, F0Track F0);

/// <summary>Reads a run of words aloud and times every phoneme.</summary>
public interface IRunReader
{
    RunTake Read(LanguageRun run, TtsVoice voice, char endMark);
}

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
public sealed class TakeBuilder(Func<TtsVoice, IRunReader> readerFor)
{
    /// <summary>Gap between stitched runs, without and with a pause between them.</summary>
    private const double JoinGapSec = 0.03;
    private const double JoinPauseSec = 0.25;

    public SourceTake Take(PhraseLayout layout, Func<int, LanguageRun, TtsVoice> voiceFor)
    {
        var runs = ProsodyTransfer.LanguageRuns(layout);
        var words = new WordTiming?[ProsodyTransfer.SpokenWords(layout).Count];
        var hz = new List<float>();
        var voiced = new List<bool>();
        var labels = new List<string>();
        float? referenceMedian = null;
        var cursor = 0.0;
        for (var runIndex = 0; runIndex < runs.Count; runIndex++)
        {
            var run = runs[runIndex];
            var voice = voiceFor(runIndex, run);
            labels.Add(voice.Label);
            var (runWords, f0) = readerFor(voice).Read(run, voice, layout.EndMark);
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
                    words[run.Ordinals[k]] = w.Shift(offset);
                }
            }
            cursor = last + offset;
        }
        return new SourceTake(string.Join(" + ", labels.Distinct()), words, new F0Track([.. hz], [.. voiced], Rmvpe.Hop / (double)Rmvpe.SampleRate));
    }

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

/// <summary>Reads runs with a TTS voice from the TTS host and times them with the Montreal Forced Aligner.</summary>
public sealed class MfaRunReader(TtsHostClient tts, MfaAligner aligner, Rmvpe rmvpe, Func<string, LanguageAligner> alignerFor) : IRunReader
{
    public RunTake Read(LanguageRun run, TtsVoice voice, char endMark)
    {
        var lang = alignerFor(run.Lang);
        // Supertonic reads kanji by itself; give it our hiragana reading so the aligner hears the same words it expects.
        var spoken = voice.Engine == Synthesis.ProsodyServices.SupertonicEngine && run.Lang == "ja" ? ProsodyTransfer.ReadingText(run) : run.Text;
        var audio = tts.Synthesize(spoken + (run.IsLast ? (endMark is '?' or '!' ? endMark.ToString() : ".") : ""), voice, run.Lang);
        var perPhoneme = run.Words.Select(lang.Lexicon.PhonesFor).ToList();
        var request = new List<(string Id, IReadOnlyList<string> Phones)>();
        for (var k = 0; k < run.Words.Count; k++)
        {
            var phones = perPhoneme[k].SelectMany(p => p).ToList();
            if (phones.Count > 0)
            {
                request.Add(($"w{k}", phones));
            }
        }
        var result = new WordTiming?[run.Words.Count];
        var wav = Path.Combine(Path.GetTempPath(), $"difftts-align-{Guid.NewGuid():N}.wav");
        try
        {
            Wav.WriteMono16(wav, Resample.To(audio.Samples, audio.SampleRate, 16000), 16000);
            foreach (var w in aligner.Align(wav, lang.AcousticModel, request))
            {
                var k = int.Parse(w.Id.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
                result[k] = ToTiming(w, perPhoneme[k], run.Words[k].Text);
            }
        }
        finally
        {
            File.Delete(wav);
        }
        return new RunTake(result, rmvpe.Extract(audio.Samples, audio.SampleRate));
    }

    /// <summary>Spans of the word's phonemes from the aligner phones (a phoneme covering several phones spans all of them).</summary>
    public static WordTiming ToTiming(AlignedWord word, IReadOnlyList<string>[] perPhoneme, string text)
    {
        var expected = perPhoneme.Sum(p => p.Count);
        if (expected != word.Phones.Count)
        {
            throw new InvalidDataException($"Aligner returned {word.Phones.Count} phones for \"{text}\", expected {expected}.");
        }
        var spans = new (double, double)?[perPhoneme.Length];
        var phone = 0;
        for (var i = 0; i < perPhoneme.Length; i++)
        {
            if (perPhoneme[i].Count > 0)
            {
                spans[i] = (word.Phones[phone].Start, word.Phones[phone + perPhoneme[i].Count - 1].End);
                phone += perPhoneme[i].Count;
            }
        }
        return new WordTiming(word.Start, word.End, spans);
    }
}

/// <summary>Consecutive spoken words of one language, with their ordinals among the sentence's spoken words.</summary>
public sealed record LanguageRun(string Lang, IReadOnlyList<LaidWord> Words, IReadOnlyList<int> Ordinals, string Text, bool PauseBefore, bool IsLast);

/// <summary>Moves timing and pitch from aligned TTS takes onto a DiffSinger phrase layout.</summary>
public static class ProsodyTransfer
{
    public static IReadOnlyList<LaidWord> SpokenWords(PhraseLayout layout) => [.. layout.Words.Where(w => w.Kind != TokenKind.Pause)];

    /// <summary>
    /// The text of a run with each word that has a reading replaced by it (hiragana for Japanese), for engines that read characters directly and would otherwise choose the reading of a kanji themselves.
    /// Punctuation and spaces stay where they are.
    /// </summary>
    public static string ReadingText(LanguageRun run)
    {
        var text = run.Text;
        var builder = new System.Text.StringBuilder();
        var position = 0;
        foreach (var word in run.Words)
        {
            var at = word.Text.Length == 0 ? -1 : text.IndexOf(word.Text, position, StringComparison.Ordinal);
            if (at < 0)
            {
                continue;
            }
            builder.Append(text, position, at - position).Append(word.Reading is { Length: > 0 } reading ? reading : word.Text);
            position = at + word.Text.Length;
        }
        return builder.Append(text, position, text.Length - position).ToString();
    }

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
                // Japanese and Mandarin are written without spaces.
                runs.Add(new LanguageRun(lang!, [.. words], [.. ordinals], string.Join(lang is "ja" or "zh" ? "" : " ", parts), pauseBefore, isLast));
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
                parts[^1] += w.Lang switch { "ja" => "\u3001", "zh" => "\uFF0C", _ => "," };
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

    /// <summary>
    /// The layout's words adjusted to a take: pauses added where the TTS paused between words, text pauses the TTS skipped dropped, and words the TTS read differently replaced by its reading.
    /// Words keep their phonemes; rebuild the layout with <see cref="PhraseLayout.FromWords"/>.
    /// </summary>
    public static IReadOnlyList<LaidWord> MatchPauses(PhraseLayout layout, SourceTake take, double minPauseSec = 0.08, double dropPauseSec = 0.02)
    {
        var words = new List<LaidWord>();
        var ordinal = -1;
        WordTiming? previous = null;
        LaidWord? pendingPause = null;
        foreach (var w in layout.Words)
        {
            if (w.Kind == TokenKind.Pause)
            {
                pendingPause ??= w;
                continue;
            }
            ordinal++;
            var current = take.Words[ordinal];
            if (words.Count > 0)
            {
                var gap = previous is not null && current is not null ? current.Start - previous.End : double.NaN;
                var keep = pendingPause is not null ? double.IsNaN(gap) || gap >= dropPauseSec : gap >= minPauseSec;
                if (keep)
                {
                    words.Add(pendingPause ?? new LaidWord(",", TokenKind.Pause, ["SP"], [], w.Lang));
                }
            }
            pendingPause = null;
            words.Add(current?.Override ?? w);
            previous = current ?? previous;
        }
        return words;
    }

    /// <summary>Start and end (seconds in the take) of every layout phoneme. Phonemes without a span share their neighbour's; pauses fill the gaps between words.</summary>
    public static (double[] Start, double[] End) Spans(PhraseLayout layout, SourceTake take)
    {
        var n = layout.Phonemes.Count;
        var start = Enumerable.Repeat(double.NaN, n).ToArray();
        var end = Enumerable.Repeat(double.NaN, n).ToArray();
        var k = -1;
        for (var w = 0; w < layout.Words.Count; w++)
        {
            if (layout.Words[w].Kind == TokenKind.Pause)
            {
                continue;
            }
            k++;
            if (take.Words[k] is not { } timing)
            {
                continue;
            }
            var indexes = Enumerable.Range(0, n).Where(i => layout.Phonemes[i].WordIndex == w).ToList();
            if (timing.Phonemes.Length != indexes.Count)
            {
                throw new InvalidDataException($"Take times {timing.Phonemes.Length} phonemes for \"{layout.Words[w].Text}\", the layout has {indexes.Count}.");
            }
            var mapped = new List<int>();
            for (var m = 0; m < indexes.Count; m++)
            {
                if (timing.Phonemes[m] is { } span)
                {
                    (start[indexes[m]], end[indexes[m]]) = span;
                    mapped.Add(indexes[m]);
                }
            }
            // Phonemes without a span take half of the neighbouring timed phoneme.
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
