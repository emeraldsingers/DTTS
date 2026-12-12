using System.Diagnostics;
using DiffTTS.Core.Prosody;
using Serilog;

namespace DiffTTS.Core.Components;

public enum InstallStage
{
    /// <summary>Asking the source for the file list.</summary>
    Resolving,
    Downloading,
    /// <summary>Hashing a partial or finished download.</summary>
    Verifying,
    Extracting,
    /// <summary>Running micromamba; <see cref="InstallProgress.Item"/> is its latest output line.</summary>
    Installing,
    Done,
}

/// <summary>Progress of one component. Done and Total are bytes (downloaded, hashed or read from the archive); both are 0 when unknown.</summary>
public sealed record InstallProgress(string ComponentId, InstallStage Stage, string? Item, long Done, long Total);

public enum InstallOutcome
{
    Installed,
    /// <summary>Already installed and intact; nothing downloaded.</summary>
    Skipped,
}

public sealed record InstallResult(ComponentDef Def, InstallOutcome Outcome, string Location, IReadOnlyList<string> SettingsChanged);

/// <summary>What installing a component would do. <see cref="DownloadBytes"/> is exact when <see cref="Exact"/>, otherwise the manifest's estimate.</summary>
public sealed record PlannedComponent(ComponentDef Def, ComponentStatus Status, long DownloadBytes, bool Exact, bool WillInstall);

public sealed record VerifyResult(ComponentDef Def, ComponentStatus Status, IReadOnlyList<string> Problems, bool Hashed)
{
    public bool Ok => Status.IsInstalled && Problems.Count == 0;
}

/// <summary>
/// Installs the components of the manifest under the deps root (default "&lt;home&gt;/deps"), checks them and fills settings.json.
/// One installation runs at a time. Reports progress through <see cref="IProgress{T}"/> and stops on cancellation; a cancelled download resumes next time.
/// </summary>
public sealed partial class ComponentManager : IDisposable
{
    private const long MinimumFreeBytes = 256L << 20;

    private readonly string home;
    private readonly HttpClient http;
    private readonly bool ownsHttp;
    private readonly FileDownloader downloader;
    private readonly HuggingFaceTree huggingFace;
    private readonly SemaphoreSlim gate = new(1, 1);

    public ComponentManager(string home, ComponentManifest? manifest = null, HttpClient? http = null, string? depsRoot = null, string huggingFaceUrl = "https://huggingface.co")
    {
        this.home = Path.GetFullPath(home);
        Manifest = manifest ?? ComponentManifest.Load();
        ownsHttp = http is null;
        this.http = http ?? FileDownloader.CreateClient();
        DepsRoot = Path.GetFullPath(depsRoot ?? Path.Combine(this.home, "deps"));
        downloader = new FileDownloader(this.http);
        huggingFace = new HuggingFaceTree(this.http, huggingFaceUrl);
    }

    public ComponentManifest Manifest { get; }

    public void Dispose()
    {
        gate.Dispose();
        if (ownsHttp)
        {
            http.Dispose();
        }
    }

    public string DepsRoot { get; }

    /// <summary>Manager for DIFFTTS_HOME (or the executable folder).</summary>
    public static ComponentManager Default() => new(ToolPaths.Home);

    private ComponentInspector Inspector() => new(Manifest, DepsRoot, ToolPaths.Load(home));

    public ComponentStatus Inspect(string id) => Inspector().Inspect(Manifest.Get(id));

    /// <summary>State of every component, cheap and offline. Components of other operating systems come last as Unavailable.</summary>
    public IReadOnlyList<ComponentStatus> InspectAll()
    {
        var inspector = Inspector();
        return [.. Manifest.Components.Select(inspector.Inspect).OrderBy(s => s.State == InstallState.Unavailable)];
    }

    /// <summary>Components in the order they have to be installed: the requirements of each id first. Installed ones are included.</summary>
    public IReadOnlyList<ComponentDef> Expand(IEnumerable<string> ids)
    {
        var result = new List<ComponentDef>();
        void Add(ComponentDef def)
        {
            if (result.Contains(def))
            {
                return;
            }
            foreach (var required in def.Requires)
            {
                Add(Manifest.Get(required));
            }
            result.Add(def);
        }
        foreach (var id in ids)
        {
            Add(Manifest.Get(id));
        }
        return result;
    }

