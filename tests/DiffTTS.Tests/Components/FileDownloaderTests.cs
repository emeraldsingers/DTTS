using DiffTTS.Core.Components;

namespace DiffTTS.Tests.Components;

public class FileDownloaderTests
{
    private const string Url = "https://files.test/blob.bin";

    private static FileDownloader Downloader(FakeServer server) => new(server.Client()) { RetryDelay = TimeSpan.Zero };

    [Fact]
    public async Task DownloadsAndChecksSha256()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(3_000_000);
        var server = new FakeServer { Files = { [Url] = data } };
        var sha = await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, Fixtures.Sha256(data), null, default);
        Assert.Equal(Fixtures.Sha256(data), sha);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("blob.bin")));
        Assert.False(File.Exists(dir.Combine("blob.bin.part")));
    }

    [Fact]
    public async Task WrongHashFailsAndLeavesNoFile()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(1000);
        var server = new FakeServer { Files = { [Url] = data } };
        await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, new string('0', 64), null, default));
        Assert.False(File.Exists(dir.Combine("blob.bin")));
        Assert.False(File.Exists(dir.Combine("blob.bin.part")));
    }

    [Fact]
    public async Task AnUnknownSizeIsNotCheckedAndAPartialFileStartsOver()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(500_000);
        var server = new FakeServer { Files = { [Url] = data } };
        File.WriteAllBytes(dir.Combine("blob.bin.part"), [1, 2, 3]);

        var sha = await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), 0, null, null, default);

        Assert.Equal(Fixtures.Sha256(data), sha);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("blob.bin")));
        Assert.Equal([null], server.RangeStarts.Distinct().ToArray());
    }

    [Fact]
    public async Task WrongSizeFails()
    {
        using var dir = new TempDir();
        var server = new FakeServer { Files = { [Url] = Fixtures.Bytes(1000) } };
        await Assert.ThrowsAsync<InvalidDataException>(() => Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), 999, null, null, default));
        Assert.False(File.Exists(dir.Combine("blob.bin")));
    }

    [Fact]
    public async Task ResumesAPartialFileWithARangeRequest()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(2_500_000);
        File.WriteAllBytes(dir.Combine("blob.bin.part"), data[..1_000_000]);
        var server = new FakeServer { Files = { [Url] = data } };
        var sha = await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, Fixtures.Sha256(data), null, default);
        Assert.Equal([1_000_000L], server.RangeStarts.Select(r => r!.Value));
        Assert.Equal(Fixtures.Sha256(data), sha);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("blob.bin")));
    }

    [Fact]
    public async Task ServerThatIgnoresRangeRestartsFromTheBeginning()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(1_200_000);
        File.WriteAllBytes(dir.Combine("blob.bin.part"), data[..500_000]);
        var server = new FakeServer { Files = { [Url] = data }, IgnoreRange = true };
        await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, Fixtures.Sha256(data), null, default);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("blob.bin")));
    }

    [Fact]
    public async Task ADroppedConnectionIsRetriedFromWhereItStopped()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(3_000_000);
        var server = new FakeServer { Files = { [Url] = data }, FailAfterBytes = 1_100_000 };
        await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, Fixtures.Sha256(data), null, default);
        Assert.Equal(2, server.Requests.Count);
        Assert.NotNull(server.RangeStarts[1]);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("blob.bin")));
    }

    [Fact]
    public async Task AFinishedVerifiedFileIsNotDownloadedAgain()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(5000);
        File.WriteAllBytes(dir.Combine("blob.bin"), data);
        var server = new FakeServer();
        await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, Fixtures.Sha256(data), null, default);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task ACorruptFileOfTheRightSizeIsReplaced()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(5000);
        File.WriteAllBytes(dir.Combine("blob.bin"), Fixtures.Bytes(5000, seed: 99));
        var server = new FakeServer { Files = { [Url] = data } };
        await Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, Fixtures.Sha256(data), null, default);
        Assert.Equal(data, File.ReadAllBytes(dir.Combine("blob.bin")));
    }

    [Fact]
    public async Task CancellationStopsAndKeepsThePartialFile()
    {
        using var dir = new TempDir();
        var data = Fixtures.Bytes(4_000_000);
        var server = new FakeServer { Files = { [Url] = data } };
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Downloader(server).DownloadAsync(Url, dir.Combine("blob.bin"), data.Length, null,
            (bytes, verifying) =>
            {
                if (bytes > 500_000)
                {
                    cts.Cancel();
                }
            }, cts.Token));
        Assert.False(File.Exists(dir.Combine("blob.bin")));
        Assert.True(File.Exists(dir.Combine("blob.bin.part")));
    }
}
