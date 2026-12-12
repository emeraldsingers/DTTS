using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.G2p;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.Voices;

public enum IssueSeverity
{
    Warning,
    Error,
}

public sealed record VoiceIssue(IssueSeverity Severity, string Message)
{
    public override string ToString() => $"{(Severity == IssueSeverity.Error ? "error" : "warning")}: {Message}";
}

/// <summary>Checks that the models of a preset can work together, without creating ONNX sessions.</summary>
public static class VoiceValidator
{
    public static IReadOnlyList<VoiceIssue> Validate(VoicePreset preset, string? dependencyDir = null, string? fallbackVocoder = null)
    {
        var issues = new List<VoiceIssue>();
        void Error(string m) => issues.Add(new VoiceIssue(IssueSeverity.Error, m));
        void Warn(string m) => issues.Add(new VoiceIssue(IssueSeverity.Warning, m));

        var models = new List<(ModelRole Role, DsModelFiles Files)>();
        foreach (var (role, path) in new[] { (ModelRole.Acoustic, preset.Models.Acoustic), (ModelRole.Variance, preset.Models.Variance), (ModelRole.Pitch, preset.Models.Pitch), (ModelRole.Dur, preset.Models.Dur) })
        {
            if (path is null)
            {
                continue;
            }
            try
            {
                models.Add((role, DsModelFiles.Load(path)));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or YamlDotNet.Core.YamlException or System.Text.Json.JsonException)
            {
                Error($"{role} model {path}: {e.Message}");
            }
        }
        var acoustic = models.FirstOrDefault(m => m.Role == ModelRole.Acoustic).Files;
        if (acoustic is null)
        {
            return issues;
        }

        CheckFiles(models, Error);
        CheckFrameGrid(models, acoustic, Error);
        CheckVocoder(preset, acoustic, dependencyDir, fallbackVocoder, Error);
        CheckVarianceChannels(models, acoustic, Error);
        if (!models.Any(m => m.Role == ModelRole.Dur))
        {
            Warn("No duration model: rhythm can only come from a TTS source.");
        }
        CheckLanguage(preset, models, Error);
        CheckPhonemes(preset, models, Error, Warn);
        CheckSpeakers(preset, models, Error, Warn);
        return issues;
    }

    private static void CheckFiles(List<(ModelRole Role, DsModelFiles Files)> models, Action<string> error)
    {
        foreach (var (role, files) in models)
        {
            var c = files.Config;
            var needed = role switch
            {
                ModelRole.Acoustic => new[] { ("acoustic", c.Acoustic) },
                ModelRole.Variance => [("linguistic", c.Linguistic), ("variance", c.Variance)],
                ModelRole.Pitch => [("linguistic", c.Linguistic), ("pitch", c.Pitch)],
                ModelRole.Dur => [("linguistic", c.Linguistic), ("dur", c.Dur)],
                _ => [],
            };
            foreach (var (key, value) in needed)
            {
                if (string.IsNullOrEmpty(value) || PathResolver.Resolve(files.Directory, value) is null)
                {
                    error($"{role} model {files.ConfigPath}: \"{key}\" file {value ?? "(not set)"} not found.");
                }
            }
            if (role == ModelRole.Dur && !c.PredictDur)
            {
                error($"{files.ConfigPath} is used as duration model but has predict_dur: false.");
            }
        }
    }

    private static void CheckFrameGrid(List<(ModelRole Role, DsModelFiles Files)> models, DsModelFiles acoustic, Action<string> error)
    {
        foreach (var (role, files) in models.Where(m => m.Role != ModelRole.Acoustic))
        {
            if (files.Config.HopSize != acoustic.Config.HopSize || files.Config.SampleRate != acoustic.Config.SampleRate)
            {
                error($"{role} model uses hop_size {files.Config.HopSize} at {files.Config.SampleRate} Hz, acoustic uses {acoustic.Config.HopSize} at {acoustic.Config.SampleRate} Hz; different frame grids are not supported.");
            }
        }
    }

    private static void CheckVocoder(VoicePreset preset, DsModelFiles acoustic, string? dependencyDir, string? fallbackVocoder, Action<string> error)
    {
        var path = preset.Models.Vocoder ?? DsVocoder.Locate(acoustic, dependencyDir, fallbackVocoder);
        if (path is null || !File.Exists(path))
        {
            error($"No vocoder: set one in the preset (acoustic dsconfig names \"{acoustic.Config.Vocoder}\").");
            return;
        }
        var config = DsVocoder.LoadConfig(path);
        foreach (var problem in DsVocoder.Incompatibilities(config, acoustic.Config))
        {
            error($"Vocoder {path}: {problem}");
        }
        if (PathResolver.Resolve(Path.GetDirectoryName(path)!, config.Model) is null)
        {
            error($"Vocoder model {config.Model} not found next to {path}.");
        }
    }