    /// <summary>What installing <paramref name="ids"/> (with their requirements) would download. Asks Hugging Face for exact sizes; falls back to the manifest estimate when it cannot be reached.</summary>
    public async Task<IReadOnlyList<PlannedComponent>> PlanAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var inspector = Inspector();
        var plan = new List<PlannedComponent>();
        foreach (var def in Expand(ids))
        {
            var status = inspector.Inspect(def);
            var will = status.State is InstallState.NotInstalled or InstallState.Damaged;
            if (status.State == InstallState.Unavailable)
            {
                throw new NotSupportedException($"{def.Id} is not available on this system ({status.Detail}).");
            }
            var bytes = def.DownloadBytes();
            var exact = def.Steps.All(s => s.Type != StepType.HuggingFace);
            if (will && !exact)
            {
                try
                {
                    bytes = (await ResolveAsync(def, ct)).Sum(r => r.Files.Sum(f => f.Size)) + def.StepsHere().Where(s => s.Type != StepType.HuggingFace).Sum(s => s.Files.Sum(f => f.Size));
                    exact = true;
                }
                catch (HttpRequestException e)
                {
                    Log.Warning("Could not list {Component}: {Message}; showing the estimated size.", def.Id, e.Message);
                }
            }
            plan.Add(new PlannedComponent(def, status, bytes, exact, will));
        }
        return plan;
    }

    /// <summary>
    /// Installs a component and the components it requires. Does nothing for one that is already installed and intact (it only makes sure settings.json points at it).
    /// <paramref name="force"/> reinstalls into the component's own folder even if it exists.
    /// </summary>
    public async Task<InstallResult> InstallAsync(string id, IProgress<InstallProgress>? progress = null, bool force = false, CancellationToken ct = default)
    {
        var def = Manifest.Get(id);
        foreach (var required in def.Requires)
        {
            if (!Inspect(required).IsInstalled)
            {
                await InstallAsync(required, progress, false, ct);
            }
        }
        await gate.WaitAsync(ct);
        try
        {
            return await InstallCoreAsync(def, new Reporter(def.Id, progress), force, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Checks an installed component: files of its receipt exist with the recorded size, and with <paramref name="deep"/> also their sha256.</summary>
    public async Task<VerifyResult> VerifyAsync(string id, bool deep = false, IProgress<InstallProgress>? progress = null, CancellationToken ct = default)
    {
        var def = Manifest.Get(id);
        var inspector = Inspector();
        var status = inspector.Inspect(def);
        if (!status.IsInstalled && status.State != InstallState.Damaged)
        {
            return new VerifyResult(def, status, [], false);
        }
        var receipt = InstallReceipt.Read(DepsRoot, id);
        if (receipt is null)
        {
            // Found without a receipt: the marker files exist, nothing more to compare against.
            return new VerifyResult(def, status, [], false);
        }
        var reporter = new Reporter(id, progress);
        var total = deep ? receipt.Files.Sum(f => f.Size) : 0;
        long done = 0;
        var target = inspector.TargetDir(def);
        var problems = new List<string>();
        foreach (var file in receipt.Files)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(target, file.Path);
            if (!File.Exists(path))
            {
                problems.Add($"missing {file.Path}");
                continue;
            }
            if (new FileInfo(path).Length != file.Size)
            {
                problems.Add($"{file.Path} has another size than recorded");
                continue;
            }
            if (deep && file.Sha256 is not null)
            {
                var before = done;
                var hash = await FileDownloader.HashFileAsync(path, bytes => reporter.Report(InstallStage.Verifying, file.Path, before + bytes, total), ct);
                if (!FileDownloader.Same(hash, file.Sha256))
                {
                    problems.Add($"{file.Path} does not match its sha256");
                }
            }
            done += file.Size;
        }
        problems.AddRange(def.Markers.Where(m => !ComponentInspector.Exists(target, m)).Select(m => $"missing {m}"));
        return new VerifyResult(def, problems.Count == 0 ? status : status with { State = InstallState.Damaged }, problems, deep);
    }

    private sealed record ResolvedStep(StepDef Step, IReadOnlyList<DownloadFile> Files, string? Revision);

    private async Task<List<ResolvedStep>> ResolveAsync(ComponentDef def, CancellationToken ct)
    {
        var steps = new List<ResolvedStep>();
        foreach (var step in def.StepsHere())
        {
            if (step.Type == StepType.HuggingFace)
            {
                var listing = await huggingFace.ListAsync(step.Repo!, step.Revision ?? "main", step.Exclude, ct);
                steps.Add(new ResolvedStep(step, listing.Files, listing.Commit));
            }
            else
            {
                steps.Add(new ResolvedStep(step, step.Files, null));
            }
        }
        return steps;
    }

    private async Task<InstallResult> InstallCoreAsync(ComponentDef def, Reporter reporter, bool force, CancellationToken ct)
    {
        var inspector = Inspector();
        var status = inspector.Inspect(def);
        if (status.State == InstallState.Unavailable)
        {
            throw new NotSupportedException($"{def.Id} is not available on this system ({status.Detail}).");
        }
        if (status.IsInstalled && !force)
        {
            var settingsChanged = new SettingsFile(home).Apply(status.Location!, def.Settings);
            reporter.Report(InstallStage.Done, null, 0, 0, always: true);
            return new InstallResult(def, InstallOutcome.Skipped, status.Location!, settingsChanged);
        }

        var target = inspector.TargetDir(def);
        Directory.CreateDirectory(DepsRoot);
        reporter.Report(InstallStage.Resolving, def.Title, 0, 0, always: true);
        var steps = await ResolveAsync(def, ct);
        var downloadBytes = steps.Sum(s => s.Files.Sum(f => f.Size));
        CheckFreeSpace(def, steps, downloadBytes);
        CleanStaging(def);

        var receipt = new InstallReceipt { ComponentId = def.Id, Revision = steps.Select(s => s.Revision).FirstOrDefault(r => r is not null) };
        var managed = InstallReceipt.Read(DepsRoot, def.Id) is not null;
        var progress = new DownloadProgress(reporter, downloadBytes);
        foreach (var resolved in steps)
        {
            ct.ThrowIfCancellationRequested();
            switch (resolved.Step.Type)
            {
                case StepType.Archive:
                    await RunArchiveAsync(def, resolved, target, managed || force, receipt, progress, reporter, ct);
                    break;
                case StepType.Files or StepType.HuggingFace:
                    await RunFilesAsync(resolved, target, receipt, progress, ct);
                    break;
                case StepType.MambaEnv:
                    await RunMambaAsync(def, resolved.Step, target, reporter, ct);
                    break;
                case StepType.Directory:
                    Directory.CreateDirectory(Path.Combine(target, resolved.Step.Path!));
                    break;
            }
        }

        receipt.Write(DepsRoot);
        var changed = new SettingsFile(home).Apply(target, def.Settings);
        reporter.Report(InstallStage.Done, null, 0, 0, always: true);
        return new InstallResult(def, InstallOutcome.Installed, target, changed);
    }

    private async Task RunFilesAsync(ResolvedStep resolved, string target, InstallReceipt receipt, DownloadProgress progress, CancellationToken ct)
    {
        foreach (var file in resolved.Files)
        {
            var destination = Path.GetFullPath(Path.Combine(target, file.Path!));
            var sha = await downloader.DownloadAsync(file.Url, destination, file.Size, file.Sha256, progress.ForFile(file.Path!, file.Size), ct);
            progress.FileDone(file.Size);
            receipt.Files.Add(new ReceiptFile(file.Path!.Replace('\\', '/'), file.Size > 0 ? file.Size : new FileInfo(destination).Length, sha));
        }
        MarkExecutable(target, resolved.Step.Executables);
    }

    private async Task RunArchiveAsync(ComponentDef def, ResolvedStep resolved, string target, bool mayReplace, InstallReceipt receipt, DownloadProgress progress, Reporter reporter, CancellationToken ct)
    {
        var step = resolved.Step;
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            if (!mayReplace)
            {
                throw new IOException($"{target} already exists and was not installed by DiffTTS. Move it away or install with --force to replace it.");
            }
            Directory.Delete(target, recursive: true);
        }

        var downloads = Path.Combine(DepsRoot, ".downloads", def.Id);
        var parts = new List<string>();
        foreach (var file in resolved.Files)
        {
            var name = Path.GetFileName(new Uri(file.Url).AbsolutePath);
            var path = Path.Combine(downloads, name);
            await downloader.DownloadAsync(file.Url, path, file.Size, file.Sha256, progress.ForFile(name, file.Size), ct);
            progress.FileDone(file.Size);
            parts.Add(path);
        }

        var staging = Path.Combine(DepsRoot, ".staging", $"{def.Id}-{Guid.NewGuid():N}");
        try
        {
            var extracted = await Task.Run(() => ArchiveExtractor.Extract(step.Format!.Value, parts, staging,
                (done, total) => reporter.Report(InstallStage.Extracting, def.Title, done, total), ct), ct);
            var root = staging;
            var prefix = "";
            if (step.StripRoot)
            {
                var entries = Directory.GetFileSystemEntries(staging);
                if (entries.Length == 1 && Directory.Exists(entries[0]))
                {
                    root = entries[0];
                    prefix = Path.GetFileName(entries[0]) + "/";
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(root, target);
            receipt.Files.AddRange(extracted.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(f => new ReceiptFile(f.Path[prefix.Length..], f.Size, f.Sha256)));
        }
        finally
        {
            DeleteQuietly(staging);
        }
        MarkExecutable(target, step.Executables);
        DeleteQuietly(downloads);
    }

    private static async Task RunMambaAsync(ComponentDef def, StepDef step, string target, Reporter reporter, CancellationToken ct)
    {
        var micromamba = Path.Combine(target, "bin", OperatingSystem.IsWindows() ? "micromamba.exe" : "micromamba");
        if (!File.Exists(micromamba))
        {
            throw new FileNotFoundException($"micromamba was not downloaded to {micromamba}.", micromamba);
        }
        var environment = Path.Combine(target, step.Path!);
        var root = Path.Combine(target, step.Root ?? "root");
        Directory.CreateDirectory(root);
        if (HasPackages(environment, step.Packages))
        {
            return;
        }
        reporter.Report(InstallStage.Installing, "micromamba create " + string.Join(' ', step.Packages), 0, 0, always: true);
        await MambaRunner.CreateEnvironmentAsync(micromamba, root, environment, step.Channel ?? "conda-forge", step.Packages,
            line => reporter.Report(InstallStage.Installing, line, 0, 0), ct);
        if (!HasPackages(environment, step.Packages))
        {
            throw new InvalidOperationException($"micromamba finished but {def.Id} is missing {string.Join(", ", step.Packages)} in {environment}.");
        }
    }

    /// <summary>True when conda-meta lists every "name=version" package.</summary>
    private static bool HasPackages(string environment, IEnumerable<string> packages)
    {
        var meta = Path.Combine(environment, "conda-meta");
        return Directory.Exists(meta) && packages.All(p =>
        {
            var parts = p.Split('=');
            var pattern = parts.Length > 1 ? $"{parts[0]}-{parts[1]}-*.json" : $"{parts[0]}-*.json";
            return Directory.EnumerateFiles(meta, pattern).Any();
        });
    }

    private static void MarkExecutable(string target, IEnumerable<string> relative)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        foreach (var path in relative.Select(r => Path.Combine(target, r)).Where(File.Exists))
        {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    private void CheckFreeSpace(ComponentDef def, List<ResolvedStep> steps, long downloadBytes)
    {
        // An archive exists twice on disk while it is being unpacked.
        var needed = downloadBytes + steps.Where(s => s.Step.Type == StepType.Archive).Sum(s => s.Files.Sum(f => f.Size)) + MinimumFreeBytes;
        try
        {
            var free = new DriveInfo(Path.GetPathRoot(DepsRoot) ?? DepsRoot).AvailableFreeSpace;
            if (free < needed)
            {
                throw new IOException($"{def.Id} needs about {needed / (1 << 20)} MB free on {DepsRoot}, only {free / (1 << 20)} MB are available.");
            }
        }
        catch (ArgumentException)
        {
            // Not a drive Windows or Linux can report on (network share, odd mount); the download will fail by itself if it runs out.
        }
    }

    private void CleanStaging(ComponentDef def)
    {
        var staging = Path.Combine(DepsRoot, ".staging");
        if (Directory.Exists(staging))
        {
            foreach (var old in Directory.GetDirectories(staging, def.Id + "-*"))
            {
                DeleteQuietly(old);
            }
        }
    }

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException e)
        {
            Log.Warning("Could not delete {Directory}: {Message}", directory, e.Message);
        }
    }

    /// <summary>Rate-limits progress callbacks to a few per second.</summary>
    private sealed class Reporter(string id, IProgress<InstallProgress>? progress)
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long last = -1000;
        private InstallStage? lastStage;

        public void Report(InstallStage stage, string? item, long done, long total, bool always = false)
        {
            if (progress is null)
            {
                return;
            }
            var now = clock.ElapsedMilliseconds;
            if (!always && lastStage == stage && now - last < 100 && done < total)
            {
                return;
            }
            last = now;
            lastStage = stage;
            progress.Report(new InstallProgress(id, stage, item, done, total));
        }
    }

    /// <summary>Adds up the files of a component into one download counter.</summary>
    private sealed class DownloadProgress(Reporter reporter, long total)
    {
        private long finished;

        public FileDownloader.Report ForFile(string name, long size) => (bytes, verifying) =>
            reporter.Report(verifying ? InstallStage.Verifying : InstallStage.Downloading, name, finished + Math.Min(bytes, size), total);

        public void FileDone(long size) => finished += size;
    }
}
