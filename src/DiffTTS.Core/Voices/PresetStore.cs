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

    private static string FileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).ToHashSet();
        var safe = new string([.. name.Select(c => invalid.Contains(c) ? '_' : c)]).Trim();
        return safe.Length == 0 ? "voice" : safe;
    }
}