    private static void CheckVarianceChannels(List<(ModelRole Role, DsModelFiles Files)> models, DsModelFiles acoustic, Action<string> error)
    {
        var c = acoustic.Config;
        var needed = new List<string>();
        if (c.UseEnergyEmbed) { needed.Add("energy"); }
        if (c.UseBreathinessEmbed) { needed.Add("breathiness"); }
        if (c.UseVoicingEmbed) { needed.Add("voicing"); }
        if (c.UseTensionEmbed) { needed.Add("tension"); }
        var variance = models.FirstOrDefault(m => m.Role == ModelRole.Variance).Files?.Config;
        var predicted = new List<string>();
        if (variance is not null)
        {
            if (variance.PredictEnergy) { predicted.Add("energy"); }
            if (variance.PredictBreathiness) { predicted.Add("breathiness"); }
            if (variance.PredictVoicing) { predicted.Add("voicing"); }
            if (variance.PredictTension) { predicted.Add("tension"); }
        }
        var missing = needed.Except(predicted).ToList();
        if (missing.Count > 0)
        {
            error($"Acoustic model needs [{string.Join(", ", missing)}] but {(variance is null ? "the preset has no variance model" : "the variance model does not predict them")}.");
        }
    }

    private static void CheckLanguage(VoicePreset preset, List<(ModelRole Role, DsModelFiles Files)> models, Action<string> error)
    {
        foreach (var (role, files) in models.Where(m => m.Files.Config.UseLangId))
        {
            if (!files.Languages.ContainsKey(preset.Language))
            {
                error($"{role} model does not know language \"{preset.Language}\" (has {string.Join(", ", files.Languages.Keys)}).");
            }
        }
    }

    private static void CheckPhonemes(VoicePreset preset, List<(ModelRole Role, DsModelFiles Files)> models, Action<string> error, Action<string> warn)
    {
        LanguageProfile profile;
        try
        {
            profile = preset.G2pProfile is null ? LanguageProfiles.ForLanguage(preset.Language) : LanguageProfiles.ByName(preset.G2pProfile);
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException)
        {
            error(e.Message);
            return;
        }
        var dictModel = models.FirstOrDefault(m => m.Role == ModelRole.Dur).Files ?? models[0].Files;
        var dir = preset.Models.DictionaryDir ?? dictModel.Directory;
        var dictPath = new[] { profile.DictionaryName, "dsdict.yaml" }.Select(n => PathResolver.Resolve(dir, n)).FirstOrDefault(p => p is not null && File.Exists(p));
        if (dictPath is null)
        {
            error($"No {profile.DictionaryName} or dsdict.yaml in {dir}.");
            return;
        }
        var dict = Yaml.Deserializer.Deserialize<DsDictionaryData>(File.ReadAllText(dictPath));
        // Symbols this language can produce: its own prefixed symbols, unprefixed ones and replacement targets.
        var prefix = profile.LangCode.Length > 0 ? profile.LangCode + "/" : null;
        bool OwnLanguage(string s) => !s.Contains('/', StringComparison.Ordinal) || (prefix is not null && s.StartsWith(prefix, StringComparison.Ordinal));
        var symbols = (dict.symbols ?? []).Select(s => s.symbol.Trim())
            .Concat((dict.Replacements ?? []).Select(r => r.To))
            .Where(OwnLanguage)
            .ToHashSet();
        foreach (var (role, files) in models)
        {
            var missing = symbols.Where(s => !files.HasPhoneme(s)).Order(StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
            {
                var effect = role == ModelRole.Pitch ? "the closest phoneme is used for pitch prediction" : "words using them lose those sounds";
                warn($"{role} model lacks {missing.Count} phoneme(s) of {Path.GetFileName(dictPath)}; {effect}: {string.Join(" ", missing.Take(20))}{(missing.Count > 20 ? " ..." : "")}");
            }
        }
    }

    private static void CheckSpeakers(VoicePreset preset, List<(ModelRole Role, DsModelFiles Files)> models, Action<string> error, Action<string> warn)
    {
        foreach (var (role, files) in models)
        {
            var table = files.Speakers;
            var name = preset.Speakers.For(role);
            if (table is null)
            {
                continue;
            }
            if (name is null)
            {
                warn($"{role} model has speakers [{string.Join(", ", table.Names)}] but the preset names none; the first is used.");
            }
            else if (table.IndexOf(name) < 0)
            {
                var message = $"{role} model has no speaker \"{name}\" (has {string.Join(", ", table.Names)}).";
                if (role == ModelRole.Acoustic)
                {
                    error(message);
                }
                else if (role != ModelRole.Dur)
                {
                    warn(message + " The first speaker is used.");
                }
            }
        }
    }
}
