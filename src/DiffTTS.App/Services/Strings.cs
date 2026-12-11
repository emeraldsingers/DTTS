using Avalonia;
using Avalonia.Controls;

namespace DiffTTS.App.Services;

/// <summary>UI text from Assets/Strings.*.axaml; source files stay ASCII.</summary>
public static class Strings
{
    public static string Get(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true && value is string text ? text : key;

    public static string Format(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Get(key), args);
}
