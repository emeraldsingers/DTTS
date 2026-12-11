using DiffTTS.Core.Audio;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

namespace DiffTTS.Core.Prosody;

/// <summary>One TTS rendering of a sentence, aligned word by word. Words are indexed by their ordinal among the sentence's spoken tokens (pauses excluded), so the take stays valid when pauses are added to the layout.</summary>
public sealed record SourceTake(TtsVoice Voice, TtsAudio Audio, IReadOnlyList<AlignedWord?> Words, F0Track F0);

/// <summary>Pitch tied to phonemes: for every layout phoneme, MIDI samples spread evenly over the phoneme (NaN where unvoiced).</summary>
public sealed record AnchoredPitch(float[][] PerPhoneme)
{
    public float MedianMidi()
    {
        var voiced = PerPhoneme.SelectMany(p => p).Where(v => !float.IsNaN(v)).Order().ToArray();
        return voiced.Length == 0 ? float.NaN : voiced[voiced.Length / 2];
    }
}

/// <summary>Synthesizes and aligns sentences with a TTS voice.</summary>
public sealed class ProsodyAnalyzer(TtsHostClient tts, MfaAligner aligner, AlignerPhoneMap phoneMap, string acousticModel, Rmvpe rmvpe)
{
    public SourceTake Take(PhraseLayout layout, TtsVoice voice)
    {
        var audio = tts.Synthesize(ProsodyTransfer.SpokenText(layout), voice);
        var spoken = ProsodyTransfer.SpokenWords(layout);
        var request = new List<(string Id, IReadOnlyList<string> Phones)>();
        for (var k = 0; k < spoken.Count; k++)
        {
            var phones = spoken[k].Phonemes.Select(phoneMap.Map).OfType<string>().ToList();
            if (phones.Count > 0)
            {
                request.Add(($"w{k}", phones));
            }
        }
        var wav = Path.Combine(Path.GetTempPath(), $"difftts-align-{Guid.NewGuid():N}.wav");
        try
        {
            Wav.WriteMono16(wav, Resample.To(audio.Samples, audio.SampleRate, 16000), 16000);
            var aligned = aligner.Align(wav, acousticModel, request);
            var byWord = new AlignedWord?[spoken.Count];
            foreach (var w in aligned)
            {
                byWord[int.Parse(w.Id.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture)] = w;
            }
            return new SourceTake(voice, audio, byWord, rmvpe.Extract(audio.Samples, audio.SampleRate));
        }
        finally
        {
            File.Delete(wav);
        }
    }
}

/// <summary>Moves timing and pitch from aligned TTS takes onto a DiffSinger phrase layout.</summary>
public static class ProsodyTransfer
{
    public static IReadOnlyList<LaidWord> SpokenWords(PhraseLayout layout) => [.. layout.Words.Where(w => w.Kind != TokenKind.Pause)];

    /// <summary>Text given to the TTS: words with commas at pauses. Phoneme hints are skipped (the TTS cannot read them).</summary>
    public static string SpokenText(PhraseLayout layout)
    {
        var parts = new List<string>();
        foreach (var w in layout.Words)
        {
            if (w.Kind == TokenKind.Pause)
            {
                if (parts.Count > 0)
                {
                    parts[^1] += ",";
                }
            }
            else if (w.Kind == TokenKind.Word)
            {
                parts.Add(w.Text);
            }
        }
        return string.Join(' ', parts) + (layout.EndMark is '?' or '!' ? layout.EndMark.ToString() : ".");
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
            tokens.Add(new TextToken(w.Text, w.Kind));
            previous = current ?? previous;
        }
        return new Sentence(tokens, layout.EndMark);
    }

    /// <summary>Start and end (seconds in the take) of every layout phoneme. Unaligned spans are interpolated from neighbours.</summary>
    public static (double[] Start, double[] End) Spans(PhraseLayout layout, SourceTake take, AlignerPhoneMap map)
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
            var mapped = indexes.Where(i => map.Map(layout.Phonemes[i].Symbol) is not null).ToList();
            if (mapped.Count != aligned.Phones.Count)
            {
                throw new InvalidDataException($"Aligner returned {aligned.Phones.Count} phones for \"{layout.Words[w].Text}\", expected {mapped.Count}.");
            }
            for (var m = 0; m < mapped.Count; m++)
            {
                start[mapped[m]] = aligned.Phones[m].Start;
                end[mapped[m]] = aligned.Phones[m].End;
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
