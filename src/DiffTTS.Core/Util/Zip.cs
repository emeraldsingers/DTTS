using System.IO.Compression;
using System.Text;

namespace DiffTTS.Core.Util;

/// <summary>Reads single entries from a zip archive held in memory. Replaces OpenUtau's SharpCompress-based helper.</summary>
public static class Zip
{
    public static string[]? ExtractText(byte[] data, string key)
    {
        var bytes = ExtractBytes(data, key);
        if (bytes is null)
        {
            return null;
        }
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }
        return [.. lines];
    }

    public static byte[]? ExtractBytes(byte[] data, string key)
    {
        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        var entry = archive.GetEntry(key);
        if (entry is null)
        {
            return null;
        }
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
