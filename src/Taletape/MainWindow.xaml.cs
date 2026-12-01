using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Taletape.Services;
using Microsoft.Win32;

namespace Taletape;

public sealed class ChapterRow : ObservableObject
{
    private bool _isCurrent;
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public double Start { get; init; }
    public double End { get; init; }
    public string StartText => Fmt.Clock(Start);
    public string LengthText => Fmt.Span(End - Start);
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    public override string ToString() => Loc.F(IsCurrent ? "s.Main.ChapterSpokenPlaying" : "s.Main.ChapterSpoken", Title, StartText, LengthText);
    public void Relabel() => Raise(nameof(LengthText));
}

/// <summary>One paragraph on the lyric sheet; its sentences are runs in <see cref="View"/>, the TextBlock showing it right now.</summary>
public sealed class LyricParagraph
{
    public required List<Sentence> Sentences { get; init; }
    public int Current = -1;
    public TextBlock? View;
}

public partial class MainWindow : Window
{
    private enum SleepMode { Off, Timed, EndOfChapter, EndOfParagraph }

    private static readonly double[] SpeedPresetValues = { 0.75, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0 };
    private static readonly int[] SleepMinuteOptions = { 5, 10, 15, 20, 30, 45, 60, 90 };
    private const double SleepFadeSeconds = 20;

    private readonly LibraryStore _store = new();
    private readonly Diary _diary = Diary.Load();
    private readonly PlayerEngine _engine;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ObservableCollection<ChapterRow> _chapters = new();
    private readonly ListCollectionView _view;
    private readonly string[] _startupArgs;

    private bool _ready, _dragging, _updating, _dirty;
    private double _lastTick, _lastSave;
    private int _chapterIndex = -1;
    private string _search = "";

    private SleepMode _sleepMode = SleepMode.Off;
    private double _sleepRemaining;
    private int _sleepChapter, _sleepParagraph;

    private double? _undoPosition;
    private double _undoExpires;
    private double _popupClosedAt = -10;
    private Popup? _lastClosedPopup;
    private CancellationTokenSource? _importCancel;

    public MainWindow(string[] args)
    {
        _startupArgs = args;
        InitializeComponent();
        GrainTape();

        _store.Load();
        StartLanguage();
        _engine = new PlayerEngine(Dispatcher);
        _engine.StateChanged += OnEngineStateChanged;
        _engine.BookFinished += OnBookFinished;
        _engine.Error += message => ShowToast(message, true);

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_store.Books);
        _view.Filter = FilterBook;
        BooksList.ItemsSource = _view;
        ChaptersList.ItemsSource = _chapters;

        BuildPopups();
        SetUpTaskbarButtons();
        ApplySettingsToUi();
        ApplySort();
        UpdateLibraryStatus();

        _tick.Tick += (_, _) => OnTick();
        _tick.Start();
        _toastTimer.Tick += (_, _) => HideToast();

