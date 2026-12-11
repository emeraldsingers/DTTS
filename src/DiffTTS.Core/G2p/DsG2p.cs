using DiffTTS.Core.Util;
using OpenUtau.Api;

namespace DiffTTS.Core.G2p;

/// <summary>Result of converting one word: the phonemes the voice supports, and the ones dropped.</summary>
public sealed record WordPhonemes(string[] Phonemes, string[] Rejected, bool FromG2p);

/// <summary>
/// Word to voicebank phonemes through the voice's dsdict and OpenUtau's base G2P.
/// Ported from OpenUtau DiffSingerG2pPhonemizer.LoadG2p and DiffSingerBasePhonemizer.GetSymbols/ValidatePhoneme.
/// </summary>
public sealed class DsG2p
{
    private readonly G2pFallbacks g2p;
    private readonly Func<string, bool> isSupported;
    private readonly Dictionary<string, string> overrides;

    /// <param name="dictionaryDir">Folder with dsdict*.yaml (OpenUtau reads it from the dsdur folder).</param>
    /// <param name="isSupported">Whether a symbol is in the phoneme table of the model that consumes the phonemes.</param>
    public DsG2p(string dictionaryDir, LanguageProfile profile, Func<string, bool> isSupported, bool useLangId)
    {
        Profile = profile;
        this.isSupported = isSupported;
        g2p = Load(dictionaryDir, profile, isSupported, useLangId, out var path);
        DictionaryPath = path;
        overrides = LoadOverrides(profile.LangCode);
    }

    /// <summary>Folder with per-language word overrides (&lt;lang&gt;.tsv: word, tab, phonemes). Defaults to data/g2p-overrides next to the executable.</summary>
    public static string OverridesDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "data", "g2p-overrides");

    public LanguageProfile Profile { get; }
    public string DictionaryPath { get; }

    public bool IsVowel(string symbol) => g2p.IsVowel(symbol);
    public bool IsGlide(string symbol) => g2p.IsGlide(symbol);
    public bool IsValidSymbol(string symbol) => g2p.IsValidSymbol(symbol);

    /// <summary>Phonemes for a word: G2P query (lower case, then as written), else the word read as a space-separated phonetic hint.</summary>
    public WordPhonemes Word(string word)
    {
        if (overrides.TryGetValue(word.ToLowerInvariant(), out var forced))
        {
            return Hint(forced) with { FromG2p = true };
        }
        // Lower case first: a capitalized word ("This") misses the dictionary and would go straight to the prediction model.
        var result = g2p.Query(word.ToLowerInvariant()) ?? g2p.Query(word);
        if (result is not null)
        {
            var supported = result.Where(isSupported).ToArray();
            return new WordPhonemes(supported, [.. result.Where(s => !isSupported(s))], true);
        }
        var hint = Hint(word);
        return hint with { FromG2p = false };
    }

    /// <summary>Space-separated phonemes typed by the user; a missing language prefix is added when that makes the symbol valid.</summary>
    public WordPhonemes Hint(string hint)
    {
        var parts = hint.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var accepted = new List<string>();
        var rejected = new List<string>();
        foreach (var part in parts)
        {
            var valid = Validate(part);
            if (valid.Length > 0)
            {
                accepted.Add(valid);
            }
            else
            {
                rejected.Add(part);
            }
        }
        return new WordPhonemes([.. accepted], [.. rejected], false);
    }

    private static Dictionary<string, string> LoadOverrides(string lang)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = Path.Combine(OverridesDirectory, lang + ".tsv");
        if (lang.Length == 0 || !File.Exists(path))
        {
            return result;
        }
        foreach (var line in File.ReadAllLines(path))
        {
            var parts = line.Split('\t');
            if (line.Length > 0 && line[0] != '#' && parts.Length == 2)
            {
                result[parts[0].Trim().ToLowerInvariant()] = parts[1].Trim();
            }
        }
        return result;
    }

    private string Validate(string phoneme)
    {
        if (g2p.IsValidSymbol(phoneme) && isSupported(phoneme))
        {
            return phoneme;
        }
        if (Profile.LangCode.Length > 0)
        {
            var prefixed = Profile.LangCode + "/" + phoneme;
            if (g2p.IsValidSymbol(prefixed) && isSupported(prefixed))
            {
                return prefixed;
            }
        }
        return "";
    }

    private static G2pFallbacks Load(string dir, LanguageProfile profile, Func<string, bool> isSupported, bool useLangId, out string dictionaryPath)
    {
        var builder = G2pDictionary.NewBuilder();
        var replacements = new Dictionary<string, string>();
        var phonemeSymbols = new Dictionary<string, bool>();
        string? found = null;
        foreach (var name in new[] { profile.DictionaryName, "dsdict.yaml" })
        {
            var path = PathResolver.Resolve(dir, name);
            if (path is null || !File.Exists(path))
            {
                continue;
            }
            var data = Yaml.Deserializer.Deserialize<DsDictionaryData>(File.ReadAllText(path));
            builder.Load(data);
            foreach (var r in data.Replacements ?? [])
            {
                replacements[r.From] = r.To;
            }
            foreach (var symbol in data.symbols ?? [])
            {
                phonemeSymbols[symbol.symbol.Trim()] = true;
            }
            found = path;
            break;
        }
        dictionaryPath = found ?? throw new FileNotFoundException($"No dictionary found in {dir}. Tried {profile.DictionaryName} and dsdict.yaml.");
        builder.AddSymbol("SP", true);
        builder.AddSymbol("AP", true);
        var g2ps = new List<IG2p> { builder.Build() };
        if (profile.BaseG2p is null)
        {
            return new G2pFallbacks([.. g2ps]);
        }
        var baseG2p = profile.BaseG2p();
        foreach (var v in profile.BaseVowels)
        {
            phonemeSymbols[v] = true;
        }
        foreach (var c in profile.BaseConsonants)
        {
            phonemeSymbols[c] = false;
        }
        if (profile.LangCode.Length > 0)
        {
            // Base G2P phonemes map to "<lang>/<phoneme>" by default when the voice has them.
            foreach (var ph in profile.BaseVowels.Concat(profile.BaseConsonants))
            {
                if (replacements.ContainsKey(ph))
                {
                    continue;
                }
                var prefixed = profile.LangCode + "/" + ph;
                replacements[ph] = isSupported(prefixed) ? prefixed : isSupported(ph) ? ph : useLangId ? prefixed : ph;
            }
        }
        foreach (var (from, to) in replacements)
        {
            if (baseG2p.IsValidSymbol(to))
            {
                phonemeSymbols[from] = baseG2p.IsVowel(to);
            }
        }
        g2ps.Add(new G2pRemapper(baseG2p, phonemeSymbols, replacements));
        return new G2pFallbacks([.. g2ps]);
    }
}

/// <summary>dsdict yaml with OpenUtau's DiffSinger "replacements" section.</summary>
internal sealed class DsDictionaryData : G2pDictionaryData
{
    public List<DsReplacement>? Replacements { get; set; }
}

internal sealed class DsReplacement
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}
