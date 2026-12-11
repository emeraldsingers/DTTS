using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.Voices;

/// <summary>Display name of a speaker from character.yaml subbanks ("color" names the speaker, "suffix" is the dsconfig entry).</summary>
public sealed record Subbank(string Color, string Suffix);

/// <summary>Reads an OpenUtau DiffSinger singer folder.</summary>
public static class OpenUtauSinger
{
    public static string? DisplayName(string singerDir) => ReadCharacter(singerDir)?.Name;

    public static IReadOnlyList<Subbank> Subbanks(string singerDir) =>
        [.. (ReadCharacter(singerDir)?.Subbanks ?? []).Select(s => new Subbank(s.Color ?? s.Suffix ?? "", s.Suffix ?? ""))];

    /// <summary>A preset for the singer folder with its own dsdur/dspitch/dsvariance/dsvocoder, speakers matched to <paramref name="acousticSpeaker"/>.</summary>
    public static VoicePreset CreatePreset(string singerDir, string name, string? acousticSpeaker, string language)
    {
        var spec = DsVoiceSpec.FromOpenUtauSinger(singerDir);
        var models = new PresetModels
        {
            Acoustic = spec.Acoustic,
            Variance = spec.Variance,
            Pitch = spec.Pitch,
            Dur = spec.Dur,
            Vocoder = spec.Vocoder,
        };
        var report = SpeakerMatcher.Match(models, acousticSpeaker);
        return new VoicePreset { Name = name, Models = models, Speakers = report.Selection, Language = language };
    }

    private static CharacterYaml? ReadCharacter(string singerDir)
    {
        var path = PathResolver.Resolve(singerDir, "character.yaml");
        return path is null ? null : Yaml.Deserializer.Deserialize<CharacterYaml>(File.ReadAllText(path));
    }

    private sealed class CharacterYaml
    {
        public string? Name { get; set; }
        public List<SubbankYaml>? Subbanks { get; set; }
    }

    private sealed class SubbankYaml
    {
        public string? Color { get; set; }
        public string? Suffix { get; set; }
    }
}
