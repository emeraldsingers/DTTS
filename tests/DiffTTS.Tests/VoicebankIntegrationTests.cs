using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Editing;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;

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

    [Fact]
    public void RussianWordMapsToVoicePhonemesThroughDsdict()
    {
        if (Bank is null)
        {
            return;
        }
        var dur = DsModelFiles.Load(Path.Combine(Bank, "singers/emerald/dsdur/dsconfig.yaml"));
        var g2p = new DsG2p(dur.Directory, LanguageProfiles.ForLanguage("ru"), dur.HasPhoneme, dur.Config.UseLangId);
        Assert.EndsWith("dsdict-ru.yaml", g2p.DictionaryPath);
        var word = g2p.Word(TestText.Get("ru_privet"));
        // dsdict-ru maps unstressed "i" to ru/E.
        Assert.Equal(["ru/p", "ru/rj", "ru/E", "ru/vj", "ru/e", "ru/t"], word.Phonemes);
        Assert.Empty(word.Rejected);
        Assert.True(g2p.IsVowel("ru/e"));
        Assert.False(g2p.IsVowel("ru/t"));
        Assert.Equal(["ru/a", "SP"], g2p.Hint("a SP bogus").Phonemes);
        // One-letter prepositions come from data/g2p-overrides/ru.tsv, not from letter names.
        Assert.Equal(["ru/v"], g2p.Word(TestText.Get("ru_v")).Phonemes);
    }

    [Fact]
    public void MixedTextGetsPerWordLanguages()
    {
        if (Bank is null)
        {
            return;
        }
        using var voice = DsVoice.Load(DsVoiceSpec.FromOpenUtauSinger(Path.Combine(Bank, "singers/emerald")));
        var g2p = new G2pSet("ru", lang => voice.CreateG2p(LanguageProfiles.ForLanguage(lang)));
        var layout = PhraseLayout.Build(Assert.Single(TextSplitter.Split(TestText.Get("ru_mixed"))), g2p);
        Assert.Equal(["ru", "en", "ru"], layout.Words.Select(w => w.Lang));
        Assert.All(layout.Phonemes.Where(p => p.WordIndex == 1), p => Assert.StartsWith("en/", p.Symbol, StringComparison.Ordinal));
    }

    [Fact]
    public void RealCurvesFollowTheUserCurveOnTheEmeraldTensionChannel()
    {
        if (Bank is null)
        {
            return;
        }
        using var voice = DsVoice.Load(DsVoiceSpec.FromOpenUtauSinger(Path.Combine(Bank, "singers/emerald")));
        var g2p = voice.CreateG2p(LanguageProfiles.ForLanguage("ru"));
        var layout = PhraseLayout.Build(Assert.Single(TextSplitter.Split("\u0434\u0430")), g2p);
        var timed = new TimedPhrase(layout, [.. layout.Phonemes.Select((_, i) => i == 0 ? 0.0 : 120.0)], [.. layout.Groups.Select(_ => 60f)]);
        var settings = new DsRenderSettings { Steps = 5 };
        var plain = PhraseRenderer.RenderWithCurves(timed, voice, SpeakerSelection.Same(null), settings);
        Assert.True(plain.RealCurves.ContainsKey("tenc"));
        var drawn = PhraseEdits.DrawCurve(timed, PhraseCurves.Tension, 0, 100, timed.DurationsMs.Sum(), 100);
        var raised = PhraseRenderer.RenderWithCurves(drawn, voice, SpeakerSelection.Same(null), settings);
        // +100 on the user curve is +5 on the predicted tension (clamped at 10); the prediction itself is noisy, so compare the means.
        var inside = DsPhrase.HeadFrames..^DsPhrase.TailFrames;
        var difference = raised.RealCurves["tenc"][inside].Average() - plain.RealCurves["tenc"][inside].Average();
        Assert.InRange(difference, 2.5f, 5.5f);
    }

    [Fact]
    public void RendersRussianTextWithDurationAndPitchModels()
    {
        if (Bank is null)
        {
            return;
        }
        using var voice = DsVoice.Load(DsVoiceSpec.FromOpenUtauSinger(Path.Combine(Bank, "singers/asoqwer")));
        Assert.NotNull(voice.Pitch);
        var g2p = voice.CreateG2p(LanguageProfiles.ForLanguage("ru"));
        var sentence = Assert.Single(TextSplitter.Split(TestText.Get("ru_privet") + "!"));
        var timed = DsOnlyProsody.Time(PhraseLayout.Build(sentence, g2p), voice.Duration!, new DsOnlySettings { BaseMidi = 50 }, null);
        Assert.All(timed.DurationsMs.Skip(1), ms => Assert.InRange(ms, 20, 400));
        var settings = new DsRenderSettings { Steps = 4, PitchSteps = 4, VarianceSteps = 4 };
        var phrase = PhraseRenderer.ToFrames(timed, voice, SpeakerSelection.Same(null), settings);
        var voicedPitch = phrase.PitchMidi[(phrase.TotalFrames / 3)..(2 * phrase.TotalFrames / 3)];
        Assert.InRange(voicedPitch.Average(), 44, 56);
        var samples = voice.Synthesizer.Render(phrase, settings);
        Assert.Equal(phrase.TotalFrames * 512, samples.Length);
    }

    /// <summary>
    /// The bug this guards: phoneme colors were set in the editor but the renderer only looked at word colors, so the audio never changed.
    /// Diffusion noise makes two renders of the same input differ as much as a speaker change does, so this checks the speaker embedding the acoustic model is fed.
    /// </summary>
    [Fact]
    public void PhonemeColorsReachTheSpeakerEmbeddingOfTheAcousticModel()
    {
        if (Bank is null)
        {
            return;
        }
        var singer = Path.Combine(Bank, "singers/emerald");
        using var voice = DsVoice.Load(DsVoiceSpec.FromOpenUtauSinger(singer));
        var table = DsModelFiles.Load(Path.Combine(singer, "dsconfig.yaml")).Speakers!;
        var names = table.Names;
        var preset = DiffTTS.Core.Voices.OpenUtauSinger.CreatePreset(singer, "color-test", names[0], "ru");
        SpeakerSelection Speaker(string name) => DiffTTS.Core.Voices.SpeakerMatcher.Match(preset.Models, name).Selection;
        var g2p = voice.CreateG2p(LanguageProfiles.ForLanguage("ru"));
        var sentence = Assert.Single(TextSplitter.Split(TestText.Get("ru_privet") + "!"));
        var plain = DsOnlyProsody.Time(PhraseLayout.Build(sentence, g2p), voice.Duration!, new DsOnlySettings { BaseMidi = 50 }, null);
        var last = plain.Layout.Phonemes.Count - 1;
        var colored = PhraseEdits.SetPhonemeColors(plain, [last - 1, last], names[1]);
        var settings = new DsRenderSettings { Steps = 4 };

        float[] Embedding(TimedPhrase timed) =>
            DsSpeakers.ByFrame(table, PhraseRenderer.ToFrames(timed, voice, Speaker(names[0]), settings, null, PhraseRenderer.ColorMapFor(timed, Speaker)), ModelRole.Acoustic);
        var before = Embedding(plain);
        var after = Embedding(colored);

        Assert.Equal(before.Length, after.Length);
        var hidden = table.HiddenSize;
        var frames = before.Length / hidden;
        Assert.Equal(before[..(hidden * 10)], after[..(hidden * 10)]);
        Assert.NotEqual(before[(hidden * (frames - 8 - 6))..(hidden * (frames - 8 - 2))], after[(hidden * (frames - 8 - 6))..(hidden * (frames - 8 - 2))]);
    }

    [Fact]
    public void EveryBankPinyinSyllableMapsToMandarinMfaPhones()
    {
        var mfaZip = Environment.GetEnvironmentVariable("DIFFTTS_MFA_MANDARIN");
        if (Bank is null || mfaZip is null)
        {
            return;
        }
        using var zip = System.IO.Compression.ZipFile.OpenRead(mfaZip);
        using var meta = zip.Entries.First(e => e.Name == "meta.json").Open();
        var phoneSet = System.Text.Json.JsonDocument.Parse(meta).RootElement.GetProperty("phone_mapping").EnumerateObject().Select(p => p.Name).ToHashSet();
        var lexicon = new DiffTTS.Core.Prosody.MandarinAlignerLexicon(Path.Combine(AppContext.BaseDirectory, "data", "aligners", "mfa-zh.tsv"));
        var dict = File.ReadAllLines(Path.Combine(Bank, "files/dsdur/dsdict-zh.yaml"));
        var syllables = dict.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"grapheme: ([a-z]+), phonemes: \[zh/")).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.True(syllables.Count > 300, $"only {syllables.Count} pinyin entries found");
        var missing = new SortedSet<string>();
        foreach (var syllable in syllables)
        {
            foreach (var tone in new[] { "1", "2", "3", "4", "" })
            {
                try
                {
                    var (consonant, final) = lexicon.Syllable(syllable + tone);
                    foreach (var phone in consonant.Concat(final).Where(p => !phoneSet.Contains(p)))
                    {
                        missing.Add($"{syllable}{tone}:{phone}");
                    }
                }
                catch (ArgumentException)
                {
                    missing.Add($"{syllable}: no rule");
                }
            }
        }
        Assert.Empty(missing);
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
