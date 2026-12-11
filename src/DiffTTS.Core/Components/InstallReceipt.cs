using System.Text.Json;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Components;

public sealed record ReceiptFile(string Path, long Size, string? Sha256);

/// <summary>What an installation put on disk, kept in "&lt;deps&gt;/.receipts/&lt;id&gt;.json" so that it can be checked later. Paths are relative to the component's target folder.</summary>
public sealed record InstallReceipt
{
    public required string ComponentId { get; init; }

    public DateTime InstalledUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Commit of the Hugging Face repo the files came from, when there is one.</summary>
    public string? Revision { get; init; }

    public List<ReceiptFile> Files { get; init; } = [];

    public static string PathFor(string depsRoot, string id) => System.IO.Path.Combine(depsRoot, ".receipts", id + ".json");

    public static InstallReceipt? Read(string depsRoot, string id)
    {
        var path = PathFor(depsRoot, id);
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<InstallReceipt>(File.ReadAllText(path), VoicePreset.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Write(string depsRoot)
    {
        var path = PathFor(depsRoot, ComponentId);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, VoicePreset.JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    public static void Delete(string depsRoot, string id) => File.Delete(PathFor(depsRoot, id));
}
