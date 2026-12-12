using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class LanguageVoiceTests
{
    private static VoicePreset Preset() => new() { Name = "v", Models = new PresetModels { Acoustic = "/x/dsconfig.yaml" } };

    private static TtsVoice Voice(string model) => new() { Engine = "sherpa-vits", Model = model };

    [Fact]
    public void ChosenVoiceOfALanguageWinsOverTheAutomaticOne()
    {
        var main = Voice("/m/main");
        var picked = Voice("/m/picked");
        var settings = new LineSettings { Prosody = main, LanguageVoices = new Dictionary<string, TtsVoice> { ["en"] = picked } };
        var applied = settings.Apply(Preset(), "hello", ["en", "ru"], []);
        Assert.Equal(picked, applied.Prosody.RhythmFor("en"));
        Assert.Equal(main, applied.Prosody.RhythmFor("ru"));
    }

    [Fact]
    public void WithoutAnOverrideNothingChanges()
    {
        var main = Voice("/m/main");
        var applied = new LineSettings { Prosody = main }.Apply(Preset(), "hello", ["en"], []);
        Assert.Equal(main, applied.Prosody.RhythmFor("en"));
    }
}
