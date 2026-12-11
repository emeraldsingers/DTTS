using DiffTTS.Core.Onnx;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenUtau.Api;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Note timeline for the pitch model, covering every frame of the padded phrase.</summary>
public sealed record DsNotes(float[] Midi, long[] Frames, bool[] Rest);

/// <summary>Pitch model (dspitch). Ported from OpenUtau DiffSingerPitch.Process without retake.</summary>
public sealed class DsPitch : IDisposable
{
    private readonly InferenceSession linguistic;
    private readonly InferenceSession pitch;
    private readonly string pitchPath;
    private G2pDictionary? vowels;

    public DsPitch(DsModelFiles files)
    {
        Files = files;
        linguistic = OnnxSessions.Create(files.ResolveFile(files.Config.Linguistic, "linguistic"));
        pitchPath = files.ResolveFile(files.Config.Pitch, "pitch");
        pitch = OnnxSessions.Create(pitchPath);
    }

    public DsModelFiles Files { get; }

    /// <summary>Predicts a pitch curve (MIDI per frame) for the phrase layout.</summary>
    /// <param name="expr">Pitch expressiveness per frame in [0, 1]; null means 1.</param>
    public float[] Predict(DsPhrase phrase, DsNotes notes, float[]? expr, int steps)
    {
        var config = Files.Config;
        if (notes.Frames.Sum() != phrase.TotalFrames)
        {
            throw new ArgumentException($"Notes cover {notes.Frames.Sum()} frames, phrase has {phrase.TotalFrames}.", nameof(notes));
        }
        var phonemes = phrase.Segments.Select(s => s.Phoneme).ToList();
        var phDur = phrase.Durations;
        DenseTensor<float> encoderOut;
        if (config.PredictDur)
        {
            // Ported from OpenUtau DiffSingerPitch.Process: predict_dur selects word mode.
            vowels ??= DsWordDivision.LoadDictionary(Files);
            var (wordDiv, wordDur) = DsWordDivision.Compute(Files, vowels, phonemes, phDur);
            (encoderOut, _) = DsLinguistic.RunWordMode(Files, linguistic, phonemes, wordDiv, wordDur, tolerant: true);
        }
        else
        {
            (encoderOut, _) = DsLinguistic.RunPhonemeMode(Files, linguistic, phonemes, phDur, tolerant: true);
        }
        var total = phrase.TotalFrames;
        var feed = new OnnxFeed(pitch, pitchPath);
        feed.Add(NamedOnnxValue.CreateFromTensor("encoder_out", encoderOut));
        feed.Add("note_midi", notes.Midi, 1, notes.Midi.Length);
        feed.Add("note_dur", notes.Frames, 1, notes.Frames.Length);
        feed.Add("ph_dur", phDur, 1, phDur.Length);
        var initial = new float[total];
        Array.Fill(initial, 60f);
        feed.Add("pitch", initial, 1, total);
        var retake = new bool[total];
        Array.Fill(retake, true);
        feed.Add("retake", retake, 1, total);
        if (config.UseExpr)
        {
            var e = expr ?? Enumerable.Repeat(1f, total).ToArray();
            feed.Add("expr", e.Select(x => Math.Clamp(x, 0f, 1f)).ToArray(), 1, total);
        }
        if (config.UseNoteRest)
        {
            feed.Add("note_rest", notes.Rest, 1, notes.Rest.Length);
        }
        if (Files.Speakers is { } speakers)
        {
            feed.Add("spk_embed", DsSpeakers.ByFrame(speakers, phrase, ModelRole.Pitch), 1, total, speakers.HiddenSize);
        }
        if (config.UseContinuousAcceleration)
        {
            feed.AddScalar("steps", (long)Math.Max(1, steps));
        }
        else
        {
            feed.AddScalar("speedup", SpeedupForPitchSteps(steps));
        }
        using var outputs = feed.Run();
        return outputs[0].AsTensor<float>().ToArray();
    }

    /// <summary>OpenUtau DiffSingerPitch.ComputePitchSpeedup.</summary>
    private static long SpeedupForPitchSteps(double steps)
    {
        steps = Math.Max(0.5, steps);
        var speedup = Math.Max(1L, (long)Math.Round(1000 / steps));
        while (1000 % speedup != 0 && speedup > 1)
        {
            speedup--;
        }
        return speedup;
    }

    public void Dispose()
    {
        linguistic.Dispose();
        pitch.Dispose();
    }
}
