using Avalonia;
using Avalonia.Controls;

namespace DiffTTS.App.Services;

/// <summary>UI text from Assets/Strings.*.axaml; source files stay ASCII.</summary>
public static class Strings
{
    public static string Get(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true && value is string text ? text : key;

    /// <summary>The language code ("ru", "en", "uk") for a setting; Auto follows the system UI language and falls back to English.</summary>
    public static string CodeOf(AppLanguage language, System.Globalization.CultureInfo? system = null) => language switch
    {
        AppLanguage.Ru => "ru",
        AppLanguage.En => "en",
        AppLanguage.Uk => "uk",
        _ => (system ?? System.Globalization.CultureInfo.CurrentUICulture).TwoLetterISOLanguageName switch
        {
            "ru" => "ru",
            "uk" => "uk",
            _ => "en",
        },
    };

    /// <summary>Puts the chosen language over the Russian base, which has every key; a key missing in another file shows in Russian.</summary>
    public static void Apply(Application app, AppLanguage language)
    {
        var code = CodeOf(language);
        if (code == "ru")
        {
            return;
        }
        var source = new Uri($"avares://DiffTTS/Assets/Strings.{code}.axaml");
        app.Resources.MergedDictionaries.Add(new Avalonia.Markup.Xaml.Styling.ResourceInclude(source) { Source = source });
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(code);
    }

    public static string Format(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Get(key), args);
}
