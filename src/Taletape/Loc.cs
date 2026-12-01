using System.Globalization;
using System.Windows;

namespace Taletape;

/// <summary>
/// The UI's words in the listener's language. Each language is a dictionary of strings in Strings\&lt;code&gt;.xaml;
/// English is always loaded underneath, so a key a translation lacks shows in English. XAML uses
/// {DynamicResource s.Key} (it follows a language change at once); code uses Loc.T / Loc.F / Loc.P and
/// sets its text again on <see cref="Changed"/>.
/// </summary>
public static class Loc
{
    public static readonly (string Code, string Name)[] Languages =
        { ("en", "English"), ("ro", "Română"), ("de", "Deutsch"), ("fr", "Français") };

    private static ResourceDictionary? _active;

    // A plain copy of every string in the current language, so text can be built on any thread.
    private static Dictionary<string, string> _words = new();

    /// <summary>The language in use ("en", "ro", "de" or "fr").</summary>
    public static string Current { get; private set; } = "en";

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>Raised after the language changes, for text set from code.</summary>
    public static event Action? Changed;

    /// <summary>The text for <paramref name="key"/> (the key itself when no dictionary has it, so a gap shows up in tests).</summary>
    public static string T(string key) => _words.TryGetValue(key, out var text) ? text : key;

    /// <summary>The text for <paramref name="key"/> with {0}, {1}… filled in.</summary>
    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    /// <summary>
    /// A counted phrase: <paramref name="key"/>.One for 1, else .Many; Romanian also has .Few (0 and 2 to 19, the
    /// counts without "de"). {0} is the count.
    /// </summary>
    public static string P(long n, string key)
    {
        var form = n == 1 ? ".One" : Current == "ro" && (n == 0 || n % 100 is >= 1 and <= 19) ? ".Few" : ".Many";
        var text = _words.TryGetValue(key + form, out var t) ? t : T(key + ".Many");
        return string.Format(Culture, text, n);
    }

    /// <summary>The language Windows is shown in, when we have it; else English.</summary>
    public static string FromWindows()
    {
        var code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return Languages.Any(l => l.Code == code) ? code : "en";
    }

    /// <summary>Switches the UI to <paramref name="code"/> (null or empty: the language Windows is shown in).</summary>
    public static void Use(string? code)
    {
        if (string.IsNullOrEmpty(code) || !Languages.Any(l => l.Code == code)) code = FromWindows();
        var resources = Application.Current.Resources.MergedDictionaries;
        if (_active != null) resources.Remove(_active);
        _active = null;
        if (code != "en")
        {
            try
            {
                _active = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Strings/{code}.xaml") };
                resources.Add(_active);
            }
            catch
            {
                code = "en";   // a language that can't be read leaves the app in English rather than without words
            }
        }
        var words = new Dictionary<string, string>();
        foreach (var dictionary in resources.Where(d => d.Source?.OriginalString.Contains("Strings/") == true))
            foreach (System.Collections.DictionaryEntry entry in dictionary)
                if (entry.Key is string key && entry.Value is string text) words[key] = text;
        _words = words;
        Current = code;
        Culture = CultureInfo.GetCultureInfo(code == "en" ? "en-GB" : code);
        Changed?.Invoke();
    }
}
