using System.Text.Json;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.DiffSinger;

/// <summary>One dsconfig.yaml with its own phoneme table, language table and speaker embeddings. Every model of a voice has its own.</summary>
public sealed class DsModelFiles
{
    private DsModelFiles(string configPath, DsConfig config, IReadOnlyDictionary<string, int> phonemes, IReadOnlyDictionary<string, int> languages, SpeakerTable? speakers)
    {
        ConfigPath = configPath;
        Config = config;
        Phonemes = phonemes;
        Languages = languages;
        Speakers = speakers;
    }

    public string ConfigPath { get; }
    public string Directory => Path.GetDirectoryName(ConfigPath)!;
    public DsConfig Config { get; }
    public IReadOnlyDictionary<string, int> Phonemes { get; }
    public IReadOnlyDictionary<string, int> Languages { get; }
    public SpeakerTable? Speakers { get; }

    public static DsModelFiles Load(string configPath)
    {
        configPath = Path.GetFullPath(configPath);
        var dir = Path.GetDirectoryName(configPath)!;
        var config = Yaml.Deserializer.Deserialize<DsConfig>(File.ReadAllText(configPath)) ?? new DsConfig();
        var phonemes = LoadPhonemes(PathResolver.ResolveOrThrow(dir, config.Phonemes, "Phoneme table"));
        IReadOnlyDictionary<string, int> languages = new Dictionary<string, int>();
        if (config.UseLangId)
        {
            if (string.IsNullOrEmpty(config.Languages))
            {
                throw new InvalidDataException($"{configPath}: use_lang_id is true but \"languages\" is not set.");
            }
            languages = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(PathResolver.ResolveOrThrow(dir, config.Languages, "Language table")))!;
        }
        var speakers = config.Speakers is { Count: > 0 } ? SpeakerTable.Load(dir, config.Speakers, config.HiddenSize) : null;
        return new DsModelFiles(configPath, config, phonemes, languages, speakers);
    }

    public string ResolveFile(string? relative, string what)
    {
        if (string.IsNullOrEmpty(relative))
        {
            throw new InvalidDataException($"{ConfigPath}: \"{what}\" is not set.");
        }
        return PathResolver.ResolveOrThrow(Directory, relative, what);
    }

    public bool HasPhoneme(string phoneme) => Phonemes.ContainsKey(phoneme);

    public long Token(string phoneme) =>
        Phonemes.TryGetValue(phoneme, out var id) ? id : throw new InvalidDataException($"Phoneme \"{phoneme}\" is not in the phoneme table of {ConfigPath}.");

    /// <summary>Language id of a "lang/phoneme" symbol; 0 for symbols without a prefix (SP, AP, cl). Ported from OpenUtau DiffSingerUtils.PhonemeLanguage.</summary>
    public long LanguageId(string phoneme)
    {
        var slash = phoneme.IndexOf('/', StringComparison.Ordinal);
        var lang = slash >= 0 ? phoneme[..slash] : "";
        return Languages.GetValueOrDefault(lang, 0);
    }

    private static Dictionary<string, int> LoadPhonemes(string path)
    {
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path))!;
        }
        var result = new Dictionary<string, int>();
        var lines = File.ReadAllLines(path);
        for (var i = 0; i < lines.Length; i++)
        {
            result[lines[i].Trim()] = i;
        }
        return result;
    }
}
