using DiffTTS.Core.Audio;
using DiffTTS.Core.Onnx;
using Microsoft.ML.OnnxRuntime;

namespace DiffTTS.Core.Prosody;

/// <summary>F0 in Hz per frame (0 where unvoiced) with a fixed frame step.</summary>
public sealed record F0Track(float[] Hz, bool[] Voiced, double FrameSec)
{
    public double DurationSec => Hz.Length * FrameSec;
}

/// <summary>RMVPE pitch extractor (ONNX from github.com/yxlllc/RMVPE release 230917): 16 kHz mono in, F0 and unvoiced flags every 10 ms out.</summary>
public sealed class Rmvpe : IDisposable
{
    public const int SampleRate = 16000;
    public const int Hop = 160;

    private readonly InferenceSession session;
    private readonly string path;

    public Rmvpe(string modelPath)
    {
        path = modelPath;
        session = OnnxSessions.Create(modelPath);
    }

    /// <param name="threshold">Voicing threshold of the RMVPE decoder; lower marks more frames voiced.</param>
    public F0Track Extract(float[] samples, int sampleRate, float threshold = 0.03f)
    {
        var wave = Resample.To(samples, sampleRate, SampleRate);
        var feed = new OnnxFeed(session, path);
        feed.Add("waveform", wave, 1, wave.Length);
        feed.AddScalar("threshold", threshold);
        using var outputs = feed.Run();
        var f0 = outputs.First(o => o.Name == "f0").AsTensor<float>().ToArray();
        var uv = outputs.First(o => o.Name == "uv").AsTensor<bool>().ToArray();
        var voiced = uv.Select(u => !u).ToArray();
        for (var i = 0; i < f0.Length; i++)
        {
            if (!voiced[i])
            {
                f0[i] = 0;
            }
        }
        return new F0Track(f0, voiced, Hop / (double)SampleRate);
    }

    public void Dispose() => session.Dispose();
}
