using DiffTTS.Core.Editing;
using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Text;
using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class ScriptTests
{
    private static readonly string[] Phonemes = ["SP", "AP", "a", "t"];
    private static readonly string[] RuEnJaZh = ["ru", "en", "ja", "zh"];

    private static VoicePreset Preset(string acoustic = "/bank/ac/dsconfig.yaml") => new()
    {
        Name = "v",
        Models = new PresetModels { Acoustic = acoustic },
        Language = "ru",
        Prosody = new PresetProsody { BaseMidi = 57 },
    };

    [Fact]
    public void GuessesMainLanguageFromScript()
    {
        Assert.Equal("ja", ScriptLanguage.GuessPrimary(TestText.Get("line_ja_kanji_kana"), RuEnJaZh, "ru"));
        Assert.Equal("zh", ScriptLanguage.GuessPrimary(TestText.Get("line_han_only"), RuEnJaZh, "ru"));
        Assert.Equal("ja", ScriptLanguage.GuessPrimary(TestText.Get("line_han_only"), ["ru", "ja"], "ru"));
        Assert.Equal("ru", ScriptLanguage.GuessPrimary(TestText.Get("line_ru_with_en"), RuEnJaZh, "en"));
        Assert.Equal("en", ScriptLanguage.GuessPrimary("Hello there", RuEnJaZh, "ru"));
        Assert.Equal("ru", ScriptLanguage.GuessPrimary("123 !", RuEnJaZh, "ru"));
    }

    [Fact]
    public void LineSettingsShiftPitchAndPickVoicesForOtherLanguages()
    {
        var piperRu = new TtsCatalogEntry("ru", new TtsVoice { Engine = "sherpa-vits", Model = "/tts/vits-piper-ru_RU-denis-medium" }, ["ru"]);
        var piperEn = new TtsCatalogEntry("en", new TtsVoice { Engine = "sherpa-vits", Model = "/tts/vits-piper-en_US-lessac-medium" }, ["en"]);
        var qwen = new TtsCatalogEntry("q", new TtsVoice { Engine = ProsodyServices.QwenEngine, Model = "/tts/qwen", Voice = "vivian" }, TtsCatalog.QwenLanguages);
        TtsCatalogEntry[] catalog = [piperRu, piperEn, qwen];

        var line = new LineSettings { Prosody = piperRu.Voice, PitchShift = 3, Range = 0.5f, Speed = 1.2, Steps = 8 };
        var applied = line.Apply(Preset(), TestText.Get("line_ru_with_en"), ["ru", "en"], catalog);
        Assert.Equal("ru", applied.Language);
        Assert.Equal(60, applied.Prosody.BaseMidi);
        Assert.Equal(0.5f, applied.Prosody.PitchRange);
        Assert.Equal(1.2, applied.Prosody.Speed);
        Assert.Equal(8, applied.Render.Steps);
        Assert.Equal(piperRu.Voice, applied.Prosody.Rhythm);
        Assert.Equal(piperEn.Voice, applied.Prosody.RhythmFor("en"));

        // Qwen speaks every language with the same voice, so no per-language voices are added.
        var withQwen = (line with { Prosody = qwen.Voice }).Apply(Preset(), "Hello", ["ru", "en"], catalog);
        Assert.Equal("en", withQwen.Language);
        Assert.Null(withQwen.Prosody.Languages);

        var dsOnly = new LineSettings().Apply(Preset(), "Hello", ["ru", "en"], catalog);
        Assert.Null(dsOnly.Prosody.Rhythm);
        Assert.Equal(57, dsOnly.Prosody.BaseMidi);
    }

    [Fact]
    public void LineSpeakerMatchesOtherModelsByName()
    {
        using var bank = new FakeBank();
        var models = new PresetModels
        {
            Acoustic = bank.Model("ac", "acoustic: a.onnx\n", Phonemes, ["embeds/emerald_normal", "embeds/emerald_Power"]),
            Variance = bank.Model("var", "variance: v.onnx\n", Phonemes, ["emerald_normal", "emerald_power"]),
        };
        var preset = Preset() with { Models = models, Speakers = SpeakerMatcher.Match(models, "emerald_normal").Selection };
        var applied = new LineSettings { Speaker = "emerald_Power" }.Apply(preset, "a", ["ru"], []);
        Assert.Equal("embeds/emerald_Power", applied.Speakers.Acoustic);
        Assert.Equal("emerald_power", applied.Speakers.Variance);
    }

    [Fact]
    public void ScriptRoundTripsAndMixesLines()
    {
        var path = Path.Combine(Path.GetTempPath(), $"difftts-{Guid.NewGuid():N}{DttsScript.Extension}");
        try
        {
            var script = new DttsScript
            {
                Lines =
                [
                    new ScriptLine("A", "one", new LineSettings { PitchShift = -2, Prosody = new TtsVoice { Engine = "qwen3", Model = "/m", Voice = "ryan" } }),
                    new ScriptLine("B", "two", new LineSettings { Language = "en", PauseAfterMs = 0 }),
                ],
            };
            script.Save(path);
            var loaded = DttsScript.Load(path);
            Assert.Equal(script.Lines, loaded.Lines);
        }
        finally
        {
            File.Delete(path);
        }

        var mixed = DttsScript.Mix(
        [
            ([1f, 1f], 10, new LineSettings { Volume = 0.5f, PauseAfterMs = 200 }),
            ([1f, 1f, 1f, 1f], 20, new LineSettings { PauseAfterMs = 0 }),
        ], 10);
        Assert.Equal(6, mixed.Length);
        Assert.Equal([0.5f, 0.5f, 0f, 0f], mixed[..4]);
    }

    [Fact]
    public void ReadsSingerImagesAndCatalogFolders()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-singer").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "character.yaml"), "name: Test\nimage: Icon.BMP\nportrait: portrait.png\nportrait_opacity: 0.5\nsubbanks:\n- color: '1: Normal'\n  suffix: embeds/t_normal\n");
            File.WriteAllBytes(Path.Combine(dir, "icon.bmp"), [0]);
            var info = OpenUtauSinger.Info(dir);
            Assert.Equal("Test", info.Name);
            Assert.NotNull(info.Image);
            Assert.Null(info.Portrait);
            Assert.Equal(0.5f, info.PortraitOpacity);
            Assert.Equal("embeds/t_normal", Assert.Single(info.Subbanks).Suffix);

            var qwen = Directory.CreateDirectory(Path.Combine(dir, "tts", "qwen-0.6b", "embeddings")).FullName;
            File.WriteAllText(Path.Combine(qwen, "speaker_ids.json"), "{\"vivian\": 1, \"ryan\": 2}");
            Directory.CreateDirectory(Path.Combine(dir, "tts", "vits-piper-ru_RU-denis-medium"));
            Directory.CreateDirectory(Path.Combine(dir, "tts", "unrelated"));
            var entries = TtsCatalog.Scan([Path.Combine(dir, "tts"), Path.Combine(dir, "missing")]);
            Assert.Equal(3, entries.Count);
            Assert.Equal(["ru"], entries.Single(e => e.Voice.Engine == "sherpa-vits").Languages);
            Assert.Equal(["ryan", "vivian"], entries.Where(e => e.Voice.Engine == ProsodyServices.QwenEngine).Select(e => e.Voice.Voice));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ScriptKeepsWhatEachLineWasRenderedWith()
    {
        var qwen = new TtsVoice { Engine = ProsodyServices.QwenEngine, Model = "/tts/qwen", Voice = "vivian" };
        var info = new LineRenderInfo("Emerald Power", "/bank/ac/dsconfig.yaml", qwen, 20, 0.6, "0.2.0", new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        var script = new DttsScript { Lines = [new ScriptLine("Emerald Power", "hi", new LineSettings { Prosody = qwen }, RenderedWith: info), new ScriptLine("Other", "yo", new LineSettings())] };
        var path = Path.Combine(Directory.CreateTempSubdirectory("difftts-script").FullName, "s" + DttsScript.Extension);
        script.Save(path);
        var loaded = DttsScript.Load(path);
        Assert.Equal(info, loaded.Lines[0].RenderedWith);
        Assert.Equal(qwen, loaded.Lines[0].Settings.Prosody);
        Assert.Null(loaded.Lines[1].RenderedWith);
    }
}
