using DiffTTS.Core.Util;

namespace DiffTTS.Core.DiffSinger;

/// <summary>Speaker embeddings (*.emb: hidden_size little-endian float32 values, no header) declared in one dsconfig.yaml.</summary>
public sealed class SpeakerTable
{
    private SpeakerTable(IReadOnlyList<string> names, IReadOnlyList<float[]> embeds, int hiddenSize)
    {
        Names = names;
        Embeds = embeds;
        HiddenSize = hiddenSize;
    }

    /// <summary>Speaker entries exactly as written in dsconfig.yaml (paths without ".emb").</summary>
    public IReadOnlyList<string> Names { get; }
    public IReadOnlyList<float[]> Embeds { get; }
    public int HiddenSize { get; }

    public static SpeakerTable Load(string configDir, IReadOnlyList<string> speakers, int hiddenSize)
    {
        var embeds = new List<float[]>();
        foreach (var speaker in speakers)
        {
            var path = PathResolver.ResolveOrThrow(configDir, speaker + ".emb", "Speaker embedding");
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length != hiddenSize * sizeof(float))
            {
                throw new InvalidDataException($"{path}: expected {hiddenSize * sizeof(float)} bytes (hidden_size {hiddenSize}), got {bytes.Length}.");
            }
            var embed = new float[hiddenSize];
            Buffer.BlockCopy(bytes, 0, embed, 0, bytes.Length);
            embeds.Add(embed);
        }
        return new SpeakerTable([.. speakers], embeds, hiddenSize);
    }

    /// <summary>Normalized speaker name used to match speakers across models: last path segment, no ".emb", lower case.</summary>
    public static string Key(string name)
    {
        var last = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? name;
        if (last.EndsWith(".emb", StringComparison.OrdinalIgnoreCase))
        {
            last = last[..^4];
        }
        return last.ToLowerInvariant();
    }

    /// <summary>Index of a speaker: exact entry, then same normalized key. Returns -1 when absent.</summary>
    public int IndexOf(string name)
    {
        for (var i = 0; i < Names.Count; i++)
        {
            if (Names[i] == name)
            {
                return i;
            }
        }
        var key = Key(name);
        for (var i = 0; i < Names.Count; i++)
        {
            if (Key(Names[i]) == key)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>Builds a [count, hidden] embedding sequence from per-row speaker weights (each row sums to 1).</summary>
    public float[] Mix(IReadOnlyList<float[]> weightsPerRow)
    {
        var result = new float[weightsPerRow.Count * HiddenSize];
        for (var row = 0; row < weightsPerRow.Count; row++)
        {
            var weights = weightsPerRow[row];
            var offset = row * HiddenSize;
            for (var s = 0; s < weights.Length; s++)
            {
                if (weights[s] == 0)
                {
                    continue;
                }
                var embed = Embeds[s];
                for (var h = 0; h < HiddenSize; h++)
                {
                    result[offset + h] += weights[s] * embed[h];
                }
            }
        }
        return result;
    }

    /// <summary>Same single speaker for every row.</summary>
    public float[] Repeat(int speakerIndex, int count)
    {
        var result = new float[count * HiddenSize];
        for (var row = 0; row < count; row++)
        {
            Array.Copy(Embeds[speakerIndex], 0, result, row * HiddenSize, HiddenSize);
        }
        return result;
    }
}
