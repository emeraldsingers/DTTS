using DiffTTS.Core.Prosody;

namespace DiffTTS.Core.Components;

public enum InstallState
{
    NotInstalled,
    /// <summary>Installed by DiffTTS; the files of its receipt are there.</summary>
    Installed,
    /// <summary>Found without a receipt (installed by hand or by an older setup): all marker files exist.</summary>
    Found,
    /// <summary>The receipt lists files that are missing or have another size.</summary>
    Damaged,
    /// <summary>Not offered for this operating system.</summary>
    Unavailable,
}

public sealed record ComponentStatus(ComponentDef Def, InstallState State, string? Location = null, string? Detail = null)
{
    public bool IsInstalled => State is InstallState.Installed or InstallState.Found;
}

/// <summary>Finds out whether a component is on disk: at its own folder under the deps root, or where settings.json already points.</summary>
public sealed class ComponentInspector(ComponentManifest manifest, string depsRoot, ToolPaths tools)
{
    public ComponentStatus Inspect(ComponentDef def)
    {
        if (!def.AvailableHere())
        {
            return new ComponentStatus(def, InstallState.Unavailable, Detail: $"for {string.Join(", ", def.Platforms)} only");
        }
        var target = TargetDir(def);
        if (InstallReceipt.Read(depsRoot, def.Id) is { } receipt)
        {
            var problems = Check(receipt, target, def);
            return problems.Count == 0
                ? new ComponentStatus(def, InstallState.Installed, target)
                : new ComponentStatus(def, InstallState.Damaged, target, $"{problems.Count} problem(s): {problems[0]}");
        }
        foreach (var candidate in Candidates(def, target))
        {
            if (def.Markers.Count > 0 && def.Markers.All(m => Exists(candidate, m)))
            {
                return new ComponentStatus(def, InstallState.Found, candidate);
            }
        }
        return new ComponentStatus(def, InstallState.NotInstalled, null, PartialNote(def, target));
    }

    public string TargetDir(ComponentDef def) => Path.GetFullPath(Path.Combine(depsRoot, def.TargetPath));

    /// <summary>Problems of an installed component: missing files, other sizes than recorded and missing markers.</summary>
    public static List<string> Check(InstallReceipt receipt, string target, ComponentDef def)
    {
        var problems = new List<string>();
        foreach (var file in receipt.Files)
        {
            var path = Path.Combine(target, file.Path);
            if (!File.Exists(path))
            {
                problems.Add($"missing {file.Path}");
            }
            else if (new FileInfo(path).Length != file.Size)
            {
                problems.Add($"{file.Path} has another size than recorded");
            }
        }
        problems.AddRange(def.Markers.Where(m => !Exists(target, m)).Select(m => $"missing {m}"));
        return problems;
    }

    internal static bool Exists(string dir, string relative)
    {
        var path = Path.Combine(dir, relative);
        return File.Exists(path) || Directory.Exists(path);
    }

    private string? PartialNote(ComponentDef def, string target)
    {
        var downloads = Path.Combine(depsRoot, ".downloads", def.Id);
        var partial = Directory.Exists(downloads) && Directory.EnumerateFiles(downloads).Any();
        partial |= Directory.Exists(target) && Directory.EnumerateFiles(target, "*.part", SearchOption.AllDirectories).Any();
        return partial ? "partial download, will resume" : null;
    }

    /// <summary>Folders that may hold the component: its own target, and folders implied by the settings it fills.</summary>
    private IEnumerable<string> Candidates(ComponentDef def, string target)
    {
        yield return target;
        var leaf = Path.GetFileName(def.TargetPath.TrimEnd('/', '\\'));
        foreach (var binding in def.Settings)
        {
            if (binding.Mode == BindingMode.Add)
            {
                foreach (var root in ListSetting(binding.Field))
                {
                    yield return Path.Combine(root, leaf);
                }
                continue;
            }
            // Siblings that fill the same field (the VOICEVOX builds) must be told apart by folder name.
            var shared = manifest.Components.Any(c => c.Id != def.Id && c.Settings.Any(s => s.Field == binding.Field && s.Key == binding.Key && s.Mode == BindingMode.Set));
            if (SettingValue(binding) is { } value && Up(value, binding.Path) is { } dir && (!shared || Path.GetFileName(dir) == leaf))
            {
                yield return dir;
            }
        }
    }

    /// <summary>The folder a settings value points into, given the path the component stores relative to its folder.</summary>
    private static string? Up(string value, string relative)
    {
        var path = value;
        foreach (var _ in relative == "." ? [] : relative.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.GetDirectoryName(path.TrimEnd('/', '\\'));
            if (path is null)
            {
                return null;
            }
        }
        return path;
    }

    private string? SettingValue(SettingBinding b) => (b.Field, b.Key) switch
    {
        ("rmvpe", null) => tools.Rmvpe,
        ("sileroEnv", null) => tools.SileroEnv,
        ("voicevoxEngine", null) => tools.VoicevoxEngine,
        ("mfaEnv", null) => tools.MfaEnv,
        ("mfaRoot", null) => tools.MfaRoot,
        ("mfaAcoustic", { } key) => tools.MfaAcoustic.GetValueOrDefault(key),
        _ => null,
    };

    private List<string> ListSetting(string field) => field == "ttsModels" ? tools.TtsModels : [];
}
