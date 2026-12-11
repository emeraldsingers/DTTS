using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace DiffTTS.Core.Components;

public sealed record HuggingFaceListing(string Commit, IReadOnlyList<DownloadFile> Files);

/// <summary>Lists the files of a Hugging Face model repo: sizes everywhere, sha256 for LFS files (the small ones have none and are hashed after download).</summary>
public sealed class HuggingFaceTree(HttpClient http, string baseUrl = "https://huggingface.co")
{
    private sealed record Entry(string Type, string Path, long Size, LfsInfo? Lfs);

    private sealed record LfsInfo(string Oid, long Size);

    private sealed record ModelInfo(string Sha);

    /// <summary>Files of <paramref name="repo"/> at <paramref name="revision"/>, with download URLs pinned to the commit that revision pointed to.</summary>
    public async Task<HuggingFaceListing> ListAsync(string repo, string revision, IReadOnlyCollection<string> exclude, CancellationToken ct)
    {
        var info = await http.GetFromJsonAsync<ModelInfo>($"{baseUrl}/api/models/{repo}/revision/{Uri.EscapeDataString(revision)}", Json, ct)
            ?? throw new InvalidDataException($"Hugging Face returned nothing for {repo}.");
        var files = new List<DownloadFile>();
        string? next = $"{baseUrl}/api/models/{repo}/tree/{info.Sha}?recursive=true";
        while (next is not null)
        {
            using var response = await http.GetAsync(next, ct);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<List<Entry>>(Json, ct) ?? [];
            foreach (var entry in page.Where(e => e.Type == "file" && !exclude.Contains(e.Path, StringComparer.Ordinal)))
            {
                var url = $"{baseUrl}/{repo}/resolve/{info.Sha}/{string.Join('/', entry.Path.Split('/').Select(Uri.EscapeDataString))}";
                files.Add(new DownloadFile(url, entry.Lfs?.Size ?? entry.Size, entry.Lfs?.Oid, entry.Path));
            }
            next = NextLink(response);
        }
        if (files.Count == 0)
        {
            throw new InvalidDataException($"Hugging Face repo {repo} lists no files.");
        }
        return new HuggingFaceListing(info.Sha, files);
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private static string? NextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values))
        {
            return null;
        }
        foreach (var part in values.SelectMany(v => v.Split(',')))
        {
            if (part.Contains("rel=\"next\"", StringComparison.Ordinal))
            {
                var start = part.IndexOf('<', StringComparison.Ordinal);
                var end = part.IndexOf('>', StringComparison.Ordinal);
                if (start >= 0 && end > start)
                {
                    return part[(start + 1)..end];
                }
            }
        }
        return null;
    }
}
