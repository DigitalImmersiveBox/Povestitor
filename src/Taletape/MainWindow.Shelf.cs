using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Taletape.Services;

namespace Taletape;

/// <summary>The listening diary and odometer, the next book in a series, and finding chapters in one long file.</summary>
public partial class MainWindow
{
    private Book? _nextInSeries;
    private Book? _endOfTape;               // the book the welcome card is showing END OF TAPE for
    private int _odometerShown = -1;

    /// <summary>The language changed: the odometer, the diary (if open) and the END OF TAPE card (if up) say it again.</summary>
    private void RelabelShelf()
    {
        _odometerShown = -1;
        UpdateOdometer();
        if (DiaryPopup.IsOpen) BuildDiary();
        if (WelcomeCard.Visibility == Visibility.Visible && _endOfTape is { } book) ShowEndOfTape(book);
    }

    // ---------------------------------------------------------------------- the diary

    private void UpdateOdometer()
    {
        var minutes = (int)(_diary.TotalSeconds / 60);
        if (minutes == _odometerShown) return;
        _odometerShown = minutes;
        ShowOdometer(Loc.F("s.Shelf.Heard", minutes / 60, minutes % 60));
    }

    /// <summary>The rack's odometer, one cell per character: a digit that changes rolls up like a mechanical counter.</summary>
    private void ShowOdometer(string text)
    {
        var cells = OdometerDigits.Children;
        var roll = SystemParameters.ClientAreaAnimation && cells.Count == text.Length;
        if (!roll) cells.Clear();
        for (var i = 0; i < text.Length; i++)
        {
            var digit = text[i].ToString();
            if (!roll) { cells.Add(new Grid { ClipToBounds = true, Children = { OdometerChar(digit) } }); continue; }

            var cell = (Grid)cells[i];
            var shown = (TextBlock)cell.Children[^1];
            if (shown.Text == digit) continue;
            var next = OdometerChar(digit);
            cell.Children.Add(next);
            var height = Math.Max(1, cell.ActualHeight);
            Slide(shown, 0, -height).Completed += (_, _) => cell.Children.Remove(shown);
            Slide(next, height, 0);
        }
    }

    /// <summary>For --selftest: a changed digit rolls in, and the old one is gone once it has rolled out.</summary>
    internal async Task<string> OdometerTestAsync()
    {
        ShowOdometer("HEARD 1h 09m");
        ShowOdometer("HEARD 1h 10m");
        await Task.Delay(600);
        var shown = string.Concat(OdometerDigits.Children.Cast<Grid>().Select(c => ((TextBlock)c.Children[^1]).Text));
        var tidy = OdometerDigits.Children.Cast<Grid>().All(c => c.Children.Count == 1);
        _odometerShown = -1;
        UpdateOdometer();
        return $"odometer: shows \"{shown}\", old digits gone {tidy}" + (shown == "HEARD 1h 10m" && tidy ? " (OK)" : " (ODOMETER WRONG)");
    }

    private TextBlock OdometerChar(string text) => new()
    {
        Text = text, Style = (Style)FindResource("Mono"), FontSize = 11, Foreground = (Brush)FindResource("Lcd"),
        RenderTransform = new TranslateTransform(),
    };

