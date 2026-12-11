using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DiffTTS.Core.Util;

/// <summary>Shared YAML deserializer with OpenUtau's settings: underscored names, unknown keys ignored.</summary>
public static class Yaml
{
    public static LockedDeserializer Deserializer { get; } = new(new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build());
}

/// <summary>YamlDotNet deserializers are not thread-safe (OpenUtau locks around them too).</summary>
public sealed class LockedDeserializer(IDeserializer inner)
{
    private readonly Lock gate = new();

    public T Deserialize<T>(string input)
    {
        lock (gate)
        {
            return inner.Deserialize<T>(input);
        }
    }

    public T Deserialize<T>(TextReader input)
    {
        lock (gate)
        {
            return inner.Deserialize<T>(input);
        }
    }
}
