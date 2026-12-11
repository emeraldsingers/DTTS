namespace DiffTTS.Core.Audio;

public sealed record TtsWave(float[] Samples, int SampleRate);

public static class Wav
{
    /// <summary>Reads a PCM (16/24/32-bit) or float WAV; multi-channel audio is mixed to mono.</summary>
    public static TtsWave Read(Stream stream)
    {
        using var reader = new BinaryReader(stream);
        if (new string(reader.ReadChars(4)) != "RIFF")
        {
            throw new InvalidDataException("Not a RIFF/WAVE file.");
        }
        reader.ReadInt32();
        reader.ReadChars(4);
        short format = 1, channels = 1, bits = 16;
        var sampleRate = 0;
        while (true)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadInt32();
            if (id == "fmt ")
            {
                format = reader.ReadInt16();
                channels = reader.ReadInt16();
                sampleRate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
                reader.ReadBytes(size - 16);
            }
            else if (id == "data")
            {
                var bytes = reader.ReadBytes(size);
                var frameCount = bytes.Length / (bits / 8) / channels;
                var samples = new float[frameCount];
                for (var i = 0; i < frameCount; i++)
                {
                    var sum = 0f;
                    for (var c = 0; c < channels; c++)
                    {
                        var at = (i * channels + c) * (bits / 8);
                        sum += (format, bits) switch
                        {
                            (3, 32) => BitConverter.ToSingle(bytes, at),
                            (_, 16) => BitConverter.ToInt16(bytes, at) / 32768f,
                            (_, 24) => (bytes[at] | bytes[at + 1] << 8 | (sbyte)bytes[at + 2] << 16) / 8388608f,
                            (_, 32) => BitConverter.ToInt32(bytes, at) / 2147483648f,
                            _ => throw new NotSupportedException($"WAV format {format} with {bits} bits is not supported."),
                        };
                    }
                    samples[i] = sum / channels;
                }
                return new TtsWave(samples, sampleRate);
            }
            else
            {
                reader.ReadBytes(size + (size & 1));
            }
        }
    }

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
