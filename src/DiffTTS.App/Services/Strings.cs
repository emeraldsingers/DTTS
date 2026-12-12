using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;

namespace DiffTTS.App.Services;

/// <summary>UI text from Assets/Strings.*.axaml; source files stay ASCII.</summary>
public static class Strings
{
    private static ResourceInclude? overlay;

    /// <summary>Raised after the language changed; text set from code is looked up again (see <see cref="Controls.LocalizedText"/>).</summary>
    public static event Action? Changed;

    public static string Get(string key) => TryGet(key, out var text) ? text : key;

    public static bool TryGet(string key, out string text)
    {
        if (Application.Current?.TryGetResource(key, null, out var value) == true && value is string found)
        {
            text = found;
            return true;
        }
        text = key;
        return false;
    }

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

    /// <summary>
    /// Puts the chosen language over the Russian base, which has every key (a key missing in another file shows in Russian), and tells
    /// text set from code to look itself up again. Can be called while the app runs.
    /// </summary>
    public static void Apply(Application app, AppLanguage language)
    {
        if (overlay is not null)
        {
            app.Resources.MergedDictionaries.Remove(overlay);
            overlay = null;
        }
        var code = CodeOf(language);
        if (code != "ru")
        {
            var source = new Uri($"avares://DiffTTS/Assets/Strings.{code}.axaml");
            overlay = new ResourceInclude(source) { Source = source };
            app.Resources.MergedDictionaries.Add(overlay);
        }
        System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo(code);
        Changed?.Invoke();
    }

    public static string Format(string key, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, Get(key), args);
}