    private static AnimationClock Slide(UIElement element, double from, double to)
    {
        var clock = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }.CreateClock();
        ((TranslateTransform)element.RenderTransform).ApplyAnimationClock(TranslateTransform.YProperty, clock);
        return clock;
    }

    private void Diary_Click(object sender, RoutedEventArgs e) => TogglePopup(DiaryPopup);

    private void DiaryPopup_Opened(object? sender, EventArgs e) => BuildDiary();

    /// <summary>The odometer, the last two weeks as bars, the streak, and what you listened to this week.</summary>
    private void BuildDiary()
    {
        Brush B(string key) => (Brush)FindResource(key);
        var mono = (FontFamily)FindResource("MonoFont");
        var body = DiaryBody.Children;
        body.Clear();
        body.Add(new TextBlock { Text = Loc.T("s.Shelf.Diary"), Style = (Style)FindResource("Label") });

        var odometer = new Border { Style = (Style)FindResource("LcdPanel"), Margin = new Thickness(0, 0, 0, 14) };
        var total = TimeSpan.FromSeconds(_diary.TotalSeconds);
        var odo = new StackPanel();
        odo.Children.Add(new TextBlock { Text = Loc.T("s.Shelf.OdometerLabel"), FontFamily = mono, FontSize = 10, Foreground = B("Dim") });
        odo.Children.Add(new TextBlock { Text = $"{(int)total.TotalHours:0000}:{total.Minutes:00}", FontFamily = mono, FontSize = 32, Foreground = B("Lcd") });
        var streak = _diary.Streak(DateTime.Today);
        odo.Children.Add(new TextBlock
        {
            Text = streak == 0 ? Loc.T("s.Shelf.NoStreak") : Loc.P(streak, "s.Shelf.Streak"),
            FontFamily = mono, FontSize = 10, Foreground = B("Dim"),
        });
        odometer.Child = odo;
        body.Add(odometer);

        // The last 14 days, one bar each, today on the right.
        body.Add(new TextBlock { Text = Loc.T("s.Shelf.LastTwoWeeks"), Style = (Style)FindResource("Label") });
        var days = Enumerable.Range(0, 14).Select(i => DateTime.Today.AddDays(i - 13)).ToList();
        var seconds = days.Select(_diary.SecondsOn).ToList();
        var most = Math.Max(1800, seconds.Max());
        var bars = new Grid { Height = 92, Margin = new Thickness(0, 0, 0, 4) };
        for (var i = 0; i < days.Count; i++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            var column = new DockPanel { Margin = new Thickness(2, 0, 2, 0), ToolTip = Loc.F("s.Shelf.DayTip", days[i], Fmt.Span(seconds[i])) };
            var label = new TextBlock
            {
                Text = days[i].ToString("ddd", Loc.Culture)[..1].ToUpper(Loc.Culture), FontFamily = mono, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = B(days[i] == DateTime.Today ? "Accent" : "Faint"),
            };
            DockPanel.SetDock(label, Dock.Bottom);
            column.Children.Add(label);
            column.Children.Add(new Rectangle
            {
                Height = Math.Max(2, 74 * seconds[i] / most), VerticalAlignment = VerticalAlignment.Bottom, RadiusX = 2, RadiusY = 2,
                Fill = B(seconds[i] > 0 ? (days[i] == DateTime.Today ? "Accent" : "Lcd") : "Bg3"),
            });
            Grid.SetColumn(column, i);
            bars.Children.Add(column);
        }
        body.Add(bars);
        body.Add(new TextBlock
        {
            Text = Loc.F("s.Shelf.TodayWeek", Fmt.Span(seconds[^1]), Fmt.Span(seconds.Skip(7).Sum())),
            Foreground = B("Dim"), FontSize = 12, Margin = new Thickness(0, 4, 0, 14),
        });

        var top = _diary.TopBooks(DateTime.Today.AddDays(-6), DateTime.Today).Take(5).ToList();
        if (top.Count == 0)
        {
            body.Add(new TextBlock { Text = Loc.T("s.Shelf.NothingYet"), Foreground = B("Faint"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return;
        }
        body.Add(new TextBlock { Text = Loc.T("s.Shelf.ThisWeek"), Style = (Style)FindResource("Label") });
        foreach (var (id, time) in top)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var span = new TextBlock { Text = Fmt.Span(time), FontFamily = mono, FontSize = 12, Foreground = B("Lcd") };
            DockPanel.SetDock(span, Dock.Right);
            row.Children.Add(span);
            row.Children.Add(new TextBlock
            {
                Text = _store.Books.FirstOrDefault(b => b.Id == id)?.Title ?? Loc.T("s.Shelf.RemovedBook"), FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0),
            });
            body.Add(row);
        }
    }

    // ---------------------------------------------------------------------- the end of the tape

    /// <summary>
    /// When a book runs out, the welcome card says END OF TAPE: how long you spent with it and over how many days (from the
    /// diary), your cue marks, and a key for the next book of its series when that is on the rack.
    /// </summary>
    private void ShowEndOfTape(Book book)
    {
        var (heard, first) = _diary.ForBook(book.Id);
        // shortcut: a book begun before the diary existed has too little time in it, so the card shows its length instead.
        var known = heard >= book.Duration / 6;
        var days = first is { } day ? (DateTime.Today - day).Days + 1 : 1;
        _endOfTape = book;
        WelcomeTitle.Text = Loc.T("s.Shelf.EndOfTape");
        WelcomeLcdLabel.Text = Loc.T(known ? "s.Shelf.HeardIn" : "s.Shelf.BookLength");
        WelcomeLcd.Text = Fmt.Span(known ? heard : book.Duration);
        WelcomeAway.Text = !known ? "" : Loc.P(Math.Max(1, days), "s.Shelf.OverDays");
        WelcomeLine.Text = book.Title;
        WelcomeLine.Visibility = Visibility.Visible;

        _nextInSeries = Series.NextAfter(book, _store.Books);
        var marks = book.Bookmarks.Count;
        WelcomeWhere.Text = string.Join("  ·  ", new[]
        {
            book.AuthorLine,
            marks == 0 ? "" : Loc.P(marks, "s.Shelf.CueMarks"),
            _nextInSeries is { } next ? Loc.F("s.Shelf.Next", next.Title) : "",
        }.Where(part => part.Length > 0));

        if (_nextInSeries is { } n)
        {
            var number = n.SeriesIndex?.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            WelcomeContinue.Content = Loc.F(n.Position >= 5 ? "s.Shelf.CarryOnWith" : "s.Shelf.PlayInSeries", number);
        }
        WelcomeContinue.Visibility = _nextInSeries != null ? Visibility.Visible : Visibility.Collapsed;
        WelcomeReplay.Visibility = Visibility.Visible;
        DriftTouch.Visibility = DriftTimer.Visibility = Visibility.Collapsed;
        WelcomeCard.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------------- finding chapters

    private async void BookMenu_FindChapters(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        if (book.Chapters.Count > 1)
        {
            ShowToast(Loc.F("s.Shelf.AlreadyHas", book.Title, Loc.P(book.Chapters.Count, "s.Shelf.Chapters")));
            return;
        }
        if (book.IsMissing) { ShowToast(Loc.T("s.Shelf.FilesMissing"), true); return; }

        // Spoken headings ("Chapter Seven") from the lyric sheet first; if the reader never says them, the pauses.
        var found = ChapterFinder.FromSheet(SentencesOf(book));
        var fromSheet = found.Count >= 2;
        if (!fromSheet)
        {
            LibraryStatus.Text = Loc.T("s.Shelf.Listening");
            var progress = new Progress<double>(f => LibraryStatus.Text = Loc.F("s.Shelf.ListeningPercent", f));
            try { found = await ChapterFinder.FromSilenceAsync(book, progress, CancellationToken.None); }
            catch (Exception ex) { ShowToast(Loc.F("s.Shelf.ChaptersFailed", ex.Message), true); UpdateLibraryStatus(); return; }
            UpdateLibraryStatus();
        }

        if (found.Count < 2)
        {
            ShowToast(Loc.T("s.Shelf.NoBreaks"));
            return;
        }
        book.Chapters = found;
        SaveNow();
        if (book == Current) LoadBook(book, _engine.IsPlaying);
        ShowToast(Loc.F(fromSheet ? "s.Shelf.FoundFromSheet" : "s.Shelf.FoundFromPauses", Loc.P(found.Count, "s.Shelf.Chapters"), book.Title));
    }
}
