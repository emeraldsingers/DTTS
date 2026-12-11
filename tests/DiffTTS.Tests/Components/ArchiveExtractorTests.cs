using DiffTTS.Core.Components;

namespace DiffTTS.Tests.Components;

public class ArchiveExtractorTests
{
    private static string[] Volumes() => [.. Directory.GetFiles(Path.GetDirectoryName(Fixtures.ArchivePath("split.7z.001"))!, "split.7z.*").Order()];

    [Fact]
    public void ZipEntriesCannotEscapeTheFolder()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("evil.zip");
        File.WriteAllBytes(archive, Fixtures.Zip(("ok.txt", "x"u8.ToArray()), ("../evil.txt", "x"u8.ToArray())));
        var target = dir.Combine("out", "inner");

        Assert.Throws<InvalidDataException>(() => ArchiveExtractor.Extract(ArchiveFormat.Zip, [archive], target, null, default));

        Assert.False(File.Exists(dir.Combine("out", "evil.txt")));
        Assert.False(File.Exists(dir.Combine("evil.txt")));
    }

    [Fact]
    public void AbsolutePathsInAnArchiveAreRejected()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("abs.zip");
        File.WriteAllBytes(archive, Fixtures.Zip(("/tmp/abs-evil.txt", "x"u8.ToArray())));
        // A leading slash is dropped like in tar; the file must land inside the folder.
        var files = ArchiveExtractor.Extract(ArchiveFormat.Zip, [archive], dir.Combine("out"), null, default);
        Assert.Equal(["tmp/abs-evil.txt"], files.Select(f => f.Path));
        Assert.True(File.Exists(dir.Combine("out", "tmp", "abs-evil.txt")));
    }

    [Fact]
    public void SevenZipListsFilesWithSizesAndHashes()
    {
        using var dir = new TempDir();
        var files = ArchiveExtractor.Extract(ArchiveFormat.SevenZip, [Fixtures.ArchivePath("sample.7z")], dir.Combine("out"), null, default);

        var data = files.Single(f => f.Path == "sample-root/sub/data.bin");
        Assert.Equal(900, data.Size);
        Assert.Equal(Fixtures.Sha256(File.ReadAllBytes(dir.Combine("out", "sample-root", "sub", "data.bin"))), data.Sha256);
    }

    [Fact]
    public void SevenZipKeepsUnixModesAndSymbolicLinksThatStayInside()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var dir = new TempDir();
        var files = ArchiveExtractor.Extract(ArchiveFormat.SevenZip, [Fixtures.ArchivePath("sample.7z")], dir.Combine("out"), null, default);

        Assert.True(File.GetUnixFileMode(dir.Combine("out", "sample-root", "run")).HasFlag(UnixFileMode.UserExecute));
        Assert.False(File.GetUnixFileMode(dir.Combine("out", "sample-root", "readme.txt")).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal("readme.txt", new FileInfo(dir.Combine("out", "sample-root", "link-ok")).LinkTarget);
        Assert.Null(new FileInfo(dir.Combine("out", "sample-root", "link-out")).LinkTarget);
        Assert.False(File.Exists(dir.Combine("out", "sample-root", "link-out")));
        Assert.DoesNotContain(files, f => f.Path.EndsWith("link-ok", StringComparison.Ordinal));
    }

    [Fact]
    public void SplitSevenZipVolumesReadAsOneArchive()
    {
        using var dir = new TempDir();
        var progress = new List<(long Done, long Total)>();
        var files = ArchiveExtractor.Extract(ArchiveFormat.SevenZip, Volumes(), dir.Combine("out"), (d, t) => progress.Add((d, t)), default);

        Assert.Equal(3, files.Count);
        Assert.Equal(Volumes().Sum(v => new FileInfo(v).Length), progress[^1].Total);
        Assert.True(progress[^1].Done <= progress[^1].Total);
    }

    [Fact]
    public void VolumeStreamSeeksAcrossVolumes()
    {
        var volumes = Volumes();
        var whole = volumes.SelectMany(File.ReadAllBytes).ToArray();
        using var stream = new VolumeStream(volumes);
        Assert.Equal(whole.Length, stream.Length);

        var buffer = new byte[50];
        stream.Seek(380, SeekOrigin.Begin);
        Assert.Equal(50, stream.Read(buffer, 0, 50));
        Assert.Equal(whole[380..430], buffer);
        stream.Seek(-10, SeekOrigin.End);
        Assert.Equal(10, stream.Read(buffer, 0, 50));
        Assert.Equal(whole[^10..], buffer[..10]);
    }

    [Fact]
    public void TarBz2KeepsRelativeLinksInsideAndDropsLinksThatLeave()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var dir = new TempDir();
        var files = ArchiveExtractor.Extract(ArchiveFormat.TarBz2, [Fixtures.ArchivePath("sample.tar.bz2")], dir.Combine("out"), null, default);

        Assert.Contains(files, f => f.Path == "sample-root/readme.txt");
        Assert.Equal("readme.txt", new FileInfo(dir.Combine("out", "sample-root", "link-ok")).LinkTarget);
        Assert.False(File.Exists(dir.Combine("out", "sample-root", "link-out")) || new FileInfo(dir.Combine("out", "sample-root", "link-out")).LinkTarget is not null);
        Assert.True(File.GetUnixFileMode(dir.Combine("out", "sample-root", "run")).HasFlag(UnixFileMode.UserExecute));
        Assert.False(File.GetUnixFileMode(dir.Combine("out", "sample-root", "readme.txt")).HasFlag(UnixFileMode.UserExecute));
    }
}
