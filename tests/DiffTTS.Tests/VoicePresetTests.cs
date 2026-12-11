using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

/// <summary>Builds a tiny fake voicebank (configs, phoneme tables, embeds; no ONNX files) in a temp folder.</summary>
public sealed class FakeBank : IDisposable
{
    public FakeBank()
    {
        Root = Directory.CreateTempSubdirectory("difftts-bank").FullName;
    }

    public string Root { get; }

    public string Model(string folder, string yaml, string[] phonemes, string[] speakers, int hidden = 4)
    {
        var dir = Path.Combine(Root, folder);
        Directory.CreateDirectory(Path.Combine(dir, "embeds"));
        File.WriteAllText(Path.Combine(dir, "phonemes.json"), "{" + string.Join(",", phonemes.Select((p, i) => $"\"{p}\":{i}")) + "}");
        foreach (var s in speakers)
        {
            File.WriteAllBytes(Path.Combine(dir, s + ".emb"), new byte[hidden * 4]);
        }
        var speakerYaml = speakers.Length == 0 ? "" : "speakers:\n" + string.Join("", speakers.Select(s => $"  - {s}\n"));
        File.WriteAllText(Path.Combine(dir, "dsconfig.yaml"), $"phonemes: phonemes.json\nhidden_size: {hidden}\n{speakerYaml}{yaml}");
        return Path.Combine(dir, "dsconfig.yaml");
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

public class VoicePresetTests
{
    private static readonly string[] Phonemes = ["SP", "AP", "a", "t"];

    [Fact]
    public void MatchesSpeakersByNameAcrossFoldersAndCase()
    {
        using var bank = new FakeBank();
        var models = new PresetModels
        {
            Acoustic = bank.Model("ac", "acoustic: a.onnx\n", Phonemes, ["embeds/Alice", "embeds/Bob"]),
            Variance = bank.Model("var", "variance: v.onnx\n", Phonemes, ["bob", "carol"]),
            Pitch = bank.Model("pitch", "pitch: p.onnx\n", Phonemes, ["carol"]),
            Dur = bank.Model("dur", "dur: d.onnx\n", Phonemes, ["dave", "embeds/BOB"]),
        };
        var report = SpeakerMatcher.Match(models, "Bob");
        Assert.Equal(new SpeakerSelection("embeds/Bob", "bob", "carol", "embeds/BOB"), report.Selection);
        var pitch = Assert.Single(report.NeedsAttention);
        Assert.Equal(ModelRole.Pitch, pitch.Role);
    }

    [Fact]
    public void OverrideWinsAndUnknownOverrideFails()
    {
        using var bank = new FakeBank();
        var models = new PresetModels
        {
            Acoustic = bank.Model("ac", "acoustic: a.onnx\n", Phonemes, ["alice"]),
            Pitch = bank.Model("pitch", "pitch: p.onnx\n", Phonemes, ["x", "y"]),
        };
        Assert.Equal("y", SpeakerMatcher.Match(models, "alice", new SpeakerSelection(null, Pitch: "Y")).Selection.Pitch);
        Assert.Throws<ArgumentException>(() => SpeakerMatcher.Match(models, "alice", new SpeakerSelection(null, Pitch: "z")));
        Assert.Throws<ArgumentException>(() => SpeakerMatcher.Match(models, "nobody"));
    }

    [Fact]
    public void PresetRoundTripsThroughStore()
    {
        var dir = Directory.CreateTempSubdirectory("difftts-voices").FullName;
        try
        {
            var store = new PresetStore(dir);
            var preset = new VoicePreset
            {
                Name = "a/b: test",
                Models = new PresetModels { Acoustic = "/x/dsconfig.yaml", Pitch = "/y/dsconfig.yaml" },
                Speakers = new SpeakerSelection("s1", Pitch: "s2"),
                Language = "en",
                Prosody = new PresetProsody { BaseMidi = 50, Speed = 1.25 },
            };
            var path = store.Save(preset);
            Assert.Equal(Path.Combine(dir, "a_b_ test.json"), path);
            var loaded = store.Load("a/b: test");
            Assert.Equal(preset.Models, loaded.Models);
            Assert.Equal(preset.Speakers, loaded.Speakers);
            Assert.Equal(preset.Prosody, loaded.Prosody);
            Assert.Equal(["a_b_ test"], store.Names());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ValidatorReportsMissingVarianceAndMissingFiles()
    {
        using var bank = new FakeBank();
        var preset = new VoicePreset
        {
            Name = "v",
            Models = new PresetModels { Acoustic = bank.Model("ac", "acoustic: a.onnx\nuse_tension_embed: true\n", Phonemes, []) },
        };
        var issues = VoiceValidator.Validate(preset);
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("tension", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("a.onnx", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("vocoder", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidatorRejectsDifferentFrameGrid()
    {
        using var bank = new FakeBank();
        var preset = new VoicePreset
        {
            Name = "v",
            Models = new PresetModels
            {
                Acoustic = bank.Model("ac", "acoustic: a.onnx\n", Phonemes, []),
                Dur = bank.Model("dur", "dur: d.onnx\nhop_size: 256\n", Phonemes, []),
            },
        };
        Assert.Contains(VoiceValidator.Validate(preset), i => i.Severity == IssueSeverity.Error && i.Message.Contains("hop_size 256", StringComparison.Ordinal));
    }

    [Fact]
    public void ClosestPhonemeSubstitutesWithinTheSameLanguage()
    {
        using var bank = new FakeBank();
        var files = DsModelFiles.Load(bank.Model("pitch", "pitch: p.onnx\n", ["SP", "ru/b", "ru/by", "ru/ax", "en/zh"], []));
        Assert.Equal(files.Token("ru/b"), files.TokenOrClosest("ru/bb"));
        Assert.Equal(files.Token("SP"), files.TokenOrClosest("ja/zz"));
        Assert.Equal(files.Token("SP"), files.TokenOrClosest("ru/zh"));
    }

    [Fact]
    public void RussianAliasesResolveBothWays()
    {
        using var bank = new FakeBank();
        var oldNames = DsModelFiles.Load(bank.Model("old", "pitch: p.onnx\n", ["SP", "ru/by", "ru/ax", "ru/ts"], []));
        var newNames = DsModelFiles.Load(bank.Model("new", "pitch: p.onnx\n", ["SP", "ru/bj", "ru/A", "ru/c"], []));
        Assert.True(oldNames.HasPhoneme("ru/bj"));
        Assert.Equal(oldNames.Token("ru/by"), oldNames.Token("ru/bj"));
        Assert.Equal(oldNames.Token("ru/ax"), oldNames.TokenOrClosest("ru/A"));
        Assert.Equal(newNames.Token("ru/c"), newNames.Token("ru/ts"));
        Assert.False(newNames.HasPhoneme("ru/b"));
    }
}
