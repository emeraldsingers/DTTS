namespace DiffTTS.Core.Audio;

public static class Wav
{
    /// <summary>Writes mono 16-bit PCM. Samples are clipped to [-1, 1].</summary>
    public static void WriteMono16(string path, float[] samples, int sampleRate)
    {
        using var writer = new BinaryWriter(File.Create(path));
        var dataBytes = samples.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var s in samples)
        {
            writer.Write((short)Math.Round(Math.Clamp(s, -1f, 1f) * short.MaxValue));
        }
    }
}
