using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiffTTS.Core.Components;

public enum ComponentKind
{
    Model,
    Engine,
    Tool,
}

public enum StepType
{
    /// <summary>Download archive parts, check them, extract into a fresh folder and move it to the target.</summary>
    Archive,
    /// <summary>Download plain files into the target folder.</summary>
    Files,
    /// <summary>Download every file of a Hugging Face repo (list, sizes and LFS sha256 come from the tree API).</summary>
    HuggingFace,
    /// <summary>Create a conda environment with micromamba.</summary>
    MambaEnv,
    /// <summary>Create an empty folder in the target.</summary>
    Directory,
}

public enum ArchiveFormat
{
    [JsonStringEnumMemberName("zip")]
    Zip,
    [JsonStringEnumMemberName("tar.bz2")]
    TarBz2,
    [JsonStringEnumMemberName("tar.gz")]
    TarGz,
    [JsonStringEnumMemberName("7z")]
    SevenZip,
}

public enum BindingMode
{
    /// <summary>Set the settings field to the path.</summary>
    Set,
    /// <summary>Add the path to a list field unless it is already there.</summary>
    Add,
}

public sealed record ComponentLicense(string Name, string Url, string? Notice = null);

/// <summary>A file to download. <see cref="Path"/> is where it goes in the target folder (plain files only); <see cref="Sha256"/> is null when the source does not publish one.</summary>
public sealed record DownloadFile(string Url, long Size, string? Sha256 = null, string? Path = null);

public sealed record StepDef
{
    public required StepType Type { get; init; }

    /// <summary>"linux" or "windows"; the step is skipped on other systems. Null means every system.</summary>
    public string? Os { get; init; }

    public ArchiveFormat? Format { get; init; }

    /// <summary>When the archive has a single top-level folder, its contents become the target.</summary>
    public bool StripRoot { get; init; }

    public List<DownloadFile> Files { get; init; } = [];

    /// <summary>Files (relative to the target) that get the execute bit on Unix.</summary>
    public List<string> Executables { get; init; } = [];

    public string? Repo { get; init; }

    public string? Revision { get; init; }

    public List<string> Exclude { get; init; } = [];

    /// <summary>Folder relative to the target: the environment (MambaEnv) or the folder to create (Directory).</summary>
    public string? Path { get; init; }

    /// <summary>MAMBA_ROOT_PREFIX relative to the target.</summary>
    public string? Root { get; init; }

    public string? Channel { get; init; }

    public List<string> Packages { get; init; } = [];

    public bool AppliesHere() => Os is null || (Os == "windows" && OperatingSystem.IsWindows()) || (Os == "linux" && OperatingSystem.IsLinux());
}

/// <summary>A field of settings.json (<see cref="Prosody.ToolPaths"/>) that installing the component fills.</summary>
public sealed record SettingBinding(string Field, string Path = ".", BindingMode Mode = BindingMode.Set, string? Key = null);

public sealed record ComponentDef
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public ComponentKind Kind { get; init; }

    /// <summary>Components of one group are alternatives or siblings the UI shows together (for example the Qwen3-TTS sizes).</summary>
    public string? Group { get; init; }

    /// <summary>Part of the set that "install recommended" offers: what the app needs to speak the main languages.</summary>
    public bool Recommended { get; init; }

    public string? Description { get; init; }

    /// <summary>Language codes the model speaks or aligns (shown in the component list); empty for tools.</summary>
    public List<string> Languages { get; init; } = [];

    public required ComponentLicense License { get; init; }

    /// <summary>Folder under the deps root. Defaults to the id.</summary>
    public string? Target { get; init; }

    /// <summary>"linux-x64" or "win-x64". Empty means every platform.</summary>
    public List<string> Platforms { get; init; } = [];

    public List<string> Requires { get; init; } = [];

    /// <summary>Download size for components whose file list is only known at install time.</summary>
    public long ApproxBytes { get; init; }

    public List<StepDef> Steps { get; init; } = [];

    /// <summary>Files (relative to the target) that must exist for an installation without a receipt to count as complete.</summary>
    public List<string> Markers { get; init; } = [];

    public List<SettingBinding> Settings { get; init; } = [];

    public string TargetPath => Target ?? Id;

    public bool AvailableHere() => Platforms.Count == 0 || Platforms.Contains(ComponentManifest.CurrentPlatform, StringComparer.Ordinal);

    public IEnumerable<StepDef> StepsHere() => Steps.Where(s => s.AppliesHere());

    /// <summary>Bytes to download: the files listed in the manifest, or <see cref="ApproxBytes"/> when a step lists them at install time.</summary>
    public long DownloadBytes() => ApproxBytes > 0 ? ApproxBytes : StepsHere().Sum(s => s.Files.Sum(f => f.Size));
}

