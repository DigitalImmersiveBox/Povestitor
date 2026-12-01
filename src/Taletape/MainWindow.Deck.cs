using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Taletape.Services;

namespace Taletape;

/// <summary>Ways to see the deck: the rack as spines or cassettes, the mini deck that stays on top, and the buttons in the taskbar preview.</summary>
public partial class MainWindow
{
    private MiniDeck? _mini;
    private WindowState _stateBeforeMini = WindowState.Normal;
    private ThumbButtonInfo? _thumbPlay;
    private static ImageSource? _playGlyph, _pauseGlyph;

    internal Window? MiniDeckWindow => _mini;

    // ---------------------------------------------------------------------- transport row

    /// <summary>
    /// The transport keys sit in the middle of the deck. When the window is too narrow for that (or the sleep timer's
    /// countdown widens the left keys), the side keys move in beside them instead of being cut off.
    /// </summary>
    private void Transport_LayoutUpdated(object? sender, EventArgs e)
    {
        // A horizontal StackPanel measures its keys at their full width even when squeezed, so their sum is what it needs.
        static double Needs(Panel panel) => panel.Children.Cast<UIElement>().Sum(c => c.DesiredSize.Width);
        var centred = Transport.ActualWidth >= 2 * Math.Max(Needs(TransportLeftKeys), Needs(TransportRightKeys)) + TransportKeys.DesiredSize.Width;
        var sides = new GridLength(1, centred ? GridUnitType.Star : GridUnitType.Auto);
        if (TransportLeft.Width == sides) return;
        TransportLeft.Width = TransportRight.Width = sides;
        TransportMiddle.Width = new GridLength(1, centred ? GridUnitType.Auto : GridUnitType.Star);
    }

    // ---------------------------------------------------------------------- moving around with the keyboard

    private bool _keyboardNav;          // true after Tab, false after a click: decides who gets Space, Enter and the arrows

    /// <summary>
    /// While moving with the keyboard, the focused key, slider or list gets its own keys (Space and Enter press a key,
    /// arrows move a slider or a list, Enter opens a list row); otherwise they are the deck's shortcuts.
    /// </summary>
    private bool LetFocusedControlHandle(KeyEventArgs e)
    {
        switch (Keyboard.FocusedElement)
        {
            case ButtonBase when e.Key is Key.Space or Key.Enter:
                return true;
            case Slider when e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End:
                return true;
            case ListBoxItem item when e.Key is Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End:
                return item.IsVisible;
            case ListBoxItem item when e.Key == Key.Enter:
                OpenRow(item.DataContext);
                e.Handled = true;
                return true;
        }
        return false;
    }

    private void OpenRow(object? row)
    {
        switch (row)
        {
            case Book book when book != Current: LoadBook(book, true); break;
            case Book: _engine.TogglePlay(); break;
            case ChapterRow chapter: JumpTo(chapter.Start); break;
            case Bookmark bookmark: JumpTo(bookmark.Position); break;
            case FoundLine line: Found_Open(line); break;
        }
    }

    // ---------------------------------------------------------------------- which card writes lyric sheets

    private void BuildGpuChips()
    {
        var auto = GpuList.Choose(null);
        var options = new List<(string Label, int? Device, string Tip)>
        {
            (Loc.T("s.Deck.GpuAuto"), null, auto >= 0 ? Loc.F("s.Deck.GpuNow", GpuList.All().First(g => g.Index == auto).Name) : Loc.T("s.Deck.GpuNowProcessor")),
        };
        options.AddRange(GpuList.All().Select(g => (g.Short.ToUpperInvariant(), (int?)g.Index,
            Loc.F(g.Discrete ? "s.Deck.GpuSeparate" : "s.Deck.GpuBuiltIn", g.Name, g.MemoryBytes / 1e9))));
        options.Add((Loc.T("s.Deck.GpuProcessor"), -1, Loc.T("s.Deck.GpuProcessorTip")));
        foreach (var (label, device, tip) in options)
        {
            var chip = new RadioButton
            {
                Style = (Style)FindResource("Chip"), GroupName = "Gpu", Content = label, ToolTip = tip, Margin = new Thickness(0, 0, 6, 6),
                IsChecked = Settings.GpuDevice == device,
            };
            chip.Checked += (_, _) => { Settings.GpuDevice = device; MarkDirty(); };
            GpuChips.Children.Add(chip);
        }
    }

    // ---------------------------------------------------------------------- spines or cassettes

    private void RackView_Click(object sender, RoutedEventArgs e)
    {
        Settings.RackGrid = !Settings.RackGrid;
        MarkDirty();
        ApplyRackView();
        ApplySort();
    }

    private void ApplyRackView()
    {
        BooksList.ItemTemplate = (DataTemplate)FindResource(Settings.RackGrid ? "CassetteTemplate" : "SpineTemplate");
        BooksList.ItemsPanel = (ItemsPanelTemplate)FindResource(Settings.RackGrid ? "GridPanel" : "ListPanel");
        RackViewIcon.Text = Settings.RackGrid ? "" : "";       // list / grid
        RackViewButton.SetResourceReference(ToolTipProperty, Settings.RackGrid ? "s.Deck.ShowAsSpines" : "s.Deck.ShowAsCassettes");
    }

