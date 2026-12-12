using System.Text.Json;

namespace DiffTTS.Core.Updates;

/// <summary>A newer release: its version, the page to read about it and the archive made for this platform (null when there is none).</summary>
public sealed record UpdateInfo(string Version, string PageUrl, string? AssetUrl, string Notes, string? Sha256 = null, long Size = 0)
{
    /// <summary>Installing by the app needs the archive and its checksum; without them the update is only announced.</summary>
    public bool CanInstall => AssetUrl is not null && Sha256 is not null;
}

/// <summary>Looks for a newer GitHub release of the app.</summary>
public static class UpdateChecker
{
    public const string Repository = "emeraldsingers/DTTS";

    /// <summary>Where the appcast of the latest stable release is; GitHub redirects "latest" to the newest release that is not a prerelease, so no API call (and no rate limit) is involved.</summary>
    public static string AppcastUrl(string build) => $"https://github.com/{Repository}/releases/latest/download/appcast.{build}.xml";

    /// <summary>
    /// Asks for a newer release. Stable releases come from their appcast file (<see cref="Appcast"/>); with <paramref name="includePrereleases"/> the release list is read
    /// through the API, and the appcast of the release found there gives the checksum.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(HttpClient http, string current, string build, bool includePrereleases, CancellationToken cancellation = default)
    {
        if (!includePrereleases)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, AppcastUrl(build));
            request.Headers.UserAgent.ParseAdd("DiffTTS");
            using var response = await http.SendAsync(request, cancellation);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }
            response.EnsureSuccessStatusCode();
            var item = Appcast.Parse(await response.Content.ReadAsStringAsync(cancellation));
            return item is not null && IsNewer(item.Version, current) ? item : null;
        }
        var found = await CheckReleaseListAsync(http, current, build, true, cancellation);
        if (found?.AppcastUrl is { } url)
        {
            try
            {
                var text = await http.GetStringAsync(url, cancellation);
                if (Appcast.Parse(text) is { } item && item.Version == found.Info.Version)
                {
                    return item;
                }
            }
            catch (HttpRequestException)
            {
                // The release has no readable appcast: announce it without installing.
            }
        }
        return found?.Info;
    }

    private sealed record Found(UpdateInfo Info, string? AppcastUrl);

    private static async Task<Found?> CheckReleaseListAsync(HttpClient http, string current, string assetKeyword, bool includePrereleases, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=10");
        request.Headers.UserAgent.ParseAdd("DiffTTS");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, cancellation);
        response.EnsureSuccessStatusCode();
        return PickWithAppcast(await response.Content.ReadAsStringAsync(cancellation), current, assetKeyword, includePrereleases);
    }

    /// <summary>Reads GitHub's release list and picks the newest release (drafts are skipped; prereleases only when asked) that is newer than <paramref name="current"/>.</summary>
    public static UpdateInfo? Pick(string releasesJson, string current, string assetKeyword, bool includePrereleases) => PickWithAppcast(releasesJson, current, assetKeyword, includePrereleases)?.Info;

    private static Found? PickWithAppcast(string releasesJson, string current, string assetKeyword, bool includePrereleases)
    {
        using var document = JsonDocument.Parse(releasesJson);
        Found? best = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()
                || release.TryGetProperty("prerelease", out var pre) && pre.GetBoolean() && !includePrereleases)
            {
                continue;
            }
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var version = tag.TrimStart('v', 'V');
            if (!IsNewer(version, current) || best is not null && !IsNewer(version, best.Info.Version))
            {
                continue;
            }
            string? asset = null;
            string? appcast = null;
            if (release.TryGetProperty("assets", out var assets))
            {
                var all = assets.EnumerateArray().Select(a => (Name: a.GetProperty("name").GetString() ?? "", Url: a.GetProperty("browser_download_url").GetString())).ToList();
                asset = all.FirstOrDefault(a => a.Name.Contains(assetKeyword, StringComparison.OrdinalIgnoreCase) && !a.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).Url;
                appcast = all.FirstOrDefault(a => a.Name.Equals($"appcast.{assetKeyword}.xml", StringComparison.OrdinalIgnoreCase)).Url;
            }
            best = new Found(new UpdateInfo(version, release.GetProperty("html_url").GetString() ?? "", asset, release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : ""), appcast);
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
