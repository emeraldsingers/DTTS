using System.Text.Json;

namespace DiffTTS.Core.Updates;

/// <summary>A newer release: its version, the page to read about it and the archive made for this platform (null when there is none).</summary>
public sealed record UpdateInfo(string Version, string PageUrl, string? AssetUrl, string Notes);

/// <summary>Looks for a newer GitHub release of the app.</summary>
public static class UpdateChecker
{
    public const string Repository = "emeraldsingers/DTTS";

    /// <summary>The latest release of <see cref="Repository"/> if it is newer than <paramref name="current"/>; null when up to date or the answer cannot be read.</summary>
    public static async Task<UpdateInfo?> CheckAsync(HttpClient http, string current, string assetKeyword, bool includePrereleases, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=10");
        request.Headers.UserAgent.ParseAdd("DiffTTS");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return Pick(await response.Content.ReadAsStringAsync(cancellation), current, assetKeyword, includePrereleases);
    }

    /// <summary>Reads GitHub's release list and picks the newest release (drafts are skipped; prereleases only when asked) that is newer than <paramref name="current"/>.</summary>
    public static UpdateInfo? Pick(string releasesJson, string current, string assetKeyword, bool includePrereleases)
    {
        using var document = JsonDocument.Parse(releasesJson);
        UpdateInfo? best = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()
                || release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean() && !includePrereleases)
            {
                continue;
            }
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var version = tag.TrimStart('v', 'V');
            if (!IsNewer(version, current) || best is not null && !IsNewer(version, best.Version))
            {
                continue;
            }
            string? asset = null;
            if (release.TryGetProperty("assets", out var assets))
            {
                asset = assets.EnumerateArray()
                    .Select(a => (Name: a.GetProperty("name").GetString() ?? "", Url: a.GetProperty("browser_download_url").GetString()))
                    .FirstOrDefault(a => a.Name.Contains(assetKeyword, StringComparison.OrdinalIgnoreCase) && !a.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Url;
            }
            best = new UpdateInfo(version, release.GetProperty("html_url").GetString() ?? "", asset, release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "");
        }
        return best;
    }

    /// <summary>Semantic version order: the numbers first, then a release beats a prerelease of the same numbers. Build metadata after + is ignored; unreadable versions are never newer.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        if (!TryParse(candidate, out var a, out var aPre) || !TryParse(current, out var b, out var bPre))
        {
            return false;
        }
        var byNumbers = a.CompareTo(b);
        if (byNumbers != 0)
        {
            return byNumbers > 0;
        }
        if (aPre.Length == 0 || bPre.Length == 0)
        {
            return aPre.Length == 0 && bPre.Length > 0;
        }
        return string.CompareOrdinal(aPre, bPre) > 0;
    }

    private static bool TryParse(string text, out Version version, out string prerelease)
    {
        text = text.Trim().TrimStart('v', 'V');
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            text = text[..plus];
        }
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        prerelease = dash >= 0 ? text[(dash + 1)..] : "";
        var numbers = dash >= 0 ? text[..dash] : text;
        if (numbers.Count(c => c == '.') == 1)
        {
            numbers += ".0";
        }
        return Version.TryParse(numbers, out version!);
    }
}
