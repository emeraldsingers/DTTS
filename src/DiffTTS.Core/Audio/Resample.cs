using NWaves.Operations;
using NWaves.Signals;

namespace DiffTTS.Core.Audio;

public static class Resample
{
    public static float[] To(float[] samples, int fromRate, int toRate)
    {
        if (fromRate == toRate)
        {
            return samples;
        }
        return Operation.Resample(new DiscreteSignal(fromRate, samples), toRate).Samples;
    }
}
