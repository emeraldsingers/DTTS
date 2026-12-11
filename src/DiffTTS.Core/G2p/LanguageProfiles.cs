using OpenUtau.Api;

namespace DiffTTS.Core.G2p;

/// <summary>How one OpenUtau DiffSinger phonemizer turns words into voicebank phonemes: its dsdict file name, language prefix and base G2P.</summary>
/// <param name="BaseG2p">Null for dictionary-only languages (dsdict entries only).</param>
public sealed record LanguageProfile(string Name, string LangCode, string DictionaryName, Func<IG2p>? BaseG2p, string[] BaseVowels, string[] BaseConsonants);

public static partial class LanguageProfiles
{
    /// <summary>dsdict.yaml only, no language prefix (OpenUtau DiffSingerPhonemizer).</summary>
    public static readonly LanguageProfile Generic = new("DiffSingerPhonemizer", "", "dsdict.yaml", null, [], []);

    /// <summary>Japanese and Mandarin use dsdict entries only (kana and pinyin); the text frontends produce the readings.</summary>
    public static readonly LanguageProfile Japanese = new("DiffSingerJapanesePhonemizer", "ja", "dsdict-ja.yaml", null, [], []);
    public static readonly LanguageProfile Chinese = new("DiffSingerChinesePhonemizer", "zh", "dsdict-zh.yaml", null, [], []);

    // Lazy: static field order across partial files is undefined, so Generated may not be initialized yet.
    private static readonly Lazy<LanguageProfile[]> AllProfiles = new(() => [Generic, Japanese, Chinese, .. Generated]);

    public static IReadOnlyList<LanguageProfile> All => AllProfiles.Value;

    /// <summary>Default profile for a language code. English uses the plain ARPAbet phonemizer; ARPA+ is selectable by name.</summary>
    public static LanguageProfile ForLanguage(string langCode)
    {
        if (string.IsNullOrEmpty(langCode))
        {
            return Generic;
        }
        if (langCode == "en")
        {
            return ByName("DiffSingerEnglishPhonemizer");
        }
        return All.FirstOrDefault(p => p.LangCode == langCode)
            ?? throw new NotSupportedException($"No G2P profile for language \"{langCode}\". Supported: {string.Join(", ", All.Select(p => p.LangCode).Where(c => c != "").Distinct())}.");
    }

    public static LanguageProfile ByName(string name) =>
        All.FirstOrDefault(p => p.Name == name) ?? throw new ArgumentException($"Unknown G2P profile {name}.", nameof(name));
}
