using DiffTTS.Core.Updates;

namespace DiffTTS.Tests;

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("0.2.0", "0.1.0", true)]
    [InlineData("v0.1.1", "0.1.0", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.1.0-beta1", true)]
    [InlineData("0.1.0-beta2", "0.1.0-beta1", true)]
    [InlineData("0.1.0-beta1", "0.1.0", false)]
    [InlineData("0.10.0", "0.9.0", true)]
    [InlineData("1.0.0", "0.1.0+abc123", true)]
    [InlineData("nonsense", "0.1.0", false)]
    public void ComparesVersions(string candidate, string current, bool newer) => Assert.Equal(newer, UpdateChecker.IsNewer(candidate, current));

    private const string Releases = """
        [
          {"tag_name":"v0.3.0-beta1","prerelease":true,"draft":false,"html_url":"https://x/0.3.0-beta1","body":"beta","assets":[]},
          {"tag_name":"v0.2.0","prerelease":false,"draft":false,"html_url":"https://x/0.2.0","body":"notes","assets":[
            {"name":"DiffTTS-v0.2.0-win-x64.zip","browser_download_url":"https://x/win.zip"},
            {"name":"DiffTTS-v0.2.0-win-x64-cuda.zip","browser_download_url":"https://x/cuda.zip"},
            {"name":"DiffTTS-v0.2.0-linux-x64.tar.gz","browser_download_url":"https://x/linux.tgz"}]},
          {"tag_name":"v0.1.0","prerelease":false,"draft":false,"html_url":"https://x/0.1.0","assets":[]},
          {"tag_name":"v9.9.9","prerelease":false,"draft":true,"html_url":"https://x/draft","assets":[]}
        ]
        """;

    [Fact]
    public void PicksTheNewestStableReleaseAndItsPlatformArchive()
    {
        var update = UpdateChecker.Pick(Releases, "0.1.0", "linux-x64", includePrereleases: false);
        Assert.NotNull(update);
        Assert.Equal("0.2.0", update.Version);
        Assert.Equal("https://x/linux.tgz", update.AssetUrl);
        Assert.Equal("notes", update.Notes);
    }

    [Fact]
    public void PrereleasesAreOfferedOnlyWhenAsked()
    {
        Assert.Equal("0.3.0-beta1", UpdateChecker.Pick(Releases, "0.1.0", "win-x64", includePrereleases: true)!.Version);
        Assert.Null(UpdateChecker.Pick(Releases, "0.2.0", "win-x64", includePrereleases: false));
    }
}
