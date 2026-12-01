using System.Windows;
using System.Windows.Controls;

namespace Taletape;

/// <summary>The UI language: chips in Settings, and putting the words back when it changes (Loc.cs has the rest).</summary>
public partial class MainWindow
{
    /// <summary>Picks the language at start-up: Settings, or "--lang ro" for a test run (not saved).</summary>
    private void StartLanguage()
    {
        var i = Array.IndexOf(_startupArgs, "--lang");
        Loc.Use(i >= 0 && i + 1 < _startupArgs.Length ? _startupArgs[i + 1] : Settings.Language);
        Loc.Changed += OnLanguageChanged;

        foreach (var (code, name) in Loc.Languages)
        {
            // Each language is named in itself, so it can be found by someone who doesn't read the current one.
            var chip = new RadioButton
            {
                Style = (Style)FindResource("Chip"),
                GroupName = "Language",
                Content = name,
                Tag = code,
                IsChecked = code == Loc.Current,
                Margin = new Thickness(0, 0, 0, 6),
            };
            chip.Checked += Language_Checked;
            LanguageChips.Children.Add(chip);
        }
    }

    private void Language_Checked(object sender, RoutedEventArgs e)
    {
        var code = (string)((FrameworkElement)sender).Tag;
        if (code == Loc.Current) return;
        Settings.Language = code;
        MarkDirty();
        Loc.Use(code);
    }

    /// <summary>
    /// --langtest report.txt: every language has every English key with the same {placeholders}, and switching to each
    /// one live changes the words in the XAML and in code without an error. Writes the report and closes.
    /// </summary>
    public void LanguageTest(string file)
    {
        var report = new System.Text.StringBuilder();
        var ok = true;
        var start = Loc.Current;
        Loc.Use("en");
        var englishStatus = LibraryStatus.Text;
        var tables = Loc.Languages.ToDictionary(l => l.Code, l => (IReadOnlyDictionary<string, string>)Words(l.Code));
        var placeholders = new System.Text.RegularExpressions.Regex(@"\{\d+(:[^}]*)?\}");
        // Which values are filled in must match; their format (a date's order, say) may differ by language.
        string Marks(string s) => string.Join(" ", placeholders.Matches(s).Select(m => m.Value.Split(':')[0].TrimEnd('}')).Distinct().Order());

        foreach (var (code, name) in Loc.Languages)
        {
            var words = tables[code];
            var missing = tables["en"].Keys.Where(k => !words.ContainsKey(k)).ToList();
            var wrong = tables["en"].Where(e => words.TryGetValue(e.Key, out var t) && Marks(t) != Marks(e.Value)).Select(e => e.Key).ToList();
            string? error = null;
            try { Loc.Use(code); }
            catch (Exception ex) { error = ex.Message; }
            // One word from XAML, one from code (the library line under the rack), one from a model binding.
            var xaml = (string)FindResource("s.Ui.TapeRack");
            var pass = missing.Count == 0 && wrong.Count == 0 && error == null && Loc.Current == code &&
                       xaml == words["s.Ui.TapeRack"] && (code == "en" || LibraryStatus.Text != englishStatus);
            ok &= pass;
            report.AppendLine($"{(pass ? "OK  " : "FAIL")} {code} {name}: {words.Count} keys, missing {missing.Count}, placeholders differ {wrong.Count}" +
                              $"{(error != null ? ", error " + error : "")}; rack \"{xaml}\", library \"{LibraryStatus.Text}\"");
            foreach (var key in missing.Concat(wrong).Take(10)) report.AppendLine("     " + key);
        }
        Loc.Use(start);
        report.AppendLine(ok ? "ALL OK" : "SOME CHECKS FAILED");
        File.WriteAllText(file, report.ToString());
        Close();
    }

    private static Dictionary<string, string> Words(string code)
    {
        var dictionary = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Strings/{code}.xaml") };
        return dictionary.Keys.OfType<string>().Where(k => dictionary[k] is string).ToDictionary(k => k, k => (string)dictionary[k]);
    }

    /// <summary>XAML follows by itself ({DynamicResource}); text set from code is set again.</summary>
    private void OnLanguageChanged()
    {
        RelabelMain();
        RelabelReels();      // after RelabelMain: the cassette label copies the deck's title and author lines
        RelabelDeck();
        RelabelText();
        RelabelWelcome();
        RelabelShelf();
        RelabelRemote();
        RelabelUpdates();
    }
}
