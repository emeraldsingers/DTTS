namespace DiffTTS.Core.Voices;

/// <summary>Folder of voice presets (one JSON file per voice).</summary>
public sealed class PresetStore(string directory)
{
    public string Directory { get; } = directory;

    /// <summary>DIFFTTS_HOME/voices if set, else voices/ next to the executable (portable, like OpenUtau).</summary>
    public static PresetStore Default()
    {
        var home = Environment.GetEnvironmentVariable("DIFFTTS_HOME") ?? AppContext.BaseDirectory;
        return new PresetStore(Path.Combine(home, "voices"));
    }

    public IEnumerable<string> Names() =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.EnumerateFiles(Directory, "*.json").Select(p => Path.GetFileNameWithoutExtension(p)!).Order(StringComparer.OrdinalIgnoreCase)
            : [];

    public string PathFor(string name) => Path.Combine(Directory, FileName(name) + ".json");

    /// <summary>Loads by name from the store, or from a path to a .json file.</summary>
    public VoicePreset Load(string nameOrPath) =>
        VoicePreset.Load(File.Exists(nameOrPath) ? nameOrPath : PathFor(nameOrPath));

    public string Save(VoicePreset preset)
    {
        var path = PathFor(preset.Name);
        preset.Save(path);
        return path;
    }

    /// <summary>Deletes the preset file of a voice (the voicebank it points to is never touched). False when there was none.</summary>
    public bool Delete(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path))
        {
            return false;
        }
        File.Delete(path);
        return true;
    }

    /// <summary>Saves the preset under its new name and removes the old file. Throws when another preset already has the new name.</summary>
    public string Rename(VoicePreset preset, string newName)
    {
        var oldPath = PathFor(preset.Name);
        var newPath = PathFor(newName);
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) && File.Exists(newPath))
        {
            throw new IOException($"A voice named \"{newName}\" already exists.");
        }
        var renamed = preset with { Name = newName };
        renamed.Save(newPath);
        if (!string.Equals(oldPath, newPath, StringComparison.Ordinal) && File.Exists(oldPath))
        {
            File.Delete(oldPath);
        }
        return newPath;
    }

    private static string FileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).ToHashSet();
        var safe = new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
        return safe.Length == 0 ? "voice" : safe;
    }
}
