using DiffTTS.Core.DiffSinger;
using DiffTTS.Core.Util;

namespace DiffTTS.Tests;

public class DiffSingerCoreTests
{
    [Fact]
    public void DurationsMsToFramesKeepsCumulativeRounding()
    {
        var frameMs = 1000.0 * 512 / 44100;
        var frames = DsTimeline.DurationsMsToFrames(Enumerable.Repeat(frameMs / 3, 9), frameMs);
        Assert.Equal(3, frames.Sum());
        Assert.All(frames, f => Assert.InRange(f, 0, 1));
    }

    [Fact]
    public void DurationsMsToFramesRejectsNegative()
    {
        Assert.Throws<InvalidDataException>(() => DsTimeline.DurationsMsToFrames([10, -1], 11.6));
    }

    [Fact]
    public void PhraseIsPaddedWithEightSpFramesOnEachSide()
    {
        var phrase = DsPhrase.FromMilliseconds([("a", 100), ("b", 100)], 1000.0 * 512 / 44100, 60);
        Assert.Equal(4, phrase.Segments.Count);
        Assert.Equal(new DsSegment("SP", 8), phrase.Segments[0]);
        Assert.Equal("SP", phrase.Segments[^1].Phoneme);
        Assert.Equal(phrase.TotalFrames, phrase.PitchMidi.Length);
    }

    [Theory]
    [InlineData("embeds/emerald_Power", "emerald_power")]
    [InlineData("Emerald_Power.emb", "emerald_power")]
    [InlineData("embeds\\Keigo_Normal", "keigo_normal")]
    public void SpeakerKeyIgnoresFolderCaseAndExtension(string name, string key)
    {
        Assert.Equal(key, SpeakerTable.Key(name));
    }

    [Fact]
    public void SpeedupDividesThousand()
    {
        Assert.Equal(50, DsTimeline.SpeedupForSteps(20));
        Assert.Equal(125, DsTimeline.SpeedupForSteps(7));
        Assert.Equal(1, DsTimeline.SpeedupForSteps(2000));
    }

    [Fact]
    public void PathResolverMatchesSegmentsCaseInsensitively()
    {
        var root = Directory.CreateTempSubdirectory("difftts");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Embeds"));
            File.WriteAllText(Path.Combine(root.FullName, "Embeds", "Emerald_Power.emb"), "");
            var resolved = PathResolver.Resolve(Path.Combine(root.FullName, "sub", ".."), "embeds/emerald_Power.emb");
            // Case-insensitive file systems (Windows) find the path as written, so only the target must match.
            Assert.Equal(Path.Combine(root.FullName, "Embeds", "Emerald_Power.emb"), resolved, ignoreCase: OperatingSystem.IsWindows());
            Assert.True(File.Exists(resolved));
            Assert.Null(PathResolver.Resolve(root.FullName, "embeds/missing.emb"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("tension", 3f, 40f, 5f)]
    [InlineData("tension", 3f, 400f, 10f)]
    [InlineData("voicing", -20f, 100f, -20f)]
    public void VarianceDeltaMatchesOpenUtau(string variance, float predicted, float user, float expected)
    {
        var (abbr, _) = Curves.UserCurveFor(variance);
        Assert.Equal(expected, Curves.ApplyVarianceDelta(abbr, predicted, user), 4);
    }
}
