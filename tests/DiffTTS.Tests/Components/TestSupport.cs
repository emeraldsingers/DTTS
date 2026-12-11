using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DiffTTS.Core.Components;

namespace DiffTTS.Tests.Components;

/// <summary>In-memory HTTP server: answers GET for registered URLs, honours Range, and can cut a body short once.</summary>
internal sealed class FakeServer : HttpMessageHandler
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public List<string> Requests { get; } = [];

    public List<long?> RangeStarts { get; } = [];

    public bool IgnoreRange { get; set; }

    /// <summary>The next response body fails with an IOException after this many bytes.</summary>
    public long? FailAfterBytes { get; set; }

    public Func<HttpRequestMessage, HttpResponseMessage?>? Handler { get; set; }

    public HttpClient Client() => new(this);

    public void Add(string url, byte[] data) => Files[url] = data;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Requests)
        {
            Requests.Add(url);
        }
        if (Handler?.Invoke(request) is { } custom)
        {
            return Task.FromResult(custom);
        }
        if (!Files.TryGetValue(url, out var data))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        var from = request.Headers.Range?.Ranges.FirstOrDefault()?.From;
        lock (RangeStarts)
        {
            RangeStarts.Add(from);
        }
        var start = from is { } f && !IgnoreRange ? (int)f : 0;
        if (start >= data.Length && start > 0)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
        }
        Stream body = new MemoryStream(data, start, data.Length - start, writable: false);
        if (FailAfterBytes is { } limit)
        {
            FailAfterBytes = null;
            body = new FailingStream(body, limit);
        }
        var response = new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(body) };
        response.Content.Headers.ContentLength = data.Length - start;
        if (start > 0)
        {
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, data.Length - 1, data.Length);
        }
        return Task.FromResult(response);
    }

    private sealed class FailingStream(Stream inner, long limit) : Stream
    {
        private long served;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (served >= limit)
            {
                throw new IOException("connection reset");
            }
            var read = inner.Read(buffer, offset, (int)Math.Min(count, limit - served));
            served += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (served >= limit)
            {
                throw new IOException("connection reset");
            }
            var read = inner.Read(buffer.Span[..(int)Math.Min(buffer.Length, limit - served)]);
            served += read;
            return ValueTask.FromResult(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

internal sealed class TempDir : IDisposable
{
    public TempDir() => Path = Directory.CreateTempSubdirectory("difftts-test").FullName;

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

internal static class Fixtures
{
    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static byte[] Bytes(int length, int seed = 7)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    public static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    public static string ArchivePath(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", "archives", name);

    public static JsonObject File(string url, byte[] data, string? path = null, bool withHash = true)
    {
        var file = new JsonObject { ["url"] = url, ["size"] = data.Length };
        if (withHash)
        {
            file["sha256"] = Sha256(data);
        }
        if (path is not null)
        {
            file["path"] = path;
        }
        return file;
    }

    public static JsonObject Component(string id, JsonArray steps, string[]? markers = null, JsonArray? settings = null, string[]? requires = null, string? target = null)
    {
        var component = new JsonObject
        {
            ["id"] = id,
            ["title"] = id + " title",
            ["license"] = new JsonObject { ["name"] = "MIT", ["url"] = "https://example.test/license" },
            ["steps"] = steps,
            ["markers"] = new JsonArray([.. (markers ?? []).Select(m => (JsonNode)JsonValue.Create(m)!)]),
            ["settings"] = settings ?? [],
            ["requires"] = new JsonArray([.. (requires ?? []).Select(m => (JsonNode)JsonValue.Create(m)!)]),
        };
        if (target is not null)
        {
            component["target"] = target;
        }
        return component;
    }

    public static ComponentManifest Manifest(params JsonObject[] components) =>
        ComponentManifest.Parse(new JsonObject { ["version"] = 1, ["components"] = new JsonArray([.. components.Select(c => (JsonNode)c)]) }.ToJsonString());

    public static JsonObject ArchiveStep(string format, JsonObject[] files, bool stripRoot = false, string[]? executables = null) =>
        new()
        {
            ["type"] = "archive",
            ["format"] = format,
            ["stripRoot"] = stripRoot,
            ["files"] = new JsonArray([.. files.Select(f => (JsonNode)f)]),
            ["executables"] = new JsonArray([.. (executables ?? []).Select(m => (JsonNode)JsonValue.Create(m)!)]),
        };

    public static JsonObject FilesStep(params JsonObject[] files) =>
        new() { ["type"] = "files", ["files"] = new JsonArray([.. files.Select(f => (JsonNode)f)]) };

    public static JsonObject Binding(string field, string path, string? key = null, string? mode = null)
    {
        var b = new JsonObject { ["field"] = field, ["path"] = path };
        if (key is not null)
        {
            b["key"] = key;
        }
        if (mode is not null)
        {
            b["mode"] = mode;
        }
        return b;
    }

    public static async Task<InstallProgress[]> CollectAsync(Func<IProgress<InstallProgress>, Task> action)
    {
        var seen = new List<InstallProgress>();
        await action(new SyncProgress(seen));
        return [.. seen];
    }

    private sealed class SyncProgress(List<InstallProgress> seen) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value)
        {
            lock (seen)
            {
                seen.Add(value);
            }
        }
    }
}