public sealed class ComponentManifest
{
    public const int CurrentVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public int Version { get; init; } = CurrentVersion;

    public List<ComponentDef> Components { get; init; } = [];

    /// <summary>"linux-x64", "win-x64" or the runtime identifier of other systems.</summary>
    public static string CurrentPlatform =>
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : "other") + "-" + RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();

    public ComponentDef? Find(string id) => Components.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    public ComponentDef Get(string id) => Find(id) ?? throw new ArgumentException($"Unknown component \"{id}\". Known: {string.Join(", ", Components.Select(c => c.Id))}.");

    public static ComponentManifest Parse(string json)
    {
        ComponentManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ComponentManifest>(json, Options) ?? throw new InvalidDataException("The component manifest is empty.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"The component manifest is malformed: {e.Message}", e);
        }
        if (manifest.Version > CurrentVersion)
        {
            throw new InvalidDataException($"The component manifest has version {manifest.Version}; this build reads up to {CurrentVersion}.");
        }
        manifest.Validate();
        return manifest;
    }

    /// <summary>The manifest built into the assembly.</summary>
    public static ComponentManifest Load()
    {
        using var stream = typeof(ComponentManifest).Assembly.GetManifestResourceStream("DiffTTS.Core.Components.components.json")
            ?? throw new InvalidOperationException("The component manifest is missing from the assembly.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private void Validate()
    {
        foreach (var group in Components.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            throw new InvalidDataException($"Component id \"{group.Key}\" is listed twice.");
        }
        foreach (var c in Components)
        {
            foreach (var required in c.Requires.Where(r => Find(r) is null))
            {
                throw new InvalidDataException($"Component {c.Id} requires unknown component \"{required}\".");
            }
            if (HasEscape(c.TargetPath) || c.Settings.Any(s => HasEscape(s.Path, allowParent: true)) || c.Steps.Any(s => HasEscape(s.Path) || s.Files.Any(f => HasEscape(f.Path))))
            {
                throw new InvalidDataException($"Component {c.Id} has a path that leaves its folder.");
            }
            foreach (var step in c.Steps)
            {
                Check(c, step);
            }
        }
    }

    private static void Check(ComponentDef c, StepDef step)
    {
        switch (step.Type)
        {
            case StepType.Archive when step.Format is null || step.Files.Count == 0:
                throw new InvalidDataException($"Component {c.Id}: an archive step needs a format and files.");
            case StepType.Files when step.Files.Count == 0 || step.Files.Any(f => string.IsNullOrEmpty(f.Path)):
                throw new InvalidDataException($"Component {c.Id}: a files step needs files with a path.");
            case StepType.HuggingFace when string.IsNullOrEmpty(step.Repo):
                throw new InvalidDataException($"Component {c.Id}: a huggingFace step needs a repo.");
            case StepType.MambaEnv when string.IsNullOrEmpty(step.Path) || step.Packages.Count == 0:
                throw new InvalidDataException($"Component {c.Id}: a mambaEnv step needs a path and packages.");
            case StepType.Directory when string.IsNullOrEmpty(step.Path):
                throw new InvalidDataException($"Component {c.Id}: a directory step needs a path.");
        }
        foreach (var file in step.Files)
        {
            if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidDataException($"Component {c.Id}: {file.Url} is not an https URL.");
            }
            if (file.Sha256 is { } sha && (sha.Length != 64 || !sha.All(Uri.IsHexDigit)))
            {
                throw new InvalidDataException($"Component {c.Id}: {file.Url} has a malformed sha256.");
            }
        }
    }

    /// <summary>True for rooted paths and for ".." segments (settings bindings may use one leading ".." to name the parent folder).</summary>
    private static bool HasEscape(string? path, bool allowParent = false)
    {
        if (path is null)
        {
            return false;
        }
        if (Path.IsPathRooted(path) || path.StartsWith('/') || path.StartsWith('\\'))
        {
            return true;
        }
        var segments = path.Split('/', '\\');
        return allowParent ? segments.Skip(path == ".." ? 1 : 0).Contains("..") : segments.Contains("..");
    }
}
