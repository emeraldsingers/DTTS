using DiffTTS.Core.Components;

namespace DiffTTS.Tests.Components;

public class ComponentManifestTests
{
    [Fact]
    public void BuiltInManifestLoadsAndEveryComponentIsComplete()
    {
        var manifest = ComponentManifest.Load();
        Assert.NotEmpty(manifest.Components);
        foreach (var c in manifest.Components)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.License.Name), c.Id);
            Assert.StartsWith("https://", c.License.Url, StringComparison.Ordinal);
            Assert.NotEmpty(c.Markers);
            Assert.NotEmpty(c.Settings);
            Assert.True(c.DownloadBytes() > 0, c.Id);
            Assert.All(c.Steps.SelectMany(s => s.Files), f => Assert.StartsWith("https://", f.Url, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void RecommendedSetCoversEverySystemWithOneEngineAndPullsInItsRequirements()
    {
        var manifest = ComponentManifest.Load();
        var recommended = manifest.Components.Where(c => c.Recommended).ToList();
        Assert.Contains(recommended, c => c.Id == "rmvpe");
        Assert.All(recommended.SelectMany(c => c.Requires), id => Assert.Contains(recommended, c => c.Id == id));
        foreach (var platform in new[] { "linux-x64", "win-x64" })
        {
            Assert.Single(recommended, c => c.Group == "voicevox" && c.Platforms.Contains(platform));
        }
    }

    [Fact]
    public void BuiltInManifestHasTheRequiredComponents()
    {
        var manifest = ComponentManifest.Load();
        string[] expected =
        [
            "rmvpe", "piper-ru-denis", "piper-ru-irina", "piper-en-lessac", "piper-zh-huayan", "kokoro-int8-multi-lang",
            "qwen3-0.6b-customvoice", "qwen3-1.7b-customvoice", "qwen3-0.6b-base",
            "voicevox-linux-cpu", "voicevox-windows-cpu", "voicevox-windows-directml", "voicevox-windows-cuda",
            "mfa-engine", "mfa-model-ru", "mfa-model-en", "mfa-model-ja", "mfa-model-zh",
        ];
        Assert.All(expected, id => Assert.NotNull(manifest.Find(id)));
        Assert.All(manifest.Components.Where(c => c.Id.StartsWith("qwen3-", StringComparison.Ordinal)), c => Assert.Equal("Apache-2.0", c.License.Name));
        Assert.Contains("voicevox-linux-cpu", manifest.Components.Where(c => c.Platforms.Contains("linux-x64")).Select(c => c.Id));
        Assert.DoesNotContain("voicevox-windows-cpu", manifest.Components.Where(c => c.Platforms.Contains("linux-x64")).Select(c => c.Id));
    }

    [Fact]
    public void RmvpeIsPublishedWithoutALicenseAndSaysSo()
    {
        var rmvpe = ComponentManifest.Load().Get("rmvpe");
        Assert.Contains("No license", rmvpe.License.Name, StringComparison.Ordinal);
        Assert.NotNull(rmvpe.License.Notice);
        Assert.Equal("rmvpe", rmvpe.Settings.Single().Field);
    }

    [Fact]
    public void QwenSizesAreAlternativesInOneGroupInsideTheTtsModelFolder()
    {
        var qwen = ComponentManifest.Load().Components.Where(c => c.Id.StartsWith("qwen3-", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, qwen.Count);
        Assert.All(qwen, c =>
        {
            Assert.Equal("qwen3-tts", c.Group);
            Assert.StartsWith("qwen3-tts/", c.TargetPath, StringComparison.Ordinal);
            Assert.Equal(StepType.HuggingFace, c.Steps.Single().Type);
            Assert.Equal(BindingMode.Add, c.Settings.Single().Mode);
        });
        Assert.Equal("qwen3-tts/0.6b-customvoice", ComponentManifest.Load().Get("qwen3-0.6b-customvoice").TargetPath);
    }

    [Fact]
    public void MfaModelsRequireTheEngine()
    {
        var manifest = ComponentManifest.Load();
        Assert.All(["ru", "en", "ja", "zh"], lang =>
        {
            var model = manifest.Get($"mfa-model-{lang}");
            Assert.Equal(["mfa-engine"], model.Requires);
            Assert.Equal(("mfaAcoustic", lang), (model.Settings.Single().Field, model.Settings.Single().Key));
        });
    }

    [Fact]
    public void ArchivesThatPublishAHashCarryIt()
    {
        var manifest = ComponentManifest.Load();
        // Hugging Face lists its hashes at install time; everything fetched from fixed URLs must be pinned.
        foreach (var file in manifest.Components.SelectMany(c => c.Steps).Where(s => s.Type != StepType.HuggingFace).SelectMany(s => s.Files))
        {
            Assert.NotNull(file.Sha256);
            Assert.True(file.Size > 0);
        }
    }

    [Fact]
    public void SileroModelNeedsTheRuntimeIsMitAndFetchedFromAPinnedCommit()
    {
        var manifest = ComponentManifest.Load();
        Assert.Equal(["silero-runtime"], manifest.Get("silero-v5-cis-base").Requires);
        Assert.False(manifest.Get("silero-v5-cis-base").Recommended);
        Assert.StartsWith("MIT", manifest.Get("silero-v5-cis-base").License.Name, StringComparison.Ordinal);
        Assert.Matches("/resolve/[0-9a-f]{40}/", manifest.Get("silero-v5-cis-base").Steps[0].Files[0].Url);
    }

    [Theory]
    [InlineData("""{"version":1,"components":[{"id":"a","title":"A","license":{"name":"x","url":"https://x.test"},"requires":["missing"]}]}""")]
    [InlineData("""{"version":1,"components":[{"id":"a","title":"A","license":{"name":"x","url":"https://x.test"}},{"id":"A","title":"B","license":{"name":"x","url":"https://x.test"}}]}""")]
    [InlineData("""{"version":1,"components":[{"id":"a","title":"A","target":"../escape","license":{"name":"x","url":"https://x.test"}}]}""")]
    [InlineData("""{"version":1,"components":[{"id":"a","title":"A","license":{"name":"x","url":"https://x.test"},"steps":[{"type":"files","files":[{"url":"http://plain.test/a","size":1,"path":"a"}]}]}]}""")]
    [InlineData("""{"version":1,"components":[{"id":"a","title":"A","license":{"name":"x","url":"https://x.test"},"steps":[{"type":"files","files":[{"url":"https://x.test/a","size":1,"path":"a","sha256":"xyz"}]}]}]}""")]
    [InlineData("""{"version":1,"components":[{"id":"a","title":"A","license":{"name":"x","url":"https://x.test"},"steps":[{"type":"archive","files":[{"url":"https://x.test/a","size":1}]}]}]}""")]
    [InlineData("""{"version":9,"components":[]}""")]
    [InlineData("{ not json")]
    public void MalformedManifestsAreRejected(string json) => Assert.Throws<InvalidDataException>(() => ComponentManifest.Parse(json));

    [Fact]
    public void ParsesStepsAndBindings()
    {
        var manifest = ComponentManifest.Parse("""
            {"version":1,"components":[{"id":"x","title":"X","kind":"engine","license":{"name":"MIT","url":"https://x.test"},
              "platforms":["linux-x64"],"markers":["run"],
              "steps":[{"type":"archive","format":"tar.bz2","stripRoot":true,"files":[{"url":"https://x.test/x.tar.bz2","size":10,"sha256":"%HASH%"}]},{"type":"files","os":"windows","files":[{"url":"https://x.test/y","size":1,"path":"y"}]}],
              "settings":[{"field":"ttsModels","path":"..","mode":"add"}]}]}
            """.Replace("%HASH%", new string('a', 64), StringComparison.Ordinal));
        var x = manifest.Get("X");
        Assert.Equal(ComponentKind.Engine, x.Kind);
        Assert.Equal(ArchiveFormat.TarBz2, x.Steps[0].Format);
        Assert.True(x.Steps[0].StripRoot);
        Assert.Equal(BindingMode.Add, x.Settings[0].Mode);
        Assert.Equal("x", x.TargetPath);
        // The windows-only step does not count on other systems.
        Assert.Equal(OperatingSystem.IsWindows() ? 11 : 10, x.DownloadBytes());
    }

    [Fact]
    public void SupertonicIsAnOptionalHuggingFaceModelThatRegistersItsFolderAsTtsModels()
    {
        var component = ComponentManifest.Load().Get("supertonic-3");
        Assert.Equal("supertonic", component.Group);
        Assert.Equal("supertonic/supertonic-3", component.TargetPath);
        Assert.False(component.Recommended);
        Assert.Equal("OpenRAIL-M", component.License.Name);
        Assert.Contains("ja", component.Languages);
        Assert.Equal("ttsModels", Assert.Single(component.Settings).Field);
        Assert.Contains("onnx/vector_estimator.onnx", component.Markers);
        Assert.Equal("Supertone/supertonic-3", Assert.Single(component.Steps).Repo);
    }
}
