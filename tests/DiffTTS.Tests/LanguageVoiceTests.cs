using DiffTTS.Core.Prosody;
using DiffTTS.Core.Synthesis;
using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class LanguageVoiceTests
{
    private static VoicePreset Preset() => new() { Name = "v", Models = new PresetModels { Acoustic = "/x/dsconfig.yaml" } };

    private static TtsVoice Voice(string model) => new() { Engine = "sherpa-vits", Model = model };

    [Fact]
    public void ChosenVoiceOfARunWinsOnlyForThatRun()
    {
        var main = Voice("/m/main");
        var picked = Voice("/m/picked");
        var settings = new LineSettings { Prosody = main, RunVoices = new Dictionary<string, TtsVoice> { [PresetProsody.RunKey(1, 2)] = picked } };
        var prosody = settings.Apply(Preset(), "hello", ["en", "ru"], []).Prosody;
        Assert.Equal(picked, prosody.RhythmForRun(1, 2, "en"));
        Assert.Equal(main, prosody.RhythmForRun(1, 1, "en"));
        Assert.Equal(main, prosody.RhythmForRun(0, 2, "en"));
        Assert.Equal(picked, prosody.IntonationForRun(1, 2, "en"));
    }

    [Fact]
    public void WithoutAnOverrideNothingChanges()
    {
        var main = Voice("/m/main");
        var prosody = new LineSettings { Prosody = main }.Apply(Preset(), "hello", ["en"], []).Prosody;
        Assert.Equal(main, prosody.RhythmForRun(0, 0, "en"));
        Assert.Null(prosody.RunVoices);
    }
}
