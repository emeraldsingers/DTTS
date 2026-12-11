using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.Voices;

/// <summary>Display name of a speaker from character.yaml subbanks ("color" names the speaker, "suffix" is the dsconfig entry).</summary>
public sealed record Subbank(string Color, string Suffix);

/// <summary>What character.yaml says about a singer: name, icon, portrait and voice colors. Image paths are absolute or null when the file is missing.</summary>
public sealed record SingerInfo(string Directory, string Name, string? Image, string? Portrait, float PortraitOpacity, IReadOnlyList<Subbank> Subbanks)
{
    /// <summary>Folder of the singer a preset's acoustic dsconfig belongs to.</summary>
    public static string DirectoryOf(VoicePreset preset) => Path.GetDirectoryName(Path.GetFullPath(preset.Models.Acoustic))!;
}

/// <summary>Reads an OpenUtau DiffSinger singer folder.</summary>
public static class OpenUtauSinger
{
    public static string? DisplayName(string singerDir) => ReadCharacter(singerDir)?.Name;

    /// <summary>Singer details from character.yaml; a folder without one gets its folder name and no images.</summary>
    public static SingerInfo Info(string singerDir)
    {
        var character = ReadCharacter(singerDir);
        string? File(string? relative) => string.IsNullOrWhiteSpace(relative) ? null : PathResolver.Resolve(singerDir, relative);
        return new SingerInfo(
            singerDir,
            character?.Name ?? Path.GetFileName(singerDir.TrimEnd('/', '\\')),
            File(character?.Image),
            File(character?.Portrait),
            character?.PortraitOpacity ?? 0.67f,
            Subbanks(singerDir));
    }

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
        public string? Image { get; set; }
        public string? Portrait { get; set; }
        public float? PortraitOpacity { get; set; }
        public List<SubbankYaml>? Subbanks { get; set; }
    }

    private sealed class SubbankYaml
    {
        public string? Color { get; set; }
        public string? Suffix { get; set; }
    }
}
