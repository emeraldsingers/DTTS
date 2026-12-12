using System.Globalization;
using DiffTTS.Core.Components;
using DiffTTS.Core.Prosody;

/// <summary>difftts deps list | install | verify.</summary>
internal static class DepsCommands
{
    public static int List(ComponentManager manager)
    {
        var rows = manager.InspectAll();
        var idWidth = rows.Max(r => r.Def.Id.Length);
        Console.WriteLine($"{"ID".PadRight(idWidth)}  {"STATE",-14}  {"SIZE",9}  LICENSE");
        foreach (var row in rows)
        {
            var size = row.Def.ApproxBytes > 0 ? "~" + FormatBytes(row.Def.ApproxBytes) : FormatBytes(row.Def.DownloadBytes());
            Console.WriteLine($"{row.Def.Id.PadRight(idWidth)}  {StateText(row),-14}  {size,9}  {row.Def.License.Name}");
            Console.WriteLine($"{"".PadRight(idWidth)}  {row.Def.Title}{(row.Location is null ? "" : "  [" + row.Location + "]")}{(row.Detail is null ? "" : "  (" + row.Detail + ")")}");
        }
        Console.WriteLine($"\nDeps folder: {manager.DepsRoot}. Install with: difftts deps install <id>... [--yes]");
        return 0;
    }