        Loaded += OnLoaded;
    }

    private AppSettings Settings => _store.Settings;
    private Book? Current => _engine.Book;

    // ====================================================================== start-up

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Dark title bar to match the rest of the window.
        var handle = new WindowInteropHelper(this).Handle;
        var on = 1;
        DwmSetWindowAttribute(handle, 20, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void ApplySettingsToUi()
    {
        Width = Math.Max(MinWidth, Settings.WindowWidth);
        Height = Math.Max(MinHeight, Settings.WindowHeight);
        if (Settings.WindowLeft is { } left && Settings.WindowTop is { } top && IsOnScreen(left, top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (Settings.WindowMaximized) WindowState = WindowState.Maximized;

        _engine.Volume = Settings.Volume;
        _engine.Muted = Settings.Muted;
        _engine.SmartRewind = Settings.SmartRewind;
        _engine.SkipBackSeconds = Settings.SkipBack;
        _engine.SkipForwardSeconds = Settings.SkipForward;
        _engine.Rate = Settings.GlobalSpeed;
        _engine.NarratorBalance = Settings.NarratorBalance;
        _engine.Room.SetLevel(RoomAmbience.Kind.Fire, Settings.RoomFire);
        _engine.Room.SetLevel(RoomAmbience.Kind.Rain, Settings.RoomRain);
        _engine.Room.SetLevel(RoomAmbience.Kind.Night, Settings.RoomNight);
        _engine.Room.Enabled = Settings.RoomOn;

        _updating = true;
        RoomOnCheck.IsChecked = Settings.RoomOn;
        RoomStoryCheck.IsChecked = Settings.RoomFollowStory;
        RoomFireSlider.Value = Settings.RoomFire;
        RoomRainSlider.Value = Settings.RoomRain;
        RoomNightSlider.Value = Settings.RoomNight;
        NarratorSlider.Value = Settings.NarratorBalance;
        VolumeSlider.Value = Settings.Volume;
        SmartRewindCheck.IsChecked = Settings.SmartRewind;
        PerBookSpeedCheck.IsChecked = Settings.PerBookSpeed;
        LevelLoudnessCheck.IsChecked = Settings.LevelLoudness;
        UpdatesCheck.IsChecked = Settings.CheckUpdates;
        CheckChip(FilterChips, Settings.Filter, "All");
        CheckChip(SkipBackChips, Settings.SkipBack.ToString(), "15");
        CheckChip(SkipForwardChips, Settings.SkipForward.ToString(), "30");
        _updating = false;

        ApplyRackView();
        UpdateVolumeIcon();
        UpdateRoomLed();
        UpdateSkipLabels();
        UpdateSpeedUi();
        UpdateSleepUi();
        UpdateOdometer();
        foreach (MenuItem item in SortMenu.Items) item.IsChecked = (string)item.Tag == Settings.Sort;
    }

    private static bool IsOnScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 50 &&
        top >= SystemParameters.VirtualScreenTop - 10 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    private static void CheckChip(Panel panel, string tag, string fallback)
    {
        var chips = panel.Children.OfType<RadioButton>().ToList();
        var chip = chips.FirstOrDefault(c => (string)c.Tag == tag) ?? chips.FirstOrDefault(c => (string)c.Tag == fallback);
        if (chip != null) chip.IsChecked = true;
    }

    private void BuildPopups()
    {
        foreach (var popup in new[] { SpeedPopup, SleepPopup, RoomPopup, DiaryPopup, SettingsPopup }) popup.Opened += GrowFromKey;

        foreach (var speed in SpeedPresetValues)
        {
            var button = new Button
            {
                Style = (Style)FindResource("PillButton"),
                Content = Fmt.Speed(speed),
                Tag = speed,
                Margin = new Thickness(0, 0, 6, 6),
                MinWidth = 52
            };
            button.Click += (_, _) => SetSpeed(speed);
            SpeedPresets.Children.Add(button);
        }

        foreach (var minutes in SleepMinuteOptions)
        {
            var button = new Button
            {
                Style = (Style)FindResource("PillButton"),
                Tag = minutes,
                Margin = new Thickness(0, 0, 6, 6),
                MinWidth = 62
            };
            button.Click += (_, _) => StartSleepTimer(minutes);
            SleepOptions.Children.Add(button);
        }

        var shortcuts = new (string Keys, string What)[]
        {
            ("s.Main.ShortcutPlayPauseKeys", "s.Main.ShortcutPlayPause"),
            ("s.Main.ShortcutSkipKeys", "s.Main.ShortcutSkip"),
            ("s.Main.ShortcutChapterKeys", "s.Main.ShortcutChapter"),
            ("s.Main.ShortcutVolumeKeys", "s.Main.ShortcutVolume"),
            ("s.Main.ShortcutSpeedKeys", "s.Main.ShortcutSpeed"),
            ("s.Main.ShortcutCueKeys", "s.Main.ShortcutCue"),
            ("s.Main.ShortcutSentenceKeys", "s.Main.ShortcutSentence"),
            ("s.Main.ShortcutMuteKeys", "s.Main.ShortcutMute"),
            ("s.Main.ShortcutUndoKeys", "s.Main.ShortcutUndo"),
            ("s.Main.ShortcutMiniKeys", "s.Main.ShortcutMini"),
            ("s.Main.ShortcutSearchKeys", "s.Main.ShortcutSearch"),
            ("s.Main.ShortcutAddKeys", "s.Main.ShortcutAdd"),
        };
        for (var i = 0; i < shortcuts.Length; i++)
        {
            ShortcutGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var keys = new TextBlock { Foreground = (Brush)FindResource("Text"), FontSize = 12, Margin = new Thickness(0, 0, 0, 5) };
            var what = new TextBlock { Foreground = (Brush)FindResource("Dim"), FontSize = 12 };
            keys.SetResourceReference(TextBlock.TextProperty, shortcuts[i].Keys);
            what.SetResourceReference(TextBlock.TextProperty, shortcuts[i].What);
            Grid.SetRow(keys, i);
            Grid.SetRow(what, i);
            Grid.SetColumn(what, 1);
            ShortcutGrid.Children.Add(keys);
            ShortcutGrid.Children.Add(what);
        }

        BuildGpuChips();
        LabelPopups();
    }

    /// <summary>The pop-ups' text that code sets: sleep timer keys and the About line.</summary>
    private void LabelPopups()
    {
        foreach (Button button in SleepOptions.Children) button.Content = Loc.F("s.Main.SleepMinutes", button.Tag);
        var version = typeof(MainWindow).Assembly.GetName().Version;
        AboutText.Text = Loc.F("s.Main.About", version?.ToString(3), LibraryStore.DataDir);
    }

    /// <summary>Sets again every piece of text code put on screen, after a language change (<see cref="Loc.Changed"/>).</summary>
    public void RelabelMain()
    {
        foreach (var b in _store.Books) { b.Relabel(); foreach (var m in b.Bookmarks) m.Relabel(); }
        foreach (var row in _chapters) row.Relabel();
        LabelPopups();
        UpdateLibraryStatus();
        UpdateEmptyState();
        if (Current is { } book) ShowBookHeader(book);
        UpdateTabs();
        UpdateLyricsUi();
        UpdateTimeline(true);
        UpdateSpeedUi();
        UpdateSleepUi();
        UpdateSkipLabels();
        PlayLed.Text = PlayLedText;
        if (_undoPosition is { } back) UndoText.Text = Loc.F("s.Main.BackTo", Fmt.Clock(back));
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ready = true;

        var last = _store.Books.FirstOrDefault(b => b.Id == Settings.LastBookId);
        StartSync();                               // before the welcome card, so it shows the place from the other PC
        if (last != null) { LoadBook(last, false); ShowWelcome(); }
        else UpdateEmptyState();
        StartRemote();
        RefreshTextBadges();

        _ = Task.Run(() =>
        {
            foreach (var book in _store.Books.ToList())
            {
                var missing = book.Tracks.Count == 0 || !book.Tracks.All(t => File.Exists(t.Path));
                if (missing) Dispatcher.BeginInvoke(() => book.IsMissing = true);
            }
        });

        await HandleArgumentsAsync(_startupArgs);
        // Only an ordinary start looks for a new version (when turned on); test runs never go online.
        if (!_startupArgs.Any(a => a.StartsWith("--") && a != "--data")) await CheckForUpdateAsync(true);
    }

    /// <summary>Handles files passed on the command line (also from a second instance).</summary>
    public async Task HandleArgumentsAsync(string[] args)
    {
        // Everything that is a file or folder, except the value of a switch (the --data folder, a report file).
        var paths = args.Where((a, i) => !a.StartsWith("--") && (i == 0 || !args[i - 1].StartsWith("--")) && (File.Exists(a) || Directory.Exists(a))).ToList();
        var room = Array.IndexOf(args, "--roomtest");
        if (room >= 0 && room + 1 < args.Length) { DevTools.RoomTest(this, args[room + 1]); return; }
        var whisper = Array.IndexOf(args, "--whispertest");
        if (whisper >= 0 && whisper + 2 < args.Length)
        {
            string text;
            try { text = await Transcriber.BenchmarkAsync(args[whisper + 2], 300, new[] { 0, 1 }); }
            catch (Exception ex) { text = "FAILED: " + ex; }
            File.WriteAllText(args[whisper + 1], text);
            Close();
            return;
        }
        var flac = Array.IndexOf(args, "--flactest");
        if (flac >= 0 && flac + 2 < args.Length) { DevTools.FlacTest(this, args[flac + 1], args.Skip(flac + 2).Where(File.Exists)); return; }
        var updates = Array.IndexOf(args, "--updatetest");
        if (updates >= 0 && updates + 1 < args.Length) { await DevTools.UpdateTestAsync(this, args[updates + 1]); return; }
        var langs = Array.IndexOf(args, "--langtest");
        if (langs >= 0 && langs + 1 < args.Length) { LanguageTest(args[langs + 1]); return; }
        var names = Array.IndexOf(args, "--nametest");
        if (names >= 0 && names + 1 < args.Length) { DevTools.NameTest(this, args[names + 1]); return; }
        var unattended = args.Contains("--screenshot") || args.Contains("--selftest");
        if (paths.Count > 0) await ImportAsync(paths, !unattended);
        else if (_store.IsFirstRun && _store.Books.Count == 0 && !unattended && FindSamplesFolder() is { } samples)
        {
            // First start: show the bundled sample book so there is something to try straight away.
            await ImportAsync(new[] { samples }, false);
        }

        // Test helpers: "--transcribe" writes the current book's lyric sheet first; "--seek 600" jumps there before a screenshot.
        if (args.Contains("--transcribe") && Current is { } toTranscribe) await TranscribeAsync(toTranscribe);
        var seek = Array.IndexOf(args, "--seek");
        if (seek >= 0 && seek + 1 < args.Length && double.TryParse(args[seek + 1], System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            JumpTo(seconds);
            UpdateTimeline(true);
        }

        if (args.Contains("--cue")) AddBookmark();
        if (args.Contains("--end-of-tape") && Current is { } ended) ShowEndOfTape(ended);
        var gpus = Array.IndexOf(args, "--gputest");
        if (gpus >= 0 && gpus + 1 < args.Length)
        {
            File.WriteAllText(args[gpus + 1], string.Join(Environment.NewLine, GpuList.All().Select(g => $"{g.Index}: {g.Name} ({(g.Discrete ? "discrete" : "built-in")}, {g.MemoryBytes / 1e9:0.0} GB)"))
                + $"{Environment.NewLine}automatic choice: {GpuList.Choose(null)}");
            Close();
            return;
        }
        var a11y = Array.IndexOf(args, "--a11ytest");
        if (a11y >= 0 && a11y + 1 < args.Length) { await DevTools.AccessibilityTestAsync(this, args[a11y + 1]); return; }
        var waveTest = Array.IndexOf(args, "--wavetest");
        if (waveTest >= 0 && waveTest + 1 < args.Length)
        {
            File.WriteAllText(args[waveTest + 1], await WaveTestAsync());
            Close();
            return;
        }
        var chapterTest = Array.IndexOf(args, "--chaptertest");
        if (chapterTest >= 0 && chapterTest + 1 < args.Length && Current is { } tested)
        {
            // Both ways of finding chapters on the current book, without changing it.
            var text = new System.Text.StringBuilder();
            var fromSheet = ChapterFinder.FromSheet(SentencesOf(tested));
            text.AppendLine($"from the lyric sheet: {fromSheet.Count}");
            foreach (var c in fromSheet) text.AppendLine($"  {Fmt.Clock(c.Start)}  {c.Title}");
            var clock = Stopwatch.StartNew();
            var fromPauses = await ChapterFinder.FromSilenceAsync(tested, null, CancellationToken.None);
            text.AppendLine($"from pauses: {fromPauses.Count} in {clock.Elapsed.TotalSeconds:0}s");
            foreach (var c in fromPauses) text.AppendLine($"  {Fmt.Clock(c.Start)}  {c.Title}");
            File.WriteAllText(args[chapterTest + 1], text.ToString());
            Close();
            return;
        }
        var clip = Array.IndexOf(args, "--cliptest");
        if (clip >= 0 && clip + 1 < args.Length)
        {
            string text;
            try { text = await ClipTestAsync(); } catch (Exception ex) { text = "FAIL " + ex; }
            File.WriteAllText(args[clip + 1], text);
            Close();
            return;
        }
        var search = Array.IndexOf(args, "--search");
        if (search >= 0 && search + 1 < args.Length)
        {
            LyricsTab.IsChecked = true;
            SearchAllToggle.IsChecked = args.Contains("--search-all");
            LyricsSearchBox.Text = args[search + 1];
        }

        if (args.Contains("--mini")) ToggleMiniDeck();
        var shot = Array.IndexOf(args, "--screenshot");
        if (shot >= 0 && shot + 1 < args.Length) await DevTools.ScreenshotAsync(this, args, args[shot + 1]);
        var test = Array.IndexOf(args, "--selftest");
        if (test >= 0 && test + 1 < args.Length) await DevTools.SelfTestAsync(this, _engine, _store, args[test + 1]);
    }

    private static string? FindSamplesFolder()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Samples"),
            Path.Combine(AppContext.BaseDirectory, "..", "Samples")
        };
        return candidates.Select(Path.GetFullPath).FirstOrDefault(Directory.Exists);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    // ====================================================================== library

    private bool FilterBook(object item)
    {
        var book = (Book)item;
        var started = book.Position >= 1 && !book.Finished;
        var matchesFilter = Settings.Filter switch
        {
            "Started" => started,
            "New" => !started && !book.Finished,
            "Finished" => book.Finished,
            _ => true
        };
        if (!matchesFilter) return false;
        if (_search.Length == 0) return true;
        return book.Title.Contains(_search, StringComparison.CurrentCultureIgnoreCase)
               || book.Author.Contains(_search, StringComparison.CurrentCultureIgnoreCase)
               || book.Narrator.Contains(_search, StringComparison.CurrentCultureIgnoreCase);
    }

    private sealed class BookComparer(string mode, bool deckFirst) : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (Book)x!;
            var b = (Book)y!;
            // In the cassette view the tape in the deck comes first, whatever the order.
            if (deckFirst && a.IsCurrent != b.IsCurrent) return a.IsCurrent ? -1 : 1;
            var result = mode switch
            {
                "Title" => 0,
                "Author" => string.Compare(a.Author, b.Author, StringComparison.CurrentCultureIgnoreCase),
                "Added" => b.DateAdded.CompareTo(a.DateAdded),
                "Progress" => b.Progress.CompareTo(a.Progress),
                "Length" => b.Duration.CompareTo(a.Duration),
                _ => (b.LastPlayed ?? DateTime.MinValue).CompareTo(a.LastPlayed ?? DateTime.MinValue)
            };
            if (result == 0 && mode == "Recent") result = b.DateAdded.CompareTo(a.DateAdded);
            return result != 0 ? result : NaturalComparer.Instance.Compare(a.Title, b.Title);
        }
    }

    private void ApplySort()
    {
        _view.CustomSort = new BookComparer(Settings.Sort, Settings.RackGrid);
        UpdateLibraryStatus();
    }

    private void RefreshLibrary()
    {
        _view.Refresh();
        UpdateLibraryStatus();
    }

    private void UpdateLibraryStatus()
    {
        var total = _store.Books.Count;
        var shown = _view.Count;
        var length = Fmt.Span(_store.Books.Sum(b => b.Duration));
        var books = Loc.P(total, "s.Main.Books");
        LibraryStatus.Text = total == 0 ? "" :
            (shown == total ? books : Loc.F("s.Main.BooksShownOf", shown, books)) + $" · {length}";

        if (total == 0)
        {
            LibraryEmpty.Text = Loc.T("s.Main.LibraryEmpty") + "\n" + Loc.T("s.Main.LibraryEmptyHint");
            LibraryEmpty.Visibility = Visibility.Visible;
        }
        else if (shown == 0)
        {
            LibraryEmpty.Text = _search.Length > 0 ? Loc.F("s.Main.NothingMatches", _search) : Loc.T("s.Main.NoBooksInView");
            LibraryEmpty.Visibility = Visibility.Visible;
        }
        else
        {
            LibraryEmpty.Visibility = Visibility.Collapsed;
        }
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        _search = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_ready) RefreshLibrary();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        Settings.Filter = (string)((RadioButton)sender).Tag;
        MarkDirty();
        RefreshLibrary();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        SortMenu.PlacementTarget = SortButton;
        SortMenu.Placement = PlacementMode.Bottom;
        SortMenu.IsOpen = true;
    }

    private void SortItem_Click(object sender, RoutedEventArgs e)
    {
        Settings.Sort = (string)((MenuItem)sender).Tag;
        foreach (MenuItem item in SortMenu.Items) item.IsChecked = (string)item.Tag == Settings.Sort;
        MarkDirty();
        ApplySort();
    }

    private void Book_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Book book && book != Current) LoadBook(book, false);
    }

    private void Book_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (((FrameworkElement)sender).DataContext is not Book book) return;
        if (book != Current) LoadBook(book, true);
        else if (!_engine.IsPlaying) _engine.Play();
    }

    private static Book? BookOf(object sender) => (sender as FrameworkElement)?.DataContext as Book;

    private void BookMenu_Play(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        if (book != Current) LoadBook(book, true); else _engine.Play();
    }

    private void BookMenu_ToggleFinished(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        if (book.Finished)
        {
            book.Finished = false;
            if (book.Position >= book.Duration - 2) SetBookPosition(book, 0);
        }
        else
        {
            if (book == Current) _engine.Pause();
            book.Finished = true;
        }
        SaveNow();
        RefreshLibrary();
    }

    private void BookMenu_Reset(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        book.Finished = false;
        SetBookPosition(book, 0);
        SaveNow();
        RefreshLibrary();
    }

    private void SetBookPosition(Book book, double position)
    {
        if (book == Current) { _engine.Pause(); _engine.Seek(position); }
        book.Position = position;
    }

    private void BookMenu_Edit(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        var dialog = new EditBookWindow(book) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        SaveNow();
        RefreshLibrary();
        if (book == Current) { ShowBookHeader(book); _engine.UpdateSystemControls(); }
    }

    private void BookMenu_Reveal(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book || book.Tracks.Count == 0) return;
        var path = book.Tracks[0].Path;
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(Path.GetDirectoryName(path))) Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(path)}\"");
            else ShowToast(Loc.T("s.Main.FilesNotFound"), true);
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, true);
        }
    }

    private void BookMenu_Remove(object sender, RoutedEventArgs e)
    {
        if (BookOf(sender) is not { } book) return;
        var answer = MessageBox.Show(this,
            Loc.F("s.Main.RemoveAsk", book.Title) + "\n\n" + Loc.T("s.Main.RemoveNote"),
            Loc.T("s.Main.RemoveCaption"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        if (_transcribing == book) _transcribeCts?.Cancel();
        _textQueue.Remove(book);
        Transcript.Delete(book.Id);
        Waveform.Delete(book.Id);

        if (book == Current)
        {
            _engine.Unload();
            Settings.LastBookId = null;
            _chapters.Clear();
            _chapterIndex = -1;
            CancelSleepTimer();
        }
        book.IsCurrent = false;
        _store.Books.Remove(book);

        // Only delete covers Taletape extracted itself, never the user's own image files.
        try
        {
            if (book.CoverPath != null &&
                Path.GetFullPath(book.CoverPath).StartsWith(Path.GetFullPath(LibraryStore.CoversDir), StringComparison.OrdinalIgnoreCase))
                File.Delete(book.CoverPath);
        }
        catch { }

        SaveNow();
        UpdateLibraryStatus();
        UpdateEmptyState();
    }

    // ---------------------------------------------------------------------- importing

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var pattern = string.Join(";", Importer.AudioExtensions.Select(x => "*" + x));
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("s.Main.AddFilesTitle"),
            Multiselect = true,
            Filter = $"{Loc.T("s.Main.AudiobooksFilter")} ({pattern})|{pattern}|{Loc.T("s.Main.AllFilesFilter")} (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FileNames, false);
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.T("s.Main.AddFolderTitle"),
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true) await ImportAsync(dialog.FolderNames, false);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) DropHint.Visibility = Visibility.Visible;
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        DropHint.Visibility = Visibility.Collapsed;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            await ImportAsync(paths, false);
    }

    public async Task ImportAsync(IEnumerable<string> paths, bool playFirst)
    {
        var list = paths.ToList();
        _importCancel?.Cancel();
        var cancel = _importCancel = new CancellationTokenSource();
        var known = new HashSet<string>(_store.Books.Select(b => b.Key));
        var progress = new Progress<string>(text => { if (!cancel.IsCancellationRequested) LibraryStatus.Text = text; });
        LibraryStatus.Text = Loc.T("s.Main.LookingForBooks");

        try
        {
            var (books, skipped, protectedBooks) = await Task.Run(() => Importer.Import(list, known, progress, cancel.Token), cancel.Token);
            foreach (var book in books) _store.Books.Add(book);
            SaveNow();
            RefreshLibrary();

            var protectedNote = protectedBooks.Count switch
            {
                0 => "",
                1 => "\n" + Loc.F("s.Main.ProtectedSkippedOne", protectedBooks[0]),
                _ => "\n" + Loc.F("s.Main.ProtectedSkippedMany", Loc.P(protectedBooks.Count, "s.Main.Books")),
            };

            if (books.Count > 0)
            {
                var added = books.Count == 1 ? Loc.F("s.Main.AddedOne", books[0].Title) : Loc.F("s.Main.AddedMany", Loc.P(books.Count, "s.Main.Books"));
                if (playFirst) LoadBook(books[0], true);
                else if (Current == null) LoadBook(books[0], false);
                // After loading, so the deck (and its LCD) is showing for the message
                ShowToast(added + (skipped > 0 ? " " + Loc.P(skipped, "s.Main.UnreadableSkipped") : "") + protectedNote,
                          protectedBooks.Count > 0);
            }
            else
            {
                // Opening a file that is already in the library plays that book.
                var existing = playFirst ? FindBookContaining(list) : null;
                if (existing != null) { LoadBook(existing, true); }
                else if (protectedNote.Length > 0) ShowToast(protectedNote.TrimStart('\n'), true);
                else ShowToast(Loc.T(skipped > 0 ? "s.Main.NotAudio" : "s.Main.NothingNew"));
            }
        }
        catch (OperationCanceledException)
        {
            // A newer import replaced this one.
        }
        catch (Exception ex)
        {
            ShowToast(Loc.F("s.Main.ImportFailed", ex.Message), true);
            UpdateLibraryStatus();
        }
    }

    private Book? FindBookContaining(List<string> paths)
    {
        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            var book = _store.Books.FirstOrDefault(b => b.Tracks.Any(t =>
                string.Equals(t.Path, full, StringComparison.OrdinalIgnoreCase) ||
                t.Path.StartsWith(full.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)));
            if (book != null) return book;
        }
        return null;
    }

    // ====================================================================== current book

    private void LoadBook(Book book, bool autoplay)
    {
        if (Current is { } previous)
        {
            _engine.SyncBookPosition();
            previous.IsCurrent = false;
            if (previous != book) SwapTape();
        }
        CancelSleepTimer();
        ClearUndo();
        HideWelcome();
        StopRoomTail();

        book.RefreshMissing();
        _engine.Rate = Settings.PerBookSpeed ? book.Speed : Settings.GlobalSpeed;
        _engine.Load(book, autoplay && !book.IsMissing);
        _touchPosition = book.Position;
        book.IsCurrent = true;
        Settings.LastBookId = book.Id;
        if (Settings.RackGrid) ApplySort();

        _chapters.Clear();
        for (var i = 0; i < book.Chapters.Count; i++)
        {
            var end = i + 1 < book.Chapters.Count ? book.Chapters[i + 1].Start : book.Duration;
            _chapters.Add(new ChapterRow { Number = i + 1, Title = book.Chapters[i].Title, Start = book.Chapters[i].Start, End = end });
        }
        _chapterIndex = -1;
        BookmarksList.ItemsSource = book.Bookmarks;
        TapeWaveView.Marks = book.Bookmarks;

        ShowBookHeader(book);
        LoadLyrics();
        LoadWave(book);
        UpdateSpeedUi();
        UpdateTabs();
        UpdateEmptyState();
        UpdateTimeline(true);
        MarkDirty();

        if (book.IsMissing) ShowToast(Loc.T("s.Main.AudioMissing"), true);
    }

    private void ShowBookHeader(Book book)
    {
        TitleText.Text = book.Title;
        AuthorText.Text = book.SeriesLine.Length > 0 ? $"{book.AuthorLine}  \u00B7  {book.SeriesLine}" : book.AuthorLine;
        NarratorText.Text = string.IsNullOrWhiteSpace(book.Narrator) ? "" : Loc.F("s.Main.NarratedBy", book.Narrator);
        NarratorText.Visibility = NarratorText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CoverBrush.ImageSource = book.CoverImage;
        CoverPlaceholder.Background = book.PlaceholderBrush;
        CoverInitial.Text = book.Initial;
        if (!_tapeOut) LabelTape();
        Title = Loc.F("s.Main.WindowTitleBook", book.Title);
    }

    private void UpdateEmptyState()
    {
        var hasBook = Current != null;
        PlayerPanel.Visibility = hasBook ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = hasBook ? Visibility.Collapsed : Visibility.Visible;
        if (hasBook) return;

        Title = Loc.T("s.Main.WindowTitle");
        var empty = _store.Books.Count == 0;
        EmptyTitle.Text = Loc.T(empty ? "s.Main.WelcomeTitle" : "s.Main.PickABookTitle");
        EmptyText.Text = Loc.T(empty ? "s.Main.WelcomeText" : "s.Main.PickABookText");
    }

    private void UpdateTabs()
    {
        var book = Current;
        ChaptersTab.Content = book == null ? Loc.T("s.Main.TrackIndex") : Loc.F("s.Main.TrackIndexCount", book.Chapters.Count);
        BookmarksTab.Content = book == null || book.Bookmarks.Count == 0 ? Loc.T("s.Main.CueMarks") : Loc.F("s.Main.CueMarksCount", book.Bookmarks.Count);
        var tab = LyricsTab.IsChecked == true ? 2 : BookmarksTab.IsChecked == true ? 1 : 0;
        ChaptersList.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        BookmarksList.Visibility = tab == 1 ? Visibility.Visible : Visibility.Collapsed;
        BookmarksEmpty.Visibility = tab == 1 && (book == null || book.Bookmarks.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
        LyricsArea.Visibility = tab == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (tab == 2 && _lyricAt >= 0) Dispatcher.BeginInvoke(() => ScrollToParagraph(_lyrics[_lyricMap[_lyricAt].Para]), DispatcherPriority.Loaded);
    }

    // ====================================================================== lyric sheet

    private List<LyricParagraph> _lyrics = new();
    private List<(double Start, int Para, int Sentence)> _lyricMap = new();   // every sentence in time order, for the lookup
    private int _lyricAt = -1;
    private bool _lyricsComplete;
    private Book? _transcribing;
    private CancellationTokenSource? _transcribeCts;
    private readonly List<TranscriptLine> _liveLines = new();
    private double _liveShown;

    /// <summary>Shows the current book's lyric sheet, if it has one.</summary>
    private void LoadLyrics()
    {
        _lyricsComplete = false;
        var lines = new List<TranscriptLine>();
        if (Current is { } book && Transcript.Load(book.Id) is { } transcript)
        {
            _lyricsComplete = transcript.Complete;
            lines = transcript.Lines;
        }
        ShowLyrics(lines);
        FillBookmarkQuotes();
        UpdateLyricsUi();
        if (Searching) RunSearch();
    }

    private void ShowLyrics(IReadOnlyList<TranscriptLine> lines)
    {
        _lyrics = LyricSheet.Build(lines).Select(p => new LyricParagraph { Sentences = p }).ToList();
        _lyricMap = new List<(double, int, int)>();
        for (var p = 0; p < _lyrics.Count; p++)
            for (var s = 0; s < _lyrics[p].Sentences.Count; s++)
                _lyricMap.Add((_lyrics[p].Sentences[s].Start, p, s));
        _lyricAt = -1;
        LyricsList.ItemsSource = _lyrics;
        UpdateLyric(_engine.Position, true);
    }

    /// <summary>Builds a paragraph's sentences as clickable runs whenever the list (re)uses this TextBlock for it.</summary>
    private void LyricParagraph_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is LyricParagraph old && old.View == sender) old.View = null;
        FillParagraph((TextBlock)sender);
    }

    // A freshly made item already has its paragraph before the change event is hooked up, so it is filled when it loads.
    private void LyricParagraph_Loaded(object sender, RoutedEventArgs e) => FillParagraph((TextBlock)sender);

    private void FillParagraph(TextBlock view)
    {
        if (view.Tag == view.DataContext && view.Inlines.Count > 0) return;
        view.Tag = view.DataContext;
        view.Inlines.Clear();
        ApplyLyricSize(view);
        if (view.DataContext is not LyricParagraph paragraph) return;
        paragraph.View = view;
        for (var i = 0; i < paragraph.Sentences.Count; i++)
        {
            var sentence = paragraph.Sentences[i];
            var run = new Run(sentence.Text + " ") { Tag = sentence.Start, Cursor = Cursors.Hand, ToolTip = Fmt.Clock(sentence.Start) };
            run.MouseLeftButtonUp += LyricRun_Click;
            run.MouseRightButtonUp += LyricRun_RightClick;
            Mark(run, i == paragraph.Current);
            view.Inlines.Add(run);
        }
    }

    private void Mark(Run run, bool on)
    {
        run.Background = on ? (Brush)FindResource("Accent") : null;
        run.Foreground = (Brush)FindResource(on ? "OnAccent" : "Ink");
    }

    private void MarkSentence(int at, bool on)
    {
        if (at < 0 || at >= _lyricMap.Count) return;
        var (_, p, s) = _lyricMap[at];
        var paragraph = _lyrics[p];
        paragraph.Current = on ? s : -1;
        if (paragraph.View?.Inlines.ElementAtOrDefault(s) is Run run) Mark(run, on);
    }

    private void LyricRun_Click(object sender, MouseButtonEventArgs e)
    {
        _lyricsFollow = true;
        NowButton.Visibility = Visibility.Collapsed;
        JumpTo((double)((Run)sender).Tag);
        e.Handled = true;
    }

    /// <summary>Scrolls so the paragraph sits a quarter of the way down, with what came before still in sight.</summary>
    private void ScrollToParagraph(LyricParagraph paragraph)
    {
        LyricsList.ScrollIntoView(paragraph);
        // The list only knows the real heights once the paragraphs around it are laid out, so the fine adjustment waits for that.
        Dispatcher.BeginInvoke(() =>
        {
            if (LyricsList.ItemContainerGenerator.ContainerFromItem(paragraph) is not FrameworkElement item) return;
            if (FindChild<ScrollViewer>(LyricsList) is not { } scroller) return;
            var y = item.TranslatePoint(new Point(0, 0), scroller).Y;
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset + y - scroller.ViewportHeight / 4));
        }, DispatcherPriority.Background);
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    private void UpdateLyricsUi()
    {
        var book = Current;
        var busyHere = _transcribing != null && _transcribing == book;
        var queued = book != null && _textQueue.Contains(book);
        var searching = Searching;
        LyricsBusy.Visibility = busyHere ? Visibility.Visible : Visibility.Collapsed;
        LyricsList.Visibility = !searching && (_lyricsComplete || busyHere) && _lyrics.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var started = _lyricMap.Count > 0 && !_lyricsComplete;
        LyricsEmpty.Visibility = !searching && !_lyricsComplete && !busyHere ? Visibility.Visible : Visibility.Collapsed;
        LyricsTab.Content = Loc.T("s.Main.LyricSheet") + (_lyricsComplete ? " \u25CF" : "");
        SleepParagraphButton.Visibility = _lyricMap.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var model = Transcriber.ModelPath;
        if (model == null && book != null) { ShowModelOffer(); return; }
        TranscribeButton.Content = Loc.T(queued ? "s.Main.InTheQueue" : _transcribing != null ? "s.Main.AddToTheQueue" : started ? "s.Main.CarryOnWriting" : "s.Main.WriteTheLyricSheet");
        TranscribeButton.IsEnabled = model != null && book != null && !queued && !busyHere;
        LyricsNote.Text = model == null
            ? Loc.F("s.Main.WhisperModelMissing", "Taletape.exe")
            : queued
                ? Loc.F("s.Main.WaitingFor", _transcribing?.Title)
                : _transcribing != null && !busyHere
                    ? Loc.F("s.Main.BusyWriting", _transcribing.Title)
                    : Loc.T(started ? "s.Main.StoppedPartWay" : "s.Main.FewMinutesPerBook");
    }

    /// <summary>Marks the sentence being spoken and keeps its paragraph in view.</summary>
    private void UpdateLyric(double position, bool force)
    {
        if (_lyricMap.Count == 0) return;
        var found = MapIndexAt(position);
        if (found == _lyricAt && !force) return;
        var oldParagraph = _lyricAt >= 0 ? _lyricMap[_lyricAt].Para : -1;
        var moved = found != _lyricAt;
        MarkSentence(_lyricAt, false);
        _lyricAt = found;
        if (found < 0) return;
        MarkSentence(found, true);
        if (moved) OnSentence(found);
        if (LyricsArea.IsVisible && _lyricsFollow && (force || _lyricMap[found].Para != oldParagraph)) ScrollToParagraph(_lyrics[_lyricMap[found].Para]);
    }

    private void Transcribe_Click(object sender, RoutedEventArgs e)
    {
        if (Transcriber.ModelPath == null) { _ = DownloadModelAsync(); return; }
        if (Current is { } book) QueueTranscription(book);
    }

    private void TranscribeStop_Click(object sender, RoutedEventArgs e) => _transcribeCts?.Cancel();

    /// <summary>Writes one book's lyric sheet in the background; only ever started by the listener, one book at a time.</summary>
    private async Task TranscribeAsync(Book book)
    {
        if (_transcribing != null) return;
        _transcribing = book;
        Transcriber.GpuDevice = GpuList.Choose(Settings.GpuDevice);
        book.TextBadge = "0%";
        _transcribeCts = new CancellationTokenSource();
        var token = _transcribeCts.Token;
        LyricsPercent.Text = "0%";
        LyricsTrack.Text = Loc.T("s.Main.GettingReady");
        LyricsProgress.Value = 0;
        _liveLines.Clear();
        if (Transcript.Load(book.Id) is { Complete: false } partial) _liveLines.AddRange(partial.Lines);
        if (Current == book) LoadLyrics(); else UpdateLyricsUi();

        var progress = new Progress<Transcriber.Progress>(p =>
        {
            _liveLines.Add(p.Line);
            book.TextBadge = $"{Math.Floor(p.Fraction * 100):0}%";
            if (Current != book) return;
            LyricsPercent.Text = $"{Math.Floor(p.Fraction * 100):0}%";
            LyricsTrack.Text = Loc.F("s.Main.TrackOf", p.Track, p.Tracks);
            LyricsProgress.Value = p.Fraction;
            // Re-laying out the sheet on every line would be wasteful; every couple of seconds is plenty to watch it grow.
            if (_clock.Elapsed.TotalSeconds - _liveShown < 2) return;
            _liveShown = _clock.Elapsed.TotalSeconds;
            ShowLyrics(_liveLines);
            UpdateLyricsUi();
        });
        try
        {
            await Task.Run(() => Transcriber.RunAsync(book, progress, token), token);
            ShowToast(Loc.F("s.Main.LyricSheetWritten", book.Title));
        }
        catch (OperationCanceledException)
        {
            ShowToast(Loc.T("s.Main.TranscribeStopped"));
        }
        catch (Exception ex)
        {
            ShowToast(Loc.F("s.Main.TranscribeFailed", ex.Message), true);
        }
        finally
        {
            _transcribing = null;
            _transcribeCts?.Dispose();
            _transcribeCts = null;
            _sheetCache.Remove(book.Id);
            book.TextBadge = Transcript.Peek(book.Id).Complete ? "TEXT" : "";
            if (Current == book) LoadLyrics(); else UpdateLyricsUi();
            if (!_closing) StartNextInQueue();
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_ready) UpdateTabs();
    }

    // ====================================================================== timeline

    private void OnTick()
    {
        var now = _clock.Elapsed.TotalSeconds;
        var elapsed = Math.Min(1, now - _lastTick);
        _lastTick = now;

        if (_undoPosition != null && now > _undoExpires) ClearUndo();
        if (_dirty && now - _lastSave > 4) SaveNow();

        var book = Current;
        if (book == null) return;

        _engine.Watchdog();
        _engine.SyncBookPosition();
        UpdateTimeline(false);
        if (_engine.IsPlaying)
        {
            _dirty = true;
            RunSleepTimer(elapsed);
            _diary.Add(book.Id, elapsed, DateTime.Now);
            UpdateOdometer();
        }
        UpdateScene(elapsed);
        UpdateRoomTail();
        UpdateMiniDeck();
        SyncTick();
    }

    private bool WholeBookScope => Settings.SeekWholeBook || _chapters.Count <= 1;

    private void UpdateTimeline(bool force)
    {
        var book = Current;
        if (book == null) return;
        var position = _engine.Position;
        UpdateLyric(position, force);

        var index = _engine.ChapterIndexAt(position);
        if (index != _chapterIndex || force)
        {
            if (_chapterIndex >= 0 && _chapterIndex < _chapters.Count) _chapters[_chapterIndex].IsCurrent = false;
            _chapterIndex = index;
            if (index >= 0 && index < _chapters.Count)
            {
                _chapters[index].IsCurrent = true;
                if (ChaptersList.IsVisible) ChaptersList.ScrollIntoView(_chapters[index]);
                ChapterText.Text = _chapters.Count > 1 ? _chapters[index].Title : "";
            }
            _engine.UpdateSystemControls();
            ScopeText.Text = WholeBookScope ? Loc.T("s.Main.WholeBook") : Loc.F("s.Main.ChapterOf", index + 1, _chapters.Count);
            // The big counter follows the tape's scope; say which, so it isn't read as the book's time
            CounterLabel.Text = WholeBookScope ? Loc.T("s.Main.WholeBookLcd") : Loc.F("s.Main.ChapterOfLcd", index + 1, _chapters.Count);
            ScopeButton.Visibility = _chapters.Count > 1 ? Visibility.Visible : Visibility.Hidden;
        }

        double start = 0, end = book.Duration;
        if (!WholeBookScope && index >= 0 && index < _chapters.Count)
        {
            start = _chapters[index].Start;
            end = _chapters[index].End;
        }

        TapeWaveView.Show(start, end, _dragging ? SeekSlider.Value : position);
        if (!_dragging)
        {
            _updating = true;
            SeekSlider.Minimum = start;
            SeekSlider.Maximum = Math.Max(start + 0.1, end);
            SeekSlider.Value = Math.Clamp(position, start, SeekSlider.Maximum);
            _updating = false;
            ShowTimes(position, start, end);
        }

        BookProgress.Value = book.Progress;
        if (!_tapeOut) ShowReels(book.Progress, turnOver: true);
        BookPercentText.Text = book.Finished ? Loc.T("s.Main.BookFinished") : Loc.F("s.Main.BookPercent", Math.Floor(book.Progress * 100));
        var left = Math.Max(0, book.Duration - position);
        BookLeftText.Text = book.Finished && left < 2
            ? Loc.F("s.Main.TotalLength", Fmt.Span(book.Duration))
            : Math.Abs(_engine.Rate - 1) < 0.001
                ? Loc.F("s.Main.TimeLeft", Fmt.Span(left))
                : Loc.F("s.Main.TimeLeftAtSpeed", Fmt.Span(left / _engine.Rate), Fmt.Speed(_engine.Rate));
    }

    private void ShowTimes(double position, double start, double end)
    {
        ElapsedText.Text = Fmt.Clock(position - start);
        RemainText.Text = "-" + Fmt.Clock(end - position);
    }

    private void Seek_DragStarted(object sender, DragStartedEventArgs e) => _dragging = true;

    private void Seek_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragging = false;
        JumpTo(SeekSlider.Value);
    }

    private void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || Current == null) return;
        if (_dragging) ShowTimes(SeekSlider.Value, SeekSlider.Minimum, SeekSlider.Maximum);
        else JumpTo(SeekSlider.Value);
    }

    private void Scope_Click(object sender, RoutedEventArgs e)
    {
        Settings.SeekWholeBook = !Settings.SeekWholeBook;
        MarkDirty();
        UpdateTimeline(true);
    }

    /// <summary>Seeks to a position and remembers where we came from, so the jump can be undone.</summary>
    private void JumpTo(double position)
    {
        if (Current == null) return;
        var from = _engine.Position;
        if (Math.Abs(position - from) > 20)
        {
            _undoPosition = from;
            _undoExpires = _clock.Elapsed.TotalSeconds + 30;
            UndoText.Text = Loc.F("s.Main.BackTo", Fmt.Clock(from));
            UndoButton.Visibility = Visibility.Visible;
        }
        _engine.Seek(position);
        UpdateTimeline(false);
        MarkDirty();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => UndoJump();

    private void UndoJump()
    {
        if (_undoPosition is not { } position || Current == null) return;
        ClearUndo();
        _engine.Seek(position);
        UpdateTimeline(false);
        ShowToast(Loc.F("s.Main.BackTo", Fmt.Clock(position)));
    }

    private void ClearUndo()
    {
        _undoPosition = null;
        UndoButton.Visibility = Visibility.Collapsed;
    }

    private void Chapter_Click(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ChapterRow row) JumpTo(row.Start);
    }

    // ====================================================================== transport

    private void Play_Click(object sender, RoutedEventArgs e) => _engine.TogglePlay();
    private void Back_Click(object sender, RoutedEventArgs e) => Skip(-Settings.SkipBack);
    private void Forward_Click(object sender, RoutedEventArgs e) => Skip(Settings.SkipForward);
    private void PrevChapter_Click(object sender, RoutedEventArgs e) => ChapterStep(-1);
    private void NextChapter_Click(object sender, RoutedEventArgs e) => ChapterStep(1);

    private void Skip(double seconds)
    {
        if (Current == null) return;
        _engine.Skip(seconds);
        Whirr(seconds);
        UpdateTimeline(false);
    }

    private void ChapterStep(int direction)
    {
        if (Current == null) return;
        var from = _engine.Position;
        if (direction > 0) _engine.NextChapter(); else _engine.PreviousChapter();
        if (Math.Abs(_engine.Position - from) > 20)
        {
            _undoPosition = from;
            _undoExpires = _clock.Elapsed.TotalSeconds + 30;
            UndoText.Text = Loc.F("s.Main.BackTo", Fmt.Clock(from));
            UndoButton.Visibility = Visibility.Visible;
        }
        UpdateTimeline(false);
    }

    private void OnEngineStateChanged()
    {
        PlayIcon.Text = _engine.IsPlaying ? "" : "";
        PlayIcon.Margin = _engine.IsPlaying ? new Thickness(0) : new Thickness(3, 0, 0, 0);
        PlayLed.Text = PlayLedText;
        PlayLed.Foreground = (Brush)FindResource(_engine.IsPlaying ? "Lcd" : "Faint");
        StartReels();
        UpdateLights();
        UpdateMiniDeck();
        UpdateTaskbarButtons();
        if (_engine.IsPlaying) { HideWelcome(); StopRoomTail(); if (_lightsDown) LightsUp(); }
        if (!_engine.IsPlaying) { _engine.Fade = 1; MarkDirty(); if (_ready) SyncNow(pushToo: true); }
    }

    private string PlayLedText => _engine.IsPlaying ? "● " + Loc.T("s.Main.LedPlay") : "■ " + Loc.T("s.Main.LedStop");

    private void OnBookFinished()
    {
        CancelSleepTimer();
        var book = Current;
        RunOutReels();
        if (book != null) ShowEndOfTape(book);
        SaveNow();
        RefreshLibrary();
        UpdateTimeline(true);
    }

    // ---------------------------------------------------------------------- speed

    private void Speed_Click(object sender, RoutedEventArgs e) => TogglePopup(SpeedPopup);
    private void SpeedDown_Click(object sender, RoutedEventArgs e) => SetSpeed(_engine.Rate - 0.05);
    private void SpeedUp_Click(object sender, RoutedEventArgs e) => SetSpeed(_engine.Rate + 0.05);

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_updating && _ready) SetSpeed(SpeedSlider.Value);
    }

    private void SetSpeed(double rate)
    {
        _engine.Rate = Math.Clamp(Math.Round(rate / 0.05) * 0.05, 0.5, 3.0);
        if (Settings.PerBookSpeed && Current != null) Current.Speed = _engine.Rate;
        else Settings.GlobalSpeed = _engine.Rate;
        UpdateSpeedUi();
        UpdateTimeline(false);
        MarkDirty();
    }

    private void UpdateSpeedUi()
    {
        var rate = _engine.Rate;
        SpeedText.Text = Fmt.Speed(rate);
        SpeedBig.Text = Fmt.Speed(rate);
        SpeedText.Foreground = (Brush)FindResource(Math.Abs(rate - 1) < 0.001 ? "Text" : "Accent");
        _updating = true;
        SpeedSlider.Value = rate;
        _updating = false;
        foreach (Button button in SpeedPresets.Children)
            button.Foreground = (Brush)FindResource(Math.Abs((double)button.Tag - rate) < 0.001 ? "Accent" : "Text");

        var book = Current;
        SpeedHint.Text = book == null ? "" :
            Loc.F("s.Main.SpeedHint", Fmt.Span(Math.Max(0, book.Duration - _engine.Position) / rate));
    }

    // ---------------------------------------------------------------------- the room

    private void Room_Click(object sender, RoutedEventArgs e) => TogglePopup(RoomPopup);

    private void RoomOn_Click(object sender, RoutedEventArgs e)
    {
        Settings.RoomOn = RoomOnCheck.IsChecked == true;
        _engine.Room.Enabled = Settings.RoomOn;
        UpdateRoomLed();
        MarkDirty();
    }

    private void RoomLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        var kind = Enum.Parse<RoomAmbience.Kind>((string)((FrameworkElement)sender).Tag);
        var level = Math.Round(e.NewValue, 2);
        switch (kind)
        {
            case RoomAmbience.Kind.Fire: Settings.RoomFire = level; break;
            case RoomAmbience.Kind.Rain: Settings.RoomRain = level; break;
            default: Settings.RoomNight = level; break;
        }
        _engine.Room.SetLevel(kind, level);
        // Turning a sound up means you want to hear it.
        if (level > 0 && !Settings.RoomOn) { RoomOnCheck.IsChecked = true; RoomOn_Click(sender, e); }
        UpdateRoomLed();
        MarkDirty();
    }

    private void RoomPreset_Click(object sender, RoutedEventArgs e)
    {
        var levels = ((string)((FrameworkElement)sender).Tag).Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        RoomFireSlider.Value = levels[0];
        RoomRainSlider.Value = levels[1];
        RoomNightSlider.Value = levels[2];
    }

    private void Narrator_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        // Snap to the centre so "in front of you" is easy to find again.
        Settings.NarratorBalance = Math.Abs(e.NewValue) < 0.08 ? 0 : Math.Round(e.NewValue, 2);
        _engine.NarratorBalance = Settings.NarratorBalance;
        MarkDirty();
    }

    // ---------------------------------------------------------------------- volume

    private void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        Settings.Volume = VolumeSlider.Value;
        Settings.Muted = false;
        _engine.Volume = Settings.Volume;
        _engine.Muted = false;
        UpdateVolumeIcon();
        MarkDirty();
    }

    private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        Settings.Muted = !Settings.Muted;
        _engine.Muted = Settings.Muted;
        UpdateVolumeIcon();
        MarkDirty();
    }

    private void ChangeVolume(double delta)
    {
        VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + delta, 0, 1);
        ShowToast(Loc.F("s.Main.VolumeToast", Math.Round(VolumeSlider.Value * 100)));
    }

    private void UpdateVolumeIcon()
    {
        VolumeIcon.Text = Settings.Muted || Settings.Volume <= 0.001 ? "" : "";
        VolumeIcon.Foreground = (Brush)FindResource(Settings.Muted ? "Danger" : "Text");
    }

    // ---------------------------------------------------------------------- sleep timer

    private void Sleep_Click(object sender, RoutedEventArgs e)
    {
        UpdateSleepUi();
        TogglePopup(SleepPopup);
    }

    private void StartSleepTimer(int minutes)
    {
        _sleepMode = SleepMode.Timed;
        _sleepRemaining = minutes * 60;
        _engine.Fade = 1;
        SleepPopup.IsOpen = false;
        UpdateSleepUi();
        ShowToast(Loc.P(minutes, "s.Main.SleepTimerSet"));
    }

    private void SleepChapter_Click(object sender, RoutedEventArgs e)
    {
        if (Current == null) return;
        _sleepMode = SleepMode.EndOfChapter;
        _sleepChapter = _engine.ChapterIndexAt(_engine.Position);
        _engine.Fade = 1;
        SleepPopup.IsOpen = false;
        UpdateSleepUi();
        ShowToast(Loc.T("s.Main.WillPauseChapter"));
    }

    private void SleepParagraph_Click(object sender, RoutedEventArgs e)
    {
        if (Current == null || _lyricAt < 0) return;
        _sleepMode = SleepMode.EndOfParagraph;
        _sleepParagraph = _lyricMap[_lyricAt].Para;
        _engine.Fade = 1;
        SleepPopup.IsOpen = false;
        UpdateSleepUi();
        ShowToast(Loc.T("s.Main.WillPauseParagraph"));
    }

    private void SleepMore_Click(object sender, RoutedEventArgs e)
    {
        if (_sleepMode != SleepMode.Timed) return;
        _sleepRemaining += 300;
        _engine.Fade = 1;
        UpdateSleepUi();
    }

    private void SleepOff_Click(object sender, RoutedEventArgs e)
    {
        CancelSleepTimer();
        SleepPopup.IsOpen = false;
        ShowToast(Loc.T("s.Main.SleepTimerOff"));
    }

    private void CancelSleepTimer()
    {
        _sleepMode = SleepMode.Off;
        _engine.Fade = 1;
        LightsUp();
        UpdateSleepUi();
    }

    private void RunSleepTimer(double elapsed)
    {
        if (_sleepMode == SleepMode.Timed)
        {
            _sleepRemaining -= elapsed;
            _engine.Fade = _sleepRemaining < SleepFadeSeconds ? Math.Max(0, _sleepRemaining / SleepFadeSeconds) : 1;
            DimDeck(1 - _engine.Fade, 0.25);     // the lights go down with the volume
            // With a lyric sheet, pick up again at the start of the sentence that faded out.
            if (_sleepRemaining <= 0) FireSleepTimer(_lyricAt >= 0 ? _lyricMap[_lyricAt].Start : null);
            else UpdateSleepUi();
        }
        else if (_sleepMode == SleepMode.EndOfChapter && Current is { } book)
        {
            var index = _engine.ChapterIndexAt(_engine.Position);
            if (index != _sleepChapter && index >= 0)
            {
                // Stop exactly on the chapter boundary so the next chapter starts from its beginning.
                var boundary = index == _sleepChapter + 1 ? book.Chapters[index].Start : (double?)null;
                FireSleepTimer(boundary);
            }
        }
        else if (_sleepMode == SleepMode.EndOfParagraph && _lyricAt >= 0 && _lyricMap[_lyricAt].Para > _sleepParagraph)
        {
            FireSleepTimer(_lyrics[_lyricMap[_lyricAt].Para].Sentences[0].Start);
        }
    }

    private void FireSleepTimer(double? seekTo)
    {
        _sleepMode = SleepMode.Off;
        _engine.Pause();
        NoteDriftOff();
        StartRoomTail();
        if (seekTo is { } position) _engine.Seek(position);
        _engine.Fade = 1;
        UpdateSleepUi();
        UpdateTimeline(false);
        SaveNow();
        ShowToast(Loc.T("s.Main.SleepTimerEnded"));
        DimDeck(1, 1.5);
        _lightsDown = true;
    }

    private void UpdateSleepUi()
    {
        var active = _sleepMode != SleepMode.Off;
        SleepText.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        SleepIcon.Foreground = (Brush)FindResource(active ? "Accent" : "Text");
        SleepActiveRow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        SleepMoreButton.IsEnabled = _sleepMode == SleepMode.Timed;

        switch (_sleepMode)
        {
            case SleepMode.Timed:
                SleepText.Text = Fmt.Clock(Math.Ceiling(_sleepRemaining));
                SleepStatus.Text = Loc.F("s.Main.PausingIn", Fmt.Clock(Math.Ceiling(_sleepRemaining)));
                break;
            case SleepMode.EndOfChapter:
                SleepText.Text = Loc.T("s.Main.SleepChapterShort");
                SleepStatus.Text = Loc.T("s.Main.PausingAtChapterEnd");
                break;
            case SleepMode.EndOfParagraph:
                SleepText.Text = "\u00B6";
                SleepStatus.Text = Loc.T("s.Main.PausingAtParagraphEnd");
                break;
            default:
                SleepStatus.Text = Loc.T("s.Main.PauseAutomaticallyAfter");
                break;
        }
    }

    // ---------------------------------------------------------------------- bookmarks

    private void AddBookmark_Click(object sender, RoutedEventArgs e) => AddBookmark();

    private void AddBookmark() => AddBookmarkAt(_engine.Position);

    private void AddBookmarkAt(double position)
    {
        var book = Current;
        if (book == null) return;
        if (book.Bookmarks.Any(b => Math.Abs(b.Position - position) < 1))
        {
            ShowToast(Loc.T("s.Main.CueMarkExists"));
            return;
        }

        var index = _engine.ChapterIndexAt(position);
        var bookmark = new Bookmark
        {
            Position = position,
            ChapterTitle = index >= 0 ? book.Chapters[index].Title : "",
            Quote = SentenceAt(position),
            Created = DateTime.Now
        };
        var insertAt = book.Bookmarks.Count(b => b.Position < position);
        book.Bookmarks.Insert(insertAt, bookmark);
        UpdateTabs();
        SaveNow();
        ShowToast(Loc.F("s.Main.CueMarkAdded", Fmt.Clock(position)));
    }

    private void Bookmark_Jump(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Bookmark bookmark) JumpTo(bookmark.Position);
    }

    private void Bookmark_Delete(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not Bookmark bookmark || Current == null) return;
        Current.Bookmarks.Remove(bookmark);
        UpdateTabs();
        SaveNow();
    }

    private void Note_LostFocus(object sender, RoutedEventArgs e) => SaveNow();

    // ---------------------------------------------------------------------- settings

    private void Settings_Click(object sender, RoutedEventArgs e) => TogglePopup(SettingsPopup);

    private void SkipBack_Checked(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        Settings.SkipBack = int.Parse((string)((RadioButton)sender).Tag);
        _engine.SkipBackSeconds = Settings.SkipBack;
        UpdateSkipLabels();
        MarkDirty();
    }

    private void SkipForward_Checked(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        Settings.SkipForward = int.Parse((string)((RadioButton)sender).Tag);
        _engine.SkipForwardSeconds = Settings.SkipForward;
        UpdateSkipLabels();
        MarkDirty();
    }

    private void Setting_Click(object sender, RoutedEventArgs e)
    {
        Settings.SmartRewind = SmartRewindCheck.IsChecked == true;
        _engine.SmartRewind = Settings.SmartRewind;

        var perBook = PerBookSpeedCheck.IsChecked == true;
        if (perBook != Settings.PerBookSpeed)
        {
            Settings.PerBookSpeed = perBook;
            if (perBook && Current != null) Current.Speed = _engine.Rate; else Settings.GlobalSpeed = _engine.Rate;
        }
        MarkDirty();
    }

    private void UpdateSkipLabels()
    {
        BackLabel.Text = Loc.F("s.Fmt.Seconds", Settings.SkipBack);
        ForwardLabel.Text = Loc.F("s.Fmt.Seconds", Settings.SkipForward);
    }

    private void Licences_Click(object sender, RoutedEventArgs e)
    {
        var notices = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        try { Process.Start(new ProcessStartInfo(notices) { UseShellExecute = true }); }
        catch (Exception ex) { ShowToast(ex.Message, true); }
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        SaveNow();
        try { Process.Start("explorer.exe", $"\"{LibraryStore.DataDir}\""); }
        catch (Exception ex) { ShowToast(ex.Message, true); }
    }

    // ---------------------------------------------------------------------- pop-ups and messages

    /// <summary>
    /// Clicking a pop-up's own button while it is open closes it (click outside) and would
    /// immediately reopen it; this keeps it closed in that case.
    /// </summary>
    private void TogglePopup(Popup popup)
    {
        var justClosed = _lastClosedPopup == popup && _clock.Elapsed.TotalSeconds - _popupClosedAt < 0.25;
        if (!justClosed) popup.IsOpen = !popup.IsOpen;
    }

    /// <summary>A pop-up grows out of the key that opened it (on top of the fade it already has); its keys sit at its left edge.</summary>
    private void GrowFromKey(object? sender, EventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation || sender is not Popup { Child: FrameworkElement card } popup) return;
        var grow = new ScaleTransform(0.94, 0.94);
        card.RenderTransformOrigin = new Point(0.12, popup.Placement == PlacementMode.Bottom ? 0 : 1);
        card.RenderTransform = grow;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
    }

    private void Popup_Closed(object? sender, EventArgs e)
    {
        _lastClosedPopup = sender as Popup;
        _popupClosedAt = _clock.Elapsed.TotalSeconds;
    }

    private const double TickerSpeed = 45;  // how fast a long message scrolls along the LCD, in units per second

    /// <summary>
    /// A short message: on the deck's LCD, in place of the counter's label, scrolling through once when it is too long for
    /// the line. Floating over the window when the deck isn't showing, or when a long one can't scroll (animations off).
    /// </summary>
    private void ShowToast(string message, bool isError = false)
    {
        HideToast();
        var seconds = isError ? 6.0 : 3.2;
        var onLcd = PlayerPanel.IsVisible;
        var overflow = 0.0;
        if (onLcd)
        {
            LcdMessage.Text = message.Trim().Replace("\n", "  ·  ");
            if (LcdLine.ActualWidth == 0) UpdateLayout();   // the deck has only just appeared (first book added)
            LcdMessage.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // shortcut: measured once, so resizing the window during a message scrolls it by the old amount; fine for a few seconds.
            overflow = Math.Max(0, LcdMessage.DesiredSize.Width - LcdLine.ActualWidth);
            onLcd = overflow == 0 || SystemParameters.ClientAreaAnimation;
        }

        if (onLcd)
        {
            LcdMessage.Foreground = (Brush)FindResource(isError ? "Danger" : "Lcd");
            CounterLabel.Visibility = Visibility.Hidden;
            LcdTicker.Visibility = Visibility.Visible;
            // Hold for a second so reading can start, then scroll to the end and hold there.
            LcdMessage.BeginAnimation(Canvas.LeftProperty, overflow > 0
                ? new DoubleAnimation(0, -overflow, TimeSpan.FromSeconds(overflow / TickerSpeed)) { BeginTime = TimeSpan.FromSeconds(1) }
                : null);
            if (overflow > 0) seconds += 1 + overflow / TickerSpeed;
            Announce(LcdMessage);
        }
        else
        {
            ToastText.Text = message;
            ToastText.Foreground = (Brush)FindResource(isError ? "Danger" : "Text");
            Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
            Announce(ToastText);
        }
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(350)));
        LcdTicker.Visibility = Visibility.Collapsed;
        CounterLabel.Visibility = Visibility.Visible;
        LcdMessage.BeginAnimation(Canvas.LeftProperty, null);
    }

    /// <summary>Lets a screen reader read out a message as it appears.</summary>
    private static void Announce(UIElement element)
    {
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // ====================================================================== keyboard

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        NoteTouch();
        if (_lightsDown) LightsUp();
        if (e.Key == Key.Tab) _keyboardNav = true;
        if (_keyboardNav && !ctrl && LetFocusedControlHandle(e)) return;

        if (Keyboard.FocusedElement is TextBox box)
        {
            // While typing, only Escape is ours: it leaves the text box.
            if (e.Key == Key.Escape)
            {
                if (box == SearchBox) SearchBox.Clear();
                Keyboard.ClearFocus();
                FocusManager.SetFocusedElement(this, this);
                e.Handled = true;
            }
            return;
        }

        var handled = true;
        switch (e.Key)
        {
            case Key.Space: _engine.TogglePlay(); break;
            case Key.Left when ctrl: ChapterStep(-1); break;
            case Key.Right when ctrl: ChapterStep(1); break;
            case Key.Left when shift: SentenceStep(-1); break;
            case Key.Right when shift: SentenceStep(1); break;
            case Key.Left: Skip(-Settings.SkipBack); break;
            case Key.Right: Skip(Settings.SkipForward); break;
            case Key.Up: ChangeVolume(0.05); break;
            case Key.Down: ChangeVolume(-0.05); break;
            case Key.OemOpenBrackets: SetSpeed(_engine.Rate - 0.05); ShowToast(Loc.F("s.Main.SpeedToast", Fmt.Speed(_engine.Rate))); break;
            case Key.OemCloseBrackets: SetSpeed(_engine.Rate + 0.05); ShowToast(Loc.F("s.Main.SpeedToast", Fmt.Speed(_engine.Rate))); break;
            case Key.B when !ctrl: AddBookmark(); break;
            case Key.M when !ctrl: ToggleMute(); break;
            case Key.M when ctrl: ToggleMiniDeck(); break;
            case Key.Z when ctrl: UndoJump(); break;
            case Key.F when ctrl: SearchBox.Focus(); SearchBox.SelectAll(); break;
            case Key.O when ctrl && shift: AddFolder_Click(this, new RoutedEventArgs()); break;
            case Key.O when ctrl: AddFiles_Click(this, new RoutedEventArgs()); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    // ====================================================================== saving

    private void MarkDirty() => _dirty = true;

    private void SaveNow()
    {
        _engine.SyncBookPosition();
        _store.Save();
        _diary.Save();
        _dirty = false;
        _lastSave = _clock.Elapsed.TotalSeconds;
    }

    private bool _closing;

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _closing = true;
        CloseMiniDeck();
        _importCancel?.Cancel();
        _transcribeCts?.Cancel();                 // the finished tracks are already saved
        _waveCts?.Cancel();
        _modelCts?.Cancel();
        if (_engine.IsPlaying) _engine.Pause();

        Settings.WindowMaximized = WindowState == WindowState.Maximized;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty && bounds.Width > 0)
        {
            Settings.WindowWidth = bounds.Width;
            Settings.WindowHeight = bounds.Height;
            Settings.WindowLeft = bounds.Left;
            Settings.WindowTop = bounds.Top;
        }

        SaveNow();
        _sync?.Push(_store.Books);
        _remote?.Dispose();
        _tick.Stop();
        _engine.Dispose();
    }
}
