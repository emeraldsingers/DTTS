using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using Serilog;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Compressors.BZip2;

namespace DiffTTS.Core.Components;

public sealed record ExtractedFile(string Path, long Size, string Sha256);

/// <summary>
/// Unpacks zip, tar.bz2 and 7z archives into a folder. Archives are untrusted: entries cannot leave the folder, links are created only when they stay inside it,
/// and nothing from the archive is executed.
/// </summary>
public static class ArchiveExtractor
{
    private const int BufferSize = 1 << 20;

    /// <param name="parts">Archive volumes in order; more than one means a split archive (.7z.001, .7z.002).</param>
    /// <param name="progress">Compressed bytes read so far and in total.</param>
    public static IReadOnlyList<ExtractedFile> Extract(ArchiveFormat format, IReadOnlyList<string> parts, string destination, Action<long, long>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination);
        using var source = new VolumeStream(parts);
        var files = new List<ExtractedFile>();
        var sink = new Sink(root, files);
        switch (format)
        {
            case ArchiveFormat.Zip:
                ExtractZip(source, sink, progress, ct);
                break;
            case ArchiveFormat.TarBz2:
                // SharpCompress only decompresses bzip2 here; the BCL tar reader keeps file modes and links.
                ExtractTar(BZip2Stream.Create(source, SharpCompress.Compressors.CompressionMode.Decompress, decompressConcatenated: true, leaveOpen: true), source, sink, progress, ct);
                break;
            case ArchiveFormat.TarGz:
                ExtractTar(new GZipStream(source, CompressionMode.Decompress, leaveOpen: true), source, sink, progress, ct);
                break;
            case ArchiveFormat.SevenZip:
                ExtractSevenZip(source, sink, progress, ct);
                break;
            default:
                throw new NotSupportedException($"Archive format {format} is not supported.");
        }
        return files;
    }

    private static void ExtractZip(VolumeStream source, Sink sink, Action<long, long>? progress, CancellationToken ct)
    {
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var mode = (entry.ExternalAttributes >> 16) & 0xFFF;
            var isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            using var content = isDirectory ? null : entry.Open();
            sink.Add(entry.FullName, isDirectory, null, mode, content, ct);
            progress?.Invoke(source.Position, source.Length);
        }
    }

    private static void ExtractTar(Stream decompressed, VolumeStream source, Sink sink, Action<long, long>? progress, CancellationToken ct)
    {
        using var stream = decompressed;
        using var tar = new TarReader(stream);
        while (tar.GetNextEntry() is { } entry)
        {
            ct.ThrowIfCancellationRequested();
            var mode = (int)entry.Mode;
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    sink.Add(entry.Name, true, null, 0, null, ct);
                    break;
                case TarEntryType.SymbolicLink:
                    sink.Add(entry.Name, false, entry.LinkName, 0, null, ct);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    sink.Add(entry.Name, false, null, mode, entry.DataStream, ct);
                    break;
                default:
                    Log.Warning("Skipped tar entry {Entry} of type {Type}.", entry.Name, entry.EntryType);
                    break;
            }
            progress?.Invoke(source.Position, source.Length);
        }
    }

    private static void ExtractSevenZip(VolumeStream source, Sink sink, Action<long, long>? progress, CancellationToken ct)
    {
        // A solid 7z archive has to be read in order, so entries are taken from the sequential reader.
        using var archive = ArchiveFactory.OpenArchive(source);
        // 7-Zip on Unix keeps the file mode in the high half of the attributes (flag 0x8000); the sequential reader does not expose it.
        var attributes = archive.Entries.OfType<SevenZipArchiveEntry>().Where(e => e.Key is not null).GroupBy(e => e.Key!).ToDictionary(g => g.Key, g => g.First().ExtendedAttrib ?? 0);
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            var key = entry.Key ?? "";
            var extended = attributes.GetValueOrDefault(key);
            var mode = (extended & 0x8000) != 0 ? (int)((uint)extended >> 16) : 0;
            if (entry.IsDirectory)
            {
                sink.Add(key, true, null, 0, null, ct);
            }
            else if ((mode & 0xF000) == 0xA000)
            {
                // A symbolic link is stored as a file whose content is the link target.
                using var content = reader.OpenEntryStream();
                using var text = new StreamReader(content, System.Text.Encoding.UTF8);
                sink.Add(key, false, text.ReadToEnd(), 0, null, ct);
            }
            else
            {
                using var content = reader.OpenEntryStream();
                sink.Add(key, false, null, mode & 0xFFF, content, ct);
            }
            progress?.Invoke(source.Position, source.Length);
        }
    }

    /// <summary>Writes entries below one root and refuses anything that would land outside it.</summary>
    private sealed class Sink(string root, List<ExtractedFile> files)
    {
        private readonly string rootWithSeparator = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        public void Add(string entryName, bool isDirectory, string? linkTarget, int unixMode, Stream? content, CancellationToken ct)
        {
            var relative = Normalize(entryName);
            if (relative.Length == 0)
            {
                return;
            }
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Archive entry \"{entryName}\" would be written outside the target folder.");
            }
            if (isDirectory)
            {
                Directory.CreateDirectory(full);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (linkTarget is not null)
            {
                Link(full, linkTarget, entryName);
                return;
            }
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            using (var output = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize))
            {
                var buffer = new byte[BufferSize];
                int read;
                while (content is not null && (read = content.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    sha.AppendData(buffer, 0, read);
                    size += read;
                }
            }
            if (unixMode != 0 && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(full, (UnixFileMode)(unixMode & 0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            files.Add(new ExtractedFile(relative, size, Convert.ToHexStringLower(sha.GetHashAndReset())));
        }

        private void Link(string full, string target, string entryName)
        {
            // Only relative links that stay inside the root are kept; archives are untrusted.
            var resolved = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(full)!, target));
            if (OperatingSystem.IsWindows() || Path.IsPathRooted(target) || !resolved.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            {
                Log.Warning("Skipped link {Entry} -> {Target}.", entryName, target);
                return;
            }
            File.CreateSymbolicLink(full, target);
        }

        private static string Normalize(string name)
        {
            var path = name.Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal))
            {
                path = path[2..];
            }
            path = path.Trim('/');
            if (path.StartsWith('/') || (path.Length > 1 && path[1] == ':') || path.Split('/').Contains(".."))
            {
                throw new InvalidDataException($"Archive entry \"{name}\" has an unsafe path.");
            }
            return path == "." ? "" : path;
        }
    }
}

/// <summary>Read-only seekable stream over the volumes of a split archive.</summary>
public sealed class VolumeStream : Stream
{
    private readonly FileStream[] volumes;
    private readonly long[] starts;
    private long position;

    public VolumeStream(IReadOnlyList<string> paths)
    {
        volumes = [.. paths.Select(p => new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize))];
        starts = new long[volumes.Length];
        long total = 0;
        for (var i = 0; i < volumes.Length; i++)
        {
            starts[i] = total;
            total += volumes[i].Length;
        }
        Length = total;
    }

    private const int BufferSize = 1 << 16;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => position;
        set => position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length && position < Length)
        {
            var index = Array.FindLastIndex(starts, s => s <= position);
            var volume = volumes[index];
            volume.Position = position - starts[index];
            var read = volume.Read(buffer[total..]);
            if (read == 0)
            {
                break;
            }
            total += read;
            position += read;
        }
        return total;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            _ => Length + offset,
        };
        return position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var volume in volumes)
            {
                volume.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
