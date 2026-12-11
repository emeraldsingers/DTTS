namespace DiffTTS.Core.DiffSinger;

/// <summary>Acoustic + optional variance + vocoder for one voice. Turns a laid-out phrase into audio.</summary>
public sealed class DsSynthesizer : IDisposable
{
    public DsSynthesizer(DsAcoustic acoustic, DsVocoder vocoder, DsVariance? variance)
    {
        vocoder.CheckCompatible(acoustic.Files.Config);
        var missing = acoustic.RequiredVariances.Except(variance?.PredictedNames ?? []).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidDataException($"Acoustic model needs [{string.Join(", ", missing)}] but the voice has no variance model predicting them.");
        }
        Acoustic = acoustic;
        Vocoder = vocoder;
        Variance = variance;
    }

    public DsAcoustic Acoustic { get; }
    public DsVocoder Vocoder { get; }
    public DsVariance? Variance { get; }
    public int SampleRate => Vocoder.Config.SampleRate;
    public double FrameMs => Acoustic.Files.Config.FrameMs;

    public float[] Render(DsPhrase phrase, DsRenderSettings settings)
    {
        if (Variance is not null && Acoustic.RequiredVariances.Count > 0)
        {
            Variance.Predict(phrase, settings.VarianceSteps);
        }
        var f0 = phrase.PitchMidi.Select(DsTimeline.MidiToHz).ToArray();
        var acousticF0 = f0;
        if (Vocoder.Config.PitchControllable)
        {
            var shift = phrase.Curve(Curves.ToneShift, 0);
            acousticF0 = [.. f0.Select((hz, i) => hz * (float)Math.Pow(2, shift[i] / 1200.0))];
        }
        var mel = Acoustic.Run(phrase, acousticF0, settings);
        return Vocoder.Run(mel, Acoustic.Files.Config.MelBase, f0);
    }

    public void Dispose()
    {
        Acoustic.Dispose();
        Vocoder.Dispose();
        Variance?.Dispose();
    }
}
