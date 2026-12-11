using DiffTTS.Core.Onnx;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Runs the linguistic encoder shared by duration, pitch and variance models.</summary>
internal static class DsLinguistic
{
    /// <summary>Phoneme mode: tokens + ph_dur (predict_dur false).</summary>
    /// <param name="tolerant">Substitute unknown phonemes instead of failing (pitch models with an older phoneme set).</param>
    public static (DenseTensor<float> EncoderOut, DenseTensor<bool> XMasks) RunPhonemeMode(DsModelFiles files, InferenceSession session, IReadOnlyList<string> phonemes, long[] phDur, bool tolerant = false)
    {
        var feed = Base(files, session, phonemes, tolerant);
        feed.Add("ph_dur", phDur, 1, phDur.Length);
        return Run(feed);
    }

    /// <summary>Word mode: tokens + word_div + word_dur (predict_dur true).</summary>
    /// <param name="tolerant">Substitute unknown phonemes instead of failing (pitch models with an older phoneme set).</param>
    public static (DenseTensor<float> EncoderOut, DenseTensor<bool> XMasks) RunWordMode(DsModelFiles files, InferenceSession session, IReadOnlyList<string> phonemes, long[] wordDiv, long[] wordDur, bool tolerant = false)
    {
        var feed = Base(files, session, phonemes, tolerant);
        feed.Add("word_div", wordDiv, 1, wordDiv.Length);
        feed.Add("word_dur", wordDur, 1, wordDur.Length);
        return Run(feed);
    }

    private static OnnxFeed Base(DsModelFiles files, InferenceSession session, IReadOnlyList<string> phonemes, bool tolerant = false)
    {
        var feed = new OnnxFeed(session, files.ResolveFile(files.Config.Linguistic, "linguistic"));
        Func<string, long> token = tolerant ? files.TokenOrClosest : files.Token;
        feed.Add("tokens", phonemes.Select(token).ToArray(), 1, phonemes.Count);
        if (files.Config.UseLangId)
        {
            feed.Add("languages", phonemes.Select(files.LanguageId).ToArray(), 1, phonemes.Count);
        }
        return feed;
    }

    private static (DenseTensor<float>, DenseTensor<bool>) Run(OnnxFeed feed)
    {
        using var outputs = feed.Run();
        var encoderOut = outputs.First(o => o.Name == "encoder_out").AsTensor<float>();
        var xMasks = outputs.First(o => o.Name == "x_masks").AsTensor<bool>();
        return ((DenseTensor<float>)encoderOut.Clone(), (DenseTensor<bool>)xMasks.Clone());
    }
}
