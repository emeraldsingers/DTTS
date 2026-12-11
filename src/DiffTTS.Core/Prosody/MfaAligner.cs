using System.Diagnostics;
using System.Text.Json.Nodes;
using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Util;

namespace DiffTTS.Core.Prosody;

public sealed record AlignedPhone(string Phone, double Start, double End);

public sealed record AlignedWord(string Id, double Start, double End, IReadOnlyList<AlignedPhone> Phones);

/// <summary>DiffSinger phoneme to aligner phones for one language (data/aligners/mfa-&lt;lang&gt;.tsv). A phoneme maps to zero, one or several aligner phones.</summary>
public sealed class AlignerPhoneMap : IAlignerLexicon
{
    private readonly Dictionary<string, string[]> map;

    private AlignerPhoneMap(Dictionary<string, string[]> map) => this.map = map;

    public static AlignerPhoneMap Load(string path)
    {
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var raw in File.ReadAllLines(path))
        {
            if (raw.Length == 0 || raw[0] == '#')
            {
                continue;
            }
            var parts = raw.Split('\t');
            map[parts[0].Trim()] = parts.Length > 1 ? parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        }
        return new AlignerPhoneMap(map);
    }

    public IReadOnlyList<string>[] PhonesFor(Synthesis.LaidWord word) => [.. word.Phonemes.Select(Map)];

    /// <summary>Aligner phones for a DiffSinger phoneme, trying its aliases; empty when it has no counterpart. Throws for phonemes missing from the table.</summary>
    public IReadOnlyList<string> Map(string phoneme)
    {
        if (map.TryGetValue(phoneme, out var phones))
        {
            return phones;
        }
        foreach (var alias in PhonemeAliases.Of(phoneme))
        {
            if (map.TryGetValue(alias, out phones))
            {
                return phones;
            }
        }
        throw new KeyNotFoundException($"Phoneme {phoneme} is not in the aligner phone table. Add it to data/aligners.");
    }
}

/// <summary>Montreal Forced Aligner running as a persistent Python worker (sidecars/mfa/mfa_server.py).</summary>
public sealed class MfaAligner : IDisposable
{
    private readonly JsonLineProcess worker;

    public MfaAligner(ToolPaths paths)
    {
        var env = paths.MfaEnv ?? throw new InvalidOperationException("mfaEnv is not set in settings.json.");
        var root = paths.MfaRoot ?? Path.Combine(ToolPaths.Home, "mfa");
        // MFA quotes binary paths that contain spaces, which breaks on Linux; route through space-free symlinks.
        if (!OperatingSystem.IsWindows())
        {
            env = SpaceFree(env, "mfa-env");
            root = SpaceFree(root, "mfa-home");
        }
        var bin = OperatingSystem.IsWindows() ? Path.Combine(env, "Library", "bin") : Path.Combine(env, "bin");
        var python = OperatingSystem.IsWindows() ? Path.Combine(env, "python.exe") : Path.Combine(env, "bin", "python");
        var script = Path.Combine(AppContext.BaseDirectory, "sidecars", "mfa", "mfa_server.py");
        var start = new ProcessStartInfo(python) { ArgumentList = { "-I", script } };
        start.Environment["PATH"] = bin + Path.PathSeparator + (OperatingSystem.IsWindows() ? env + Path.PathSeparator : "") + Environment.GetEnvironmentVariable("PATH");
        start.Environment["MFA_ROOT_DIR"] = root;
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        worker = new JsonLineProcess("mfa", start);
    }

    /// <param name="words">Word ids and their aligner phones, in order.</param>
    public IReadOnlyList<AlignedWord> Align(string wavPath, string acousticModel, IReadOnlyList<(string Id, IReadOnlyList<string> Phones)> words)
    {
        var request = new JsonObject
        {
            ["acousticModel"] = acousticModel,
            ["wav"] = wavPath,
            ["words"] = new JsonArray([.. words.Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["phones"] = new JsonArray([.. w.Phones.Select(p => (JsonNode)JsonValue.Create(p)!)]) })]),
        };
        var response = worker.Call(request);
        return [.. response["words"]!.AsArray().Select(w => new AlignedWord(
            w!["id"]!.GetValue<string>(),
            w["start"]!.GetValue<double>(),
            w["end"]!.GetValue<double>(),
            [.. w["phones"]!.AsArray().Select(p => new AlignedPhone(p!["phone"]!.GetValue<string>(), p["start"]!.GetValue<double>(), p["end"]!.GetValue<double>()))]))];
    }

    private static string SpaceFree(string path, string linkName)
    {
        if (!path.Contains(' ', StringComparison.Ordinal))
        {
            return path;
        }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "difftts");
        Directory.CreateDirectory(dir);
        var link = Path.Combine(dir, linkName);
        var existing = new FileInfo(link).LinkTarget;
        if (existing != path)
        {
            if (existing is not null || Directory.Exists(link))
            {
                Directory.Delete(link);
            }
            Directory.CreateSymbolicLink(link, path);
        }
        return link;
    }

    public void Dispose() => worker.Dispose();
}
