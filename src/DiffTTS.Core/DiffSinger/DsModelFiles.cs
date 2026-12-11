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

    /// <summary>Whether the model knows the phoneme under its own name or an alias (<see cref="PhonemeAliases"/>).</summary>
    public bool HasPhoneme(string phoneme) => TryToken(phoneme, out _);

    public long Token(string phoneme) =>
        TryToken(phoneme, out var id) ? id : throw new InvalidDataException($"Phoneme \"{phoneme}\" is not in the phoneme table of {ConfigPath}.");

    private bool TryToken(string phoneme, out long id)
    {
        if (Phonemes.TryGetValue(phoneme, out var exact))
        {
            id = exact;
            return true;
        }
        foreach (var alias in PhonemeAliases.Of(phoneme))
        {
            if (Phonemes.TryGetValue(alias, out var aliased))
            {
                id = aliased;
                return true;
            }
        }
        id = 0;
        return false;
    }

    /// <summary>
    /// Token for a phoneme this model may not know (used by pitch models trained on an older phoneme set): the same-language phoneme with the longest common prefix, else SP.
    /// </summary>
    public long TokenOrClosest(string phoneme)
    {
        if (TryToken(phoneme, out var id))
        {
            return id;
        }
        var slash = phoneme.IndexOf('/', StringComparison.Ordinal);
        var lang = slash >= 0 ? phoneme[..(slash + 1)] : "";
        var best = Phonemes.Keys
            .Where(k => lang.Length == 0 ? !k.Contains('/', StringComparison.Ordinal) : k.StartsWith(lang, StringComparison.Ordinal))
            .Select(k => (Key: k, Common: CommonPrefix(k, phoneme)))
            .Where(x => x.Common > lang.Length)
            .OrderByDescending(x => x.Common).ThenBy(x => x.Key.Length).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => x.Key)
            .FirstOrDefault() ?? "SP";
        if (substitutions.Add(phoneme))
        {
            Serilog.Log.Warning("{Config} has no phoneme {Phoneme}, using {Substitute}", ConfigPath, phoneme, best);
        }
        return Token(best);
    }

    private readonly HashSet<string> substitutions = [];

    private static int CommonPrefix(string a, string b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n])
        {
            n++;
        }
        return n;
    }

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
