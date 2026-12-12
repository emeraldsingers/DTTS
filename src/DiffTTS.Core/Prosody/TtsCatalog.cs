using System.Text.Json;
using DiffTTS.Core.Synthesis;

namespace DiffTTS.Core.Prosody;

/// <summary>A TTS voice the user can pick as a prosody source, with the languages it speaks (empty means every language).</summary>
public sealed record TtsCatalogEntry(string Label, TtsVoice Voice, IReadOnlyList<string> Languages)
{
    public bool Speaks(string lang) => Languages.Count == 0 || Languages.Contains(lang);
}

/// <summary>TTS voices found in model folders: Piper (vits-piper-*), Kokoro (kokoro-*), Silero v5 CIS base (silero-*/v5_cis_base_nostress.pt), Supertonic 3 (onnx/ and voice_styles/) and Qwen3-TTS exports (embeddings/speaker_ids.json).</summary>
public static class TtsCatalog
{
    /// <summary>Qwen3-TTS reads these languages (ISO codes) with every voice.</summary>
    public static readonly IReadOnlyList<string> QwenLanguages = ["zh", "en", "ja", "ko", "de", "fr", "ru", "pt", "es", "it"];

    /// <summary>Supertonic 3 languages (the model also lists "na" for no language).</summary>
    public static readonly IReadOnlyList<string> SupertonicLanguages =
    [
        "en", "ko", "ja", "ar", "bg", "cs", "da", "de", "el", "es", "et", "fi", "fr", "hi", "hr", "hu", "id", "it", "lt", "lv", "nl", "pl", "pt", "ro", "ru", "sk", "sl", "sv", "tr", "uk", "vi",
    ];

    /// <summary>Russian speakers of the Silero v5 CIS base model (read from its package).</summary>
    public static readonly IReadOnlyList<string> SileroRussianVoices =
    [
        "ru_aigul", "ru_albina", "ru_alexandr", "ru_alfia", "ru_alfia2", "ru_bogdan", "ru_dmitriy", "ru_eduard", "ru_ekaterina", "ru_gamat", "ru_igor",
        "ru_karina", "ru_kejilgan", "ru_kermen", "ru_marat", "ru_miyau", "ru_nurgul", "ru_oksana", "ru_onaoy", "ru_ramilia", "ru_roman",
        "ru_safarhuja", "ru_saida", "ru_sibday", "ru_vika", "ru_zara", "ru_zhadyra", "ru_zhazira", "ru_zinaida",
    ];

    public const string SileroEngine = "silero";
    public const string SileroModelFile = "v5_cis_base_nostress.pt";

    /// <summary>Voices in every model folder directly under each of <paramref name="roots"/>; missing roots are skipped.</summary>
    public static IReadOnlyList<TtsCatalogEntry> Scan(IEnumerable<string> roots)
    {
        var entries = new List<TtsCatalogEntry>();
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var dir in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
            {
                entries.AddRange(Read(dir));
            }
        }
        return entries;
    }

    /// <summary>Voices of one model folder; nothing for folders that are not a known TTS model.</summary>
    public static IEnumerable<TtsCatalogEntry> Read(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd('/', '\\'));
        var speakers = Path.Combine(dir, "embeddings", "speaker_ids.json");
        if (File.Exists(speakers))
        {
            var ids = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(speakers)) ?? [];
            foreach (var voice in ids.Keys.Order(StringComparer.Ordinal))
            {
                yield return new TtsCatalogEntry($"Qwen3 {name} / {voice}", new TtsVoice { Engine = ProsodyServices.QwenEngine, Model = dir, Voice = voice }, QwenLanguages);
            }
        }
        else if (File.Exists(Path.Combine(dir, "onnx", "duration_predictor.onnx")) && File.Exists(Path.Combine(dir, "onnx", "vector_estimator.onnx")) && Directory.Exists(Path.Combine(dir, "voice_styles")))
        {
            foreach (var style in Directory.GetFiles(Path.Combine(dir, "voice_styles"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal))
            {
                yield return new TtsCatalogEntry($"Supertonic 3 / {style}", new TtsVoice { Engine = ProsodyServices.SupertonicEngine, Model = dir, Voice = style }, SupertonicLanguages);
            }
        }
        else if (name.StartsWith("silero-", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(dir, SileroModelFile)))
        {
            foreach (var voice in SileroRussianVoices)
            {
                yield return new TtsCatalogEntry($"Silero v5 / {voice}", new TtsVoice { Engine = SileroEngine, Model = Path.Combine(dir, SileroModelFile), Voice = voice }, ["ru"]);
            }
        }
        else if (name.StartsWith("vits-piper-", StringComparison.OrdinalIgnoreCase) && PiperLanguage(name) is { } lang)
        {
            yield return new TtsCatalogEntry($"Piper {name["vits-piper-".Length..]}", new TtsVoice { Engine = "sherpa-vits", Model = dir }, [lang]);
        }
    }

    /// <summary>Language of a Piper voice folder such as vits-piper-ru_RU-denis-medium.</summary>
    public static string? PiperLanguage(string folderName)
    {
        var parts = folderName.Split('-');
        return parts.Length > 2 && parts[2].Length >= 2 && parts[2].Contains('_', StringComparison.Ordinal) ? parts[2][..parts[2].IndexOf('_', StringComparison.Ordinal)].ToLowerInvariant() : null;
    }

    /// <summary>First voice that speaks <paramref name="lang"/>, preferring <paramref name="preferred"/>.</summary>
    public static TtsCatalogEntry? For(IEnumerable<TtsCatalogEntry> entries, string lang, TtsVoice? preferred = null)
    {
        var list = entries.ToList();
        return list.FirstOrDefault(e => e.Voice == preferred && e.Speaks(lang)) ?? list.FirstOrDefault(e => e.Speaks(lang) && e.Languages.Count > 0 && e.Voice.Engine == preferred?.Engine)
            ?? list.FirstOrDefault(e => e.Speaks(lang) && e.Languages.Count == 1) ?? list.FirstOrDefault(e => e.Speaks(lang));
    }
}
