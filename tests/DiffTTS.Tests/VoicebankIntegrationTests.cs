using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Tests;

/// <summary>Needs DIFFTTS_TEST_BANK pointing at the smok mega bank root (the folder with singers/ and files/).</summary>
[Trait("Category", "Integration")]
public class VoicebankIntegrationTests
{
    private static string? Bank => Environment.GetEnvironmentVariable("DIFFTTS_TEST_BANK");

    [Fact]
    public void LoadsEmeraldModelsWithCaseMismatchedEmbeds()
    {
        if (Bank is null)
        {
            return;
        }
        var acoustic = DsModelFiles.Load(Path.Combine(Bank, "singers/emerald/dsconfig.yaml"));
        Assert.Equal(4, acoustic.Speakers!.Names.Count);
        Assert.Equal(384, acoustic.Speakers.HiddenSize);
        Assert.True(acoustic.Speakers.IndexOf("Emerald_Power") >= 0);
        var dur = DsModelFiles.Load(Path.Combine(Bank, "singers/emerald/dsdur/dsconfig.yaml"));
        Assert.Equal(acoustic.Speakers.IndexOf("emerald_power"), dur.Speakers!.IndexOf("embeds/emerald_Power"));
    }

    [Fact]
    public void RendersVoicedAudioAtRequestedPitch()
    {
        if (Bank is null)
        {
            return;
        }
        var singer = Path.Combine(Bank, "singers/emerald");
        var acoustic = DsModelFiles.Load(Path.Combine(singer, "dsconfig.yaml"));
        using var synth = new DsSynthesizer(
            new DsAcoustic(acoustic),
            new DsVocoder(DsVocoder.Locate(acoustic, null)!),
            new DsVariance(DsModelFiles.Load(Path.Combine(singer, "dsvariance/dsconfig.yaml"))));
        var phrase = DsPhrase.FromMilliseconds([("ru/a", 400)], synth.FrameMs, 57);
        var samples = synth.Render(phrase, new DsRenderSettings { Steps = 4 });

        Assert.Equal(phrase.TotalFrames * 512, samples.Length);
        var vowel = samples.AsSpan(samples.Length / 2 - 2048, 4096).ToArray();
        Assert.InRange(EstimateF0(vowel, synth.SampleRate), 210, 230);
    }

    private static double EstimateF0(float[] x, int sampleRate)
    {
        var mean = x.Average();
        var best = 0;
        var bestValue = double.MinValue;
        for (var lag = sampleRate / 500; lag < sampleRate / 80; lag++)
        {
            double sum = 0;
            for (var i = 0; i + lag < x.Length; i++)
            {
                sum += (x[i] - mean) * (x[i + lag] - mean);
            }
            if (sum > bestValue)
            {
                bestValue = sum;
                best = lag;
            }
        }
        return sampleRate / (double)best;
    }
}