    public static async Task<int> RemoveAsync(ComponentManager manager, IReadOnlyList<string> ids, bool yes, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            Console.Error.WriteLine("Name at least one component. See: difftts deps list");
            return 2;
        }
        var plan = manager.UninstallPlan(ids);
        if (plan.Count == 0)
        {
            Console.WriteLine("Nothing to remove: none of them is installed.");
            return 0;
        }
        Console.WriteLine($"Will remove from {manager.DepsRoot}: {string.Join(", ", plan.Select(d => d.Id))}");
        if (!yes && !Confirm("Remove them? [y/N] "))
        {
            Console.Error.WriteLine("Not confirmed; nothing was removed. Pass --yes to skip this question.");
            return 1;
        }
        foreach (var result in await manager.UninstallAsync(ids, ct))
        {
            Console.WriteLine($"{result.Def.Id}: removed ({result.Location}){(result.SettingsChanged.Count > 0 ? "; settings cleared: " + string.Join(", ", result.SettingsChanged) : "")}");
        }
        return 0;
    }

    public static async Task<int> InstallAsync(ComponentManager manager, IReadOnlyList<string> ids, bool yes, bool force, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            Console.Error.WriteLine("Name at least one component. See: difftts deps list");
            return 2;
        }
        var plan = await manager.PlanAsync(ids, ct);
        var pending = plan.Where(p => p.WillInstall || (force && ids.Contains(p.Def.Id, StringComparer.OrdinalIgnoreCase))).ToList();
        foreach (var item in pending)
        {
            Console.WriteLine($"{item.Def.Id}: {item.Def.Title}");
            Console.WriteLine($"  download: {(item.Exact ? "" : "about ")}{FormatBytes(item.DownloadBytes)} into {Path.Combine(manager.DepsRoot, item.Def.TargetPath)}");
            Console.WriteLine($"  license:  {item.Def.License.Name} ({item.Def.License.Url})");
            if (item.Def.License.Notice is { } notice)
            {
                Console.WriteLine($"  note:     {notice}");
            }
            if (item.Status.State == InstallState.Damaged)
            {
                Console.WriteLine($"  damaged:  {item.Status.Detail}; it will be installed again.");
            }
        }
        if (pending.Count > 0 && !yes && !Confirm($"\nDownload {FormatBytes(pending.Sum(p => p.DownloadBytes))} and install {pending.Count} component(s)? [y/N] "))
        {
            Console.Error.WriteLine("Not confirmed; nothing was downloaded. Pass --yes to skip this question.");
            return 1;
        }

        var progress = new ConsoleProgress();
        try
        {
            foreach (var item in plan)
            {
                var result = await manager.InstallAsync(item.Def.Id, progress, force && ids.Contains(item.Def.Id, StringComparer.OrdinalIgnoreCase), ct);
                progress.Finish();
                Console.WriteLine(result.Outcome == InstallOutcome.Skipped
                    ? $"{item.Def.Id}: already installed ({result.Location})"
                    : $"{item.Def.Id}: installed in {result.Location}");
                if (result.SettingsChanged.Count > 0)
                {
                    Console.WriteLine($"  settings.json: {string.Join(", ", result.SettingsChanged)}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            progress.Finish();
            Console.Error.WriteLine("Cancelled. Run the same command again to resume the download.");
            return 130;
        }
        return 0;
    }

    public static async Task<int> VerifyAsync(ComponentManager manager, IReadOnlyList<string> ids, bool full, CancellationToken ct)
    {
        var targets = ids.Count > 0 ? ids : [.. manager.InspectAll().Where(s => s.State is InstallState.Installed or InstallState.Found or InstallState.Damaged).Select(s => s.Def.Id)];
        var progress = new ConsoleProgress();
        var bad = 0;
        foreach (var id in targets)
        {
            var result = await manager.VerifyAsync(id, full, progress, ct);
            progress.Finish();
            var label = result.Status.State switch
            {
                InstallState.Installed when result.Ok => full ? "ok (files and sha256)" : "ok (files and sizes)",
                InstallState.Found when result.Ok => "ok (found without receipt: only the key files were checked)",
                InstallState.NotInstalled => "not installed",
                InstallState.Unavailable => "not available on this system",
                _ => "DAMAGED",
            };
            Console.WriteLine($"{id}: {label}");
            foreach (var problem in result.Problems.Take(10))
            {
                Console.WriteLine($"  {problem}");
            }
            if (result.Problems.Count > 10)
            {
                Console.WriteLine($"  ... and {result.Problems.Count - 10} more");
            }
            if (result.Status.State == InstallState.Damaged || result.Problems.Count > 0)
            {
                bad++;
            }
        }
        if (targets.Count == 0)
        {
            Console.WriteLine("Nothing installed to verify.");
        }
        return bad == 0 ? 0 : 1;
    }

    private static bool Confirm(string question)
    {
        if (Console.IsInputRedirected)
        {
            return false;
        }
        Console.Write(question);
        return Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes";
    }

    private static string StateText(ComponentStatus s) => s.State switch
    {
        InstallState.Installed => "installed",
        InstallState.Found => "installed (ext)",
        InstallState.Damaged => "DAMAGED",
        InstallState.Unavailable => "n/a on this OS",
        _ => s.Detail is null ? "not installed" : "partial",
    };

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("F1", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("F0", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024.0).ToString("F0", CultureInfo.InvariantCulture) + " KB",
    };

    /// <summary>Repaints one status line on a terminal; prints a line per stage change when output is redirected.</summary>
    private sealed class ConsoleProgress : IProgress<InstallProgress>
    {
        private readonly bool live = !Console.IsErrorRedirected;
        private string? lastKey;
        private bool open;

        public void Report(InstallProgress p)
        {
            if (p.Stage == InstallStage.Done)
            {
                return;
            }
            var amount = p.Total > 0 ? $"{FormatBytes(p.Done)} / {FormatBytes(p.Total)} ({100.0 * p.Done / p.Total:F0}%)" : "";
            var line = $"{p.ComponentId}: {p.Stage.ToString().ToLowerInvariant()} {p.Item} {amount}".TrimEnd();
            if (live)
            {
                Console.Error.Write("\r" + line.PadRight(Math.Min(Console.WindowWidth > 0 ? Console.WindowWidth - 1 : 100, 160))[..Math.Min(line.Length + 4, 160)]);
                open = true;
            }
            else if (lastKey != p.ComponentId + p.Stage)
            {
                Console.Error.WriteLine(line);
            }
            lastKey = p.ComponentId + p.Stage;
        }

        public void Finish()
        {
            if (open)
            {
                Console.Error.WriteLine();
                open = false;
            }
        }
    }
}
