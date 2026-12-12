using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Serilog;

namespace DiffTTS.Core.Components;

/// <summary>Downloads files over HTTPS into "&lt;name&gt;.part", resuming from the partial file, and renames it once size and sha256 match.</summary>
public sealed class FileDownloader(HttpClient http)
{
    private const int BufferSize = 1 << 20;
    private const int Attempts = 4;
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Pause before the first retry; it grows with every attempt.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Called with the bytes written so far to the file (including bytes that were already there) and the hashed share while an existing part is re-read.</summary>
    public delegate void Report(long fileBytes, bool verifying);

    public static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 8, ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DiffTTS", "1.0"));
        return client;
    }

    /// <summary>
    /// Makes <paramref name="path"/> a verified copy of the file at <paramref name="url"/>. An existing file with the right size and hash is kept.
    /// Returns the sha256 of the file (the expected one when given). An <paramref name="expectedSize"/> of 0 means the source does not publish the size:
    /// nothing is checked against it, a finished file is kept as it is, and an interrupted download starts over instead of resuming.
    /// </summary>
    public async Task<string> DownloadAsync(string url, string path, long expectedSize, string? expectedSha256, Report? report, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path) && (expectedSize <= 0 ? expectedSha256 is not null || new FileInfo(path).Length > 0 : new FileInfo(path).Length == expectedSize))
        {
            var existing = await HashFileAsync(path, null, ct);
            if (expectedSha256 is null || Same(existing, expectedSha256))
            {
                report?.Invoke(new FileInfo(path).Length, false);
                return existing;
            }
            File.Delete(path);
        }

        var part = path + ".part";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var hash = await FetchAsync(url, part, expectedSize, report, ct);
                if (expectedSha256 is not null && !Same(hash, expectedSha256))
                {
                    File.Delete(part);
                    throw new InvalidDataException($"sha256 of {url} is {hash}, expected {expectedSha256}. The partial file was deleted.");
                }
                File.Move(part, path, overwrite: true);
                return hash;
            }
            catch (Exception e) when (attempt < Attempts && !ct.IsCancellationRequested && e is HttpRequestException or IOException or TimeoutException or OperationCanceledException)
            {
                Log.Warning("Download of {Url} failed ({Message}); retry {Attempt}/{Attempts} from the partial file.", url, e.Message, attempt, Attempts - 1);
                await Task.Delay(RetryDelay * attempt, ct);
            }
        }
    }

    private async Task<string> FetchAsync(string url, string part, long expectedSize, Report? report, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var unknownSize = expectedSize <= 0;
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (unknownSize || have > expectedSize)
        {
            File.Delete(part);
            have = 0;
        }

        if (unknownSize || have < expectedSize)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0)
            {
                request.Headers.Range = new RangeHeaderValue(have, null);
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(part);
                throw new IOException("The server refused the range; restarting the download.");
            }
            response.EnsureSuccessStatusCode();
            // A server that ignores Range answers 200 with the whole file.
            var resumed = have > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!resumed)
            {
                have = 0;
            }
            if (!unknownSize && response.Content.Headers.ContentLength is { } length && length + have != expectedSize)
            {
                throw new InvalidDataException($"{url} is {length + have} bytes; expected {expectedSize}.");
            }
            if (resumed)
            {
                await FeedExistingAsync(part, have, sha, report, ct);
            }
            await using var file = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, BufferSize, useAsync: true);
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[BufferSize];
            var written = have;
            while (true)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(StallTimeout);
                int read;
                try
                {
                    read = await body.ReadAsync(buffer, stall.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"No data from {url} for {StallTimeout.TotalSeconds:F0} s.");
                }
                if (read == 0)
                {
                    break;
                }
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                sha.AppendData(buffer, 0, read);
                written += read;
                report?.Invoke(written, false);
            }
            await file.FlushAsync(ct);
            have = written;
        }
        else
        {
            await FeedExistingAsync(part, have, sha, report, ct);
        }

        if (!unknownSize && have != expectedSize)
        {
            File.Delete(part);
            throw new InvalidDataException($"{url} ended after {have} of {expectedSize} bytes.");
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static async Task FeedExistingAsync(string part, long bytes, IncrementalHash sha, Report? report, CancellationToken ct)
    {
        await using var stream = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        var buffer = new byte[BufferSize];
        long done = 0;
        while (done < bytes)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, bytes - done)), ct);
            if (read == 0)
            {
                break;
            }
            sha.AppendData(buffer, 0, read);
            done += read;
            report?.Invoke(done, true);
        }
    }

    public static async Task<string> HashFileAsync(string path, Action<long>? progress, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long done = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            done += read;
            progress?.Invoke(done);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    public static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
