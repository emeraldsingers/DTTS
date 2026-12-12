using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using DiffTTS.Core.Updates;

namespace DiffTTS.Tests;

public sealed class UpdateInstallerTests
{
    private const string AppcastXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0" xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
        <channel><title>DiffTTS</title>
        <item><title>DiffTTS 0.2.0</title><link>https://github.com/emeraldsingers/DTTS/releases/tag/v0.2.0</link>
        <enclosure url="https://github.com/emeraldsingers/DTTS/releases/download/v0.2.0/DiffTTS-v0.2.0-linux-x64.tar.gz" length="1234" type="application/octet-stream" sparkle:version="0.2.0" sparkle:os="linux" sha256="ABCDEF" />
        </item></channel></rss>
        """;

    [Fact]
    public void ReadsTheAppcastOfARelease()
    {
        var update = Appcast.Parse(AppcastXml)!;
        Assert.Equal("0.2.0", update.Version);
        Assert.Equal("https://github.com/emeraldsingers/DTTS/releases/tag/v0.2.0", update.PageUrl);
        Assert.EndsWith("linux-x64.tar.gz", update.AssetUrl, StringComparison.Ordinal);
        Assert.Equal(1234, update.Size);
        Assert.Equal("abcdef", update.Sha256);
        Assert.True(update.CanInstall);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<rss><channel></channel></rss>")]
    [InlineData("not xml")]
    public void UnreadableAppcastsGiveNothing(string xml) => Assert.Null(Appcast.Parse(xml));

    [Fact]
    public void ScriptWaitsForTheAppCopiesOverTheFolderAndRestarts()
    {
        var sh = UpdateInstaller.BuildScript(false, 4242, "/tmp/u/files/linux-x64", "/opt/dtts app", "/opt/dtts app/DiffTTS", "/tmp/u");
        Assert.Contains("kill -0 4242", sh, StringComparison.Ordinal);
        Assert.Contains("cp -a '/tmp/u/files/linux-x64/.' '/opt/dtts app'", sh, StringComparison.Ordinal);
        Assert.Contains("'/opt/dtts app/DiffTTS' >/dev/null 2>&1 &", sh, StringComparison.Ordinal);
        Assert.DoesNotContain("rm -rf '/opt", sh, StringComparison.Ordinal);
        var cmd = UpdateInstaller.BuildScript(true, 4242, @"C:\Temp\u\files", @"C:\Apps\DiffTTS", @"C:\Apps\DiffTTS\DiffTTS.exe", @"C:\Temp\u");
        Assert.Contains("xcopy \"C:\\Temp\\u\\files\\*\" \"C:\\Apps\\DiffTTS\\\" /E /Y /I /Q", cmd, StringComparison.Ordinal);
        Assert.Contains("start \"\" \"C:\\Apps\\DiffTTS\\DiffTTS.exe\"", cmd, StringComparison.Ordinal);
    }

    private static (string Url, string Sha, long Size, HttpListener Server) Serve(byte[] archive, string name)
    {
        var port = new Random().Next(20000, 40000);
        var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                try
                {
                    var context = await server.GetContextAsync();
                    context.Response.ContentLength64 = archive.Length;
                    await context.Response.OutputStream.WriteAsync(archive);
                    context.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
            }
        });
        return ($"http://127.0.0.1:{port}/{name}", Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant(), archive.Length, server);
    }

    private static byte[] TarGz(string root)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip, leaveOpen: true))
        {
            foreach (var file in new[] { "DiffTTS", "DiffTTS.exe", "DiffTTS.dll", "data/x.txt" })
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, $"{root}/{file}") { DataStream = new MemoryStream("x"u8.ToArray()), Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute });
            }
        }
        return buffer.ToArray();
    }

    [Fact]
    public async Task DownloadsChecksAndUnpacksAnArchiveWithOneTopFolder()
    {
        var (url, sha, size, server) = Serve(TarGz("linux-x64"), "DiffTTS-v0.2.0-linux-x64.tar.gz");
        try
        {
            var work = Path.Combine(Directory.CreateTempSubdirectory("difftts-upd").FullName, "w");
            var update = new UpdateInfo("0.2.0", "", url, "", sha, size);
            var staged = await UpdateInstaller.PrepareAsync(update, null, CancellationToken.None, work);
            Assert.True(File.Exists(Path.Combine(staged, OperatingSystem.IsWindows() ? "DiffTTS.exe" : "DiffTTS")));
            Assert.True(File.Exists(Path.Combine(staged, "data", "x.txt")));
            Assert.Equal("linux-x64", Path.GetFileName(staged));
        }
        finally
        {
            server.Close();
        }
    }

    [Fact]
    public async Task AWrongChecksumStopsTheUpdate()
    {
        var (url, _, size, server) = Serve(TarGz("linux-x64"), "DiffTTS-v0.2.0-linux-x64.tar.gz");
        try
        {
            var update = new UpdateInfo("0.2.0", "", url, "", new string('0', 64), size);
            await Assert.ThrowsAnyAsync<Exception>(() => UpdateInstaller.PrepareAsync(update, null, CancellationToken.None, Path.Combine(Directory.CreateTempSubdirectory("difftts-upd").FullName, "w")));
        }
        finally
        {
            server.Close();
        }
    }

    [Fact]
    public async Task AnArchiveWithoutTheAppIsRefused()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open());
            writer.Write("nothing");
        }
        var bytes = buffer.ToArray();
        var (url, sha, size, server) = Serve(bytes, "DiffTTS-v0.2.0-win-x64.zip");
        try
        {
            var update = new UpdateInfo("0.2.0", "", url, "", sha, size);
            await Assert.ThrowsAsync<InvalidDataException>(() => UpdateInstaller.PrepareAsync(update, null, CancellationToken.None, Path.Combine(Directory.CreateTempSubdirectory("difftts-upd").FullName, "w")));
        }
        finally
        {
            server.Close();
        }
    }
}
