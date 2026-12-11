using DiffTTS.Core.Onnx;
using Microsoft.ML.OnnxRuntime;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Duration model (dsdur). Ported from OpenUtau DiffSingerBasePhonemizer.ProcessPart, including the abs/rel split of OpenUtau commit fd8c843.</summary>
public sealed class DsDuration : IDisposable
{
    private readonly InferenceSession linguistic;
    private readonly InferenceSession duration;
    private readonly string durationPath;

    public DsDuration(DsModelFiles files)
    {
        Files = files;
        linguistic = OnnxSessions.Create(files.ResolveFile(files.Config.Linguistic, "linguistic"));
        durationPath = files.ResolveFile(files.Config.Dur, "dur");
        duration = OnnxSessions.Create(durationPath);
    }

    public DsModelFiles Files { get; }

    /// <summary>"rel" models split each group's frame budget themselves; "abs" models predict absolute durations. Without dur_type the graph is probed.</summary>
    public bool IsGroupAware => Files.Config.DurType == "rel" || (string.IsNullOrEmpty(Files.Config.DurType) && duration.InputMetadata.ContainsKey("word_div"));

    /// <summary>Predicted duration of each phoneme in frames.</summary>
    /// <param name="wordDiv">Phoneme count of each group.</param>
    /// <param name="wordDur">Frame budget of each group.</param>
    /// <param name="phMidi">MIDI note of each phoneme (the tone of its group).</param>
    public float[] Predict(IReadOnlyList<string> phonemes, long[] wordDiv, long[] wordDur, long[] phMidi, string? speaker)
    {
        if (!Files.Config.PredictDur)
        {
            throw new InvalidDataException($"{Files.ConfigPath}: predict_dur is false, this is not a duration model.");
        }
        var (encoderOut, xMasks) = DsLinguistic.RunWordMode(Files, linguistic, phonemes, wordDiv, wordDur);
        var feed = new OnnxFeed(duration, durationPath);
        feed.Add(NamedOnnxValue.CreateFromTensor("encoder_out", encoderOut));
        feed.Add(NamedOnnxValue.CreateFromTensor("x_masks", xMasks));
        feed.Add("ph_midi", phMidi, 1, phMidi.Length);
        if (IsGroupAware)
        {
            feed.Add("word_div", wordDiv, 1, wordDiv.Length);
            feed.Add("word_dur", wordDur, 1, wordDur.Length);
        }
        if (Files.Speakers is { } speakers)
        {
            feed.Add("spk_embed", DsSpeakers.ByPhone(speakers, speaker, phonemes.Count), 1, phonemes.Count, speakers.HiddenSize);
        }
        using var outputs = feed.Run();
        return outputs[0].AsTensor<float>().ToArray();
    }

    public void Dispose()
    {
        linguistic.Dispose();
        duration.Dispose();
    }
}
