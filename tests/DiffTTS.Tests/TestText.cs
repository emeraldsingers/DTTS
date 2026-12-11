using System.Text.Json;

namespace DiffTTS.Tests;

/// <summary>Non-ASCII test strings live in TestData/text.json so source files stay ASCII.</summary>
internal static class TestText
{
    private static readonly Dictionary<string, string> Strings = JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "text.json")))!;

    public static string Get(string key) => Strings[key];
}
