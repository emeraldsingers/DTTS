using Serilog;

namespace DiffTTS.Core.Components;

public sealed record UninstallResult(ComponentDef Def, string Location, IReadOnlyList<string> SettingsChanged);

public sealed partial class ComponentManager
{
    /// <summary>
    /// What removing <paramref name="ids"/> would remove: the installed ones among them and the installed components that need them (the MFA models need the MFA engine), dependents first.
    /// </summary>
    public IReadOnlyList<ComponentDef> UninstallPlan(IEnumerable<string> ids)
    {
        var inspector = Inspector();
        var result = new List<ComponentDef>();
        void Add(ComponentDef def)
        {
            if (result.Contains(def) || !IsPresent(inspector.Inspect(def)))
            {
                return;
            }
            foreach (var dependent in Manifest.Components.Where(c => c.Requires.Contains(def.Id, StringComparer.OrdinalIgnoreCase)))
            {
                Add(dependent);
            }
            result.Add(def);
        }
        foreach (var id in ids)
        {
            Add(Manifest.Get(id));
        }
        return result;
    }

    /// <summary>
    /// Removes components from disk and takes their paths out of settings.json. Only folders under the deps root are touched; a component found elsewhere
    /// (installed by hand) is refused, because those files are not ours. A folder shared with another installed component (the MFA models inside the MFA folder) keeps that component's files.
    /// </summary>
    public async Task<IReadOnlyList<UninstallResult>> UninstallAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var plan = UninstallPlan(ids);
        var removing = plan.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<UninstallResult>();
        await gate.WaitAsync(ct);
        try
        {
            foreach (var def in plan)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(await Task.Run(() => UninstallOne(def, removing), ct));
            }
        }
        finally
        {
            gate.Release();
        }
        return results;
    }

    private UninstallResult UninstallOne(ComponentDef def, HashSet<string> removing)
    {
        var inspector = Inspector();
        var status = inspector.Inspect(def);
        var target = inspector.TargetDir(def);
        var location = status.Location ?? target;
        if (!IsInside(DepsRoot, location) || !IsInside(DepsRoot, target))
        {
            throw new InvalidOperationException($"{def.Title} is at {location}, outside {DepsRoot}. It was not installed by DiffTTS, remove it by hand.");
        }
        var shared = Manifest.Components.Any(c => !c.Id.Equals(def.Id, StringComparison.OrdinalIgnoreCase) && !removing.Contains(c.Id)
            && c.TargetPath.Replace('\\', '/').TrimEnd('/') == def.TargetPath.Replace('\\', '/').TrimEnd('/') && IsPresent(inspector.Inspect(c)));
        var receipt = InstallReceipt.Read(DepsRoot, def.Id);
        if (shared)
        {
            if (receipt is null)
            {
                throw new InvalidOperationException($"{def.Title} shares its folder with another component and has no install record, remove it by hand.");
            }
            foreach (var file in receipt.Files)
            {
                var path = Path.GetFullPath(Path.Combine(target, file.Path));
                if (IsInside(target, path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            PruneEmptyFolders(target);
        }
        else if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
        if (receipt is not null)
        {
            InstallReceipt.Delete(DepsRoot, def.Id);
        }
        PruneEmptyParents(target);

        // A setting stays when another component still installed points at the same path (the Piper voices share one folder entry).
        var keep = Manifest.Components.Where(c => !c.Id.Equals(def.Id, StringComparison.OrdinalIgnoreCase) && !removing.Contains(c.Id) && IsPresent(inspector.Inspect(c)))
            .SelectMany(c => c.Settings.Select(s => (Def: c, Binding: s)))
            .Select(x => (x.Binding.Field, x.Binding.Key, Full: Path.GetFullPath(Path.Combine(inspector.TargetDir(x.Def), x.Binding.Path)).TrimEnd('/', '\\')))
            .ToList();
        var bindings = def.Settings.Where(b =>
        {
            var full = Path.GetFullPath(Path.Combine(target, b.Path)).TrimEnd('/', '\\');
            return !keep.Any(k => k.Field == b.Field && k.Key == b.Key && string.Equals(k.Full, full, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        });
        var changed = new SettingsFile(home).Remove(target, bindings);
        Log.Information("Removed {Component} from {Location}", def.Id, location);
        return new UninstallResult(def, location, changed);
    }

    private static bool IsPresent(ComponentStatus status) => status.State is InstallState.Installed or InstallState.Found or InstallState.Damaged;

    private static bool IsInside(string root, string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('/', '\\');
        var prefix = Path.GetFullPath(root).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void PruneEmptyFolders(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
            }
        }
    }

    /// <summary>Removes the empty folders above a removed target, up to the deps root (voicevox/engine/ after the last engine is gone).</summary>
    private void PruneEmptyParents(string target)
    {
        var dir = Path.GetDirectoryName(target.TrimEnd('/', '\\'));
        while (dir is not null && IsInside(DepsRoot, dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
            dir = Path.GetDirectoryName(dir);
        }
    }
}
