using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace DiffTTS.Core.Util;

/// <summary>Shared YAML deserializer with OpenUtau's settings: underscored names, unknown keys ignored.</summary>
public static class Yaml
{
    public static IDeserializer Deserializer { get; } = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();
}
