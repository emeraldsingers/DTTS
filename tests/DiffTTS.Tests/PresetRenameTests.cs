using DiffTTS.Core.Voices;

namespace DiffTTS.Tests;

public class PresetRenameTests
{
    private static VoicePreset Preset(string name) => new() { Name = name, Models = new PresetModels { Acoustic = "/x/dsconfig.yaml" }, IconPath = "/img/icon.png" };

    [Fact]
    public void RenameMovesThePresetAndKeepsItsIcon()
    {
        var store = new PresetStore(Directory.CreateTempSubdirectory("difftts-rename").FullName);
        store.Save(Preset("Old"));
        store.Rename(Preset("Old"), "New");
        Assert.Equal(["New"], store.Names());
        var loaded = store.Load("New");
        Assert.Equal("New", loaded.Name);
        Assert.Equal("/img/icon.png", loaded.IconPath);
    }

    [Fact]
    public void RenameRefusesAnExistingName()
    {
        var store = new PresetStore(Directory.CreateTempSubdirectory("difftts-rename").FullName);
        store.Save(Preset("A"));
        store.Save(Preset("B"));
        Assert.Throws<IOException>(() => store.Rename(Preset("A"), "B"));
        Assert.Equal(["A", "B"], store.Names());
    }

    [Fact]
    public void FormerNamesSurviveSavingSoOldScriptsFindTheVoice()
    {
        var store = new PresetStore(Directory.CreateTempSubdirectory("difftts-rename").FullName);
        var renamed = Preset("New") with { FormerNames = ["Old", "Older"] };
        store.Save(renamed);
        Assert.Equal(["Old", "Older"], store.Load("New").FormerNames);
    }

    [Fact]
    public void DeleteRemovesOnlyThePresetFile()
    {
        var store = new PresetStore(Directory.CreateTempSubdirectory("difftts-rename").FullName);
        store.Save(Preset("A"));
        Assert.True(store.Delete("A"));
        Assert.False(store.Delete("A"));
        Assert.Empty(store.Names());
    }
}
