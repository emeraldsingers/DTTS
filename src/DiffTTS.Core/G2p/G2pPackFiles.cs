namespace DiffTTS.Core.G2p;

/// <summary>Locates OpenUtau G2P packs (g2p-*.zip) on disk.</summary>
public static class G2pPackFiles
{
    /// <summary>Folder with the packs. Defaults to "g2p" next to the executable.</summary>
    public static string Directory { get; set; } = Path.Combine(AppContext.BaseDirectory, "g2p");

    public static byte[] Read(string fileName)
    {
        var path = Path.Combine(Directory, fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"G2P pack {fileName} not found in {Directory}. Run tools/fetch_g2p.py or reinstall the app.", path);
        }
        return File.ReadAllBytes(path);
    }
}
