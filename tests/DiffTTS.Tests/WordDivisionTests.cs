using DiffTTS.Core.DiffSinger;

namespace DiffTTS.Tests;

public class WordDivisionTests
{
    private static readonly HashSet<string> Vowels = ["a", "i", "SP", "AP"];

    private static (long[] Div, long[] Dur) Compute(string[] phonemes, long[] durations) =>
        DsWordDivision.Compute(phonemes, durations, Vowels.Contains);

    [Fact]
    public void WordsStartAtEachVowelAndTailIsItsOwnWord()
    {
        // Segments SP k | a s | i | SP: a word starts at each vowel, the head and onset form the leading word.
        var (div, dur) = Compute(["SP", "k", "a", "s", "i", "SP"], [8, 3, 10, 4, 12, 8]);
        Assert.Equal([2L, 2L, 1L, 1L], div);
        Assert.Equal([11L, 14L, 12L, 8L], dur);
    }

    [Fact]
    public void WordSumsMatchPhonemeAndFrameTotals()
    {
        long[] frames = [8, 5, 7, 2, 9, 3, 6, 8];
        var (div, dur) = Compute(["SP", "s", "a", "t", "i", "AP", "a", "SP"], frames);
        Assert.Equal(frames.Length, div.Sum());
        Assert.Equal(frames.Sum(), dur.Sum());
        Assert.Equal(div.Length, dur.Length);
    }

    [Fact]
    public void HeadAndTailPaddingNeverCountAsVowels()
    {
        // Only SP-like padding is a "vowel" here, so the padding must be skipped and the last real phoneme used.
        var (div, _) = DsWordDivision.Compute(["SP", "k", "t", "SP"], [8, 2, 2, 8], s => s == "SP");
        Assert.Equal([2L, 1L, 1L], div);
    }

    [Fact]
    public void PhraseWithoutVowelFallsBackToLastRealPhoneme()
    {
        var (div, dur) = Compute(["SP", "k", "t", "SP"], [8, 2, 2, 8]);
        Assert.Equal([2L, 1L, 1L], div);
        Assert.Equal([10L, 2L, 8L], dur);
    }

    [Fact]
    public void EmptyPhraseIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => Compute(["SP", "SP"], [8, 8]));
    }

    [Fact]
    public void DurationCountMustMatchPhonemes()
    {
        Assert.Throws<InvalidDataException>(() => Compute(["SP", "a", "SP"], [8, 8]));
    }

    [Fact]
    public void DictionaryTypesComeFromDsdictAndSpApAreVowels()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-wd");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "phonemes.txt"), "SP\nAP\na\nk\n");
            File.WriteAllText(Path.Combine(dir.FullName, "dsconfig.yaml"), "phonemes: phonemes.txt\npredict_dur: true\n");
            File.WriteAllText(Path.Combine(dir.FullName, "DSDICT.yaml"), "symbols:\n- {symbol: a, type: vowel}\n- {symbol: k, type: stop}\nentries:\n- {grapheme: ka, phonemes: [k, a]}\n");
            var dictionary = DsWordDivision.LoadDictionary(DsModelFiles.Load(Path.Combine(dir.FullName, "dsconfig.yaml")));
            Assert.True(dictionary.IsVowel("a"));
            Assert.False(dictionary.IsVowel("k"));
            Assert.True(dictionary.IsVowel("SP"));
            Assert.True(dictionary.IsValidSymbol("AP"));
            Assert.False(dictionary.IsValidSymbol("zz"));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

/// <summary>Needs DIFFTTS_TEST_WORD_SINGER pointing at an OpenUtau singer folder whose dsvariance has predict_dur: true.</summary>
[Trait("Category", "Integration")]
public class VarianceWordModeIntegrationTests
{
    [Fact]
    public void WordModeVariancePredictsCurvesForTheFullPhrase()
    {
        var singer = Environment.GetEnvironmentVariable("DIFFTTS_TEST_WORD_SINGER");
        if (singer is null)
        {
            return;
        }
        var files = DsModelFiles.Load(Path.Combine(singer, "dsvariance/dsconfig.yaml"));
        Assert.True(files.Config.PredictDur);
        using var variance = new DsVariance(files);
        var phonemes = files.Phonemes.Keys.Where(k => k is not ("SP" or "AP" or "cl")).Take(3).ToArray();
        var phrase = DsPhrase.FromMilliseconds([.. phonemes.Select(p => (p, 120.0))], files.Config.FrameMs, 57);
        variance.Predict(phrase, 20);
        Assert.NotEmpty(variance.PredictedNames);
        foreach (var name in variance.PredictedNames)
        {
            var curve = phrase.PredictedVariances[name];
            Assert.Equal(phrase.TotalFrames, curve.Length);
            Assert.All(curve, v => Assert.True(float.IsFinite(v)));
        }
    }
}