    // ---------------------------------------------------------------------- the mini deck

    private void MiniDeck_Click(object sender, RoutedEventArgs e) => ToggleMiniDeck();

    private void ToggleMiniDeck()
    {
        if (_mini != null) { CloseMiniDeck(); return; }
        if (Current != null) WindowState = WindowState.Minimized;     // the cassette comes out in MiniDeckFollowsWindow
    }

    /// <summary>Minimising the deck leaves its cassette on screen; bringing the deck back puts the cassette away.</summary>
    private void MiniDeckFollowsWindow()
    {
        if (WindowState != WindowState.Minimized) { _stateBeforeMini = WindowState; CloseMiniDeck(); }
        else if (_mini == null && !_closing && Current != null) OpenMiniDeck();
    }

    private void OpenMiniDeck()
    {
        _mini = new MiniDeck { Owner = null };
        _mini.PlayPause += () => _engine.TogglePlay();
        _mini.Back += () => Skip(-Settings.SkipBack);
        _mini.Forward += () => Skip(Settings.SkipForward);
        _mini.Expand += CloseMiniDeck;
        _mini.Closed += (_, _) => _mini = null;

        var area = SystemParameters.WorkArea;
        var left = Settings.MiniLeft ?? area.Right - 420;
        var top = Settings.MiniTop ?? area.Bottom - 110;
        _mini.Left = Math.Clamp(left, area.Left, area.Right - 200);
        _mini.Top = Math.Clamp(top, area.Top, area.Bottom - 60);
        UpdateMiniDeck();
        _mini.Show();
    }

    private void CloseMiniDeck()
    {
        if (_mini is not { } mini) return;
        Settings.MiniLeft = mini.Left;
        Settings.MiniTop = mini.Top;
        MarkDirty();
        _mini = null;
        mini.Close();
        if (_closing) return;
        WindowState = _stateBeforeMini;
        Activate();
    }

    private void UpdateMiniDeck()
    {
        if (_mini == null || Current is not { } book) return;
        var position = _engine.Position;
        var index = _engine.ChapterIndexAt(position);
        double start = 0, end = book.Duration;
        if (index >= 0 && index < _chapters.Count && _chapters.Count > 1) { start = _chapters[index].Start; end = _chapters[index].End; }
        var chapter = index >= 0 && index < _chapters.Count && _chapters.Count > 1 ? _chapters[index].Title : "";
        _mini.Display(book, chapter, position - start, end - position, _engine.IsPlaying);
    }

    // ---------------------------------------------------------------------- taskbar preview buttons

    /// <summary>Back, play/pause and forward under the taskbar preview, like a media player.</summary>
    private void SetUpTaskbarButtons()
    {
        _playGlyph ??= Glyph("");
        _pauseGlyph ??= Glyph("");
        var back = new ThumbButtonInfo { Description = Loc.T("s.Deck.SkipBack"), ImageSource = Glyph("") };
        back.Click += (_, _) => Skip(-Settings.SkipBack);
        _thumbPlay = new ThumbButtonInfo { Description = Loc.T("s.Deck.Play"), ImageSource = _playGlyph };
        _thumbPlay.Click += (_, _) => _engine.TogglePlay();
        var forward = new ThumbButtonInfo { Description = Loc.T("s.Deck.SkipForward"), ImageSource = Glyph("") };
        forward.Click += (_, _) => Skip(Settings.SkipForward);
        TaskbarItemInfo = new TaskbarItemInfo { ThumbButtonInfos = new ThumbButtonInfoCollection { back, _thumbPlay, forward } };
    }

    private void UpdateTaskbarButtons()
    {
        if (_thumbPlay == null) return;
        _thumbPlay.ImageSource = _engine.IsPlaying ? _pauseGlyph : _playGlyph;
        _thumbPlay.Description = Loc.T(_engine.IsPlaying ? "s.Deck.Pause" : "s.Deck.Play");
        foreach (var button in TaskbarItemInfo.ThumbButtonInfos) button.IsEnabled = Current != null;
    }

    /// <summary>After a language change: the taskbar preview buttons and the graphics card chips (built in code).</summary>
    private void RelabelDeck()
    {
        if (TaskbarItemInfo?.ThumbButtonInfos is { Count: 3 } thumbs)
        {
            thumbs[0].Description = Loc.T("s.Deck.SkipBack");
            thumbs[2].Description = Loc.T("s.Deck.SkipForward");
        }
        UpdateTaskbarButtons();
        if (GpuChips.Children.Count > 0) { GpuChips.Children.Clear(); BuildGpuChips(); }
    }

    /// <summary>An icon from the Windows icon font as a small white picture.</summary>
    private static ImageSource Glyph(string glyph)
    {
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            16, Brushes.White, 1.0);
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        drawing.Children.Add(new GeometryDrawing(Brushes.White, null, text.BuildGeometry(new Point(0, 0))));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
