using DiffTTS.Core.Onnx;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenUtau.Api;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Variance model: predicts energy, breathiness, voicing and tension curves. Ported from OpenUtau DiffSingerVariance.cs (without retake patching).</summary>
public sealed class DsVariance : IDisposable
{
    private readonly InferenceSession linguistic;
    private readonly InferenceSession variance;
    private G2pDictionary? vowels;

    public DsVariance(DsModelFiles files)
    {
        Files = files;
        linguistic = OnnxSessions.Create(files.ResolveFile(files.Config.Linguistic, "linguistic"));
        variance = OnnxSessions.Create(files.ResolveFile(files.Config.Variance, "variance"));
    }

    public DsModelFiles Files { get; }

    public IReadOnlyList<string> PredictedNames
    {
        get
        {
            var c = Files.Config;
            var names = new List<string>();
            if (c.PredictEnergy) { names.Add("energy"); }
            if (c.PredictBreathiness) { names.Add("breathiness"); }
            if (c.PredictVoicing) { names.Add("voicing"); }
            if (c.PredictTension) { names.Add("tension"); }
            return names;
        }
    }

    /// <summary>Predicts variance curves and stores them in <see cref="DsPhrase.PredictedVariances"/>.</summary>
    public void Predict(DsPhrase phrase, int steps)
    {
        var config = Files.Config;
        var phonemes = phrase.Segments.Select(s => s.Phoneme).ToList();
        var phDur = phrase.Durations;
        var (encoderOut, _) = config.PredictDur
            ? RunWordMode(phonemes, phDur)
            : DsLinguistic.RunPhonemeMode(Files, linguistic, phonemes, phDur);

        var total = phrase.TotalFrames;
        var toneShift = phrase.Curve(Curves.ToneShift, 0);
        var pitch = new float[total];
        for (var i = 0; i < total; i++)
        {
            pitch[i] = phrase.PitchMidi[i] + toneShift[i] * 0.01f;
        }

        var feed = new OnnxFeed(variance, Files.ResolveFile(config.Variance, "variance"));
        feed.Add(Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("encoder_out", encoderOut));
        feed.Add("ph_dur", phDur, 1, phDur.Length);
        feed.Add("pitch", pitch, 1, total);
        var names = PredictedNames;
        foreach (var name in names)
        {
            feed.Add(name, new float[total], 1, total);
        }
        var retake = new bool[total * names.Count];
        Array.Fill(retake, true);
        feed.Add("retake", retake, 1, total, names.Count);
        if (config.UseContinuousAcceleration)
        {
            feed.AddScalar("steps", (long)steps);
        }
        else
        {
            feed.AddScalar("speedup", DsTimeline.SpeedupForSteps(steps));
        }
        if (Files.Speakers is { } speakers)
        {
            feed.Add("spk_embed", DsSpeakers.ByFrame(speakers, phrase, ModelRole.Variance), 1, total, speakers.HiddenSize);
        }
        using var outputs = feed.Run();
        foreach (var name in names)
        {
            phrase.PredictedVariances[name] = outputs.First(o => o.Name == name + "_pred").AsTensor<float>().ToArray();
        }
    }

    /// <summary>Ported from OpenUtau DiffSingerVariance.Process: with predict_dur the linguistic encoder gets word_div and word_dur instead of ph_dur.</summary>
    private (DenseTensor<float>, DenseTensor<bool>) RunWordMode(List<string> phonemes, long[] phDur)
    {
        vowels ??= DsWordDivision.LoadDictionary(Files);
        var (wordDiv, wordDur) = DsWordDivision.Compute(Files, vowels, phonemes, phDur);
        return DsLinguistic.RunWordMode(Files, linguistic, phonemes, wordDiv, wordDur);
    }

    public void Dispose()
    {
        linguistic.Dispose();
        variance.Dispose();
    }
}
