using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace Povestitor;

/// <summary>Ways to see the deck: the rack as spines or cassettes, the mini deck that stays on top, and the buttons in the taskbar preview.</summary>
public partial class MainWindow
{
    private MiniDeck? _mini;
    private WindowState _stateBeforeMini = WindowState.Normal;
    private ThumbButtonInfo? _thumbPlay;
    private static ImageSource? _playGlyph, _pauseGlyph;

    internal Window? MiniDeckWindow => _mini;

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
        RackViewButton.ToolTip = Settings.RackGrid ? "Show the rack as spines" : "Show the rack as cassettes";
    }

    // ---------------------------------------------------------------------- the mini deck

    private void MiniDeck_Click(object sender, RoutedEventArgs e) => ToggleMiniDeck();

    private void ToggleMiniDeck()
    {
        if (_mini != null) { CloseMiniDeck(); return; }
        if (Current == null) return;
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
        _stateBeforeMini = WindowState;
        WindowState = WindowState.Minimized;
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
        var back = new ThumbButtonInfo { Description = "Skip back", ImageSource = Glyph("") };
        back.Click += (_, _) => Skip(-Settings.SkipBack);
        _thumbPlay = new ThumbButtonInfo { Description = "Play", ImageSource = _playGlyph };
        _thumbPlay.Click += (_, _) => _engine.TogglePlay();
        var forward = new ThumbButtonInfo { Description = "Skip forward", ImageSource = Glyph("") };
        forward.Click += (_, _) => Skip(Settings.SkipForward);
        TaskbarItemInfo = new TaskbarItemInfo { ThumbButtonInfos = new ThumbButtonInfoCollection { back, _thumbPlay, forward } };
    }

    private void UpdateTaskbarButtons()
    {
        if (_thumbPlay == null) return;
        _thumbPlay.ImageSource = _engine.IsPlaying ? _pauseGlyph : _playGlyph;
        _thumbPlay.Description = _engine.IsPlaying ? "Pause" : "Play";
        foreach (var button in TaskbarItemInfo.ThumbButtonInfos) button.IsEnabled = Current != null;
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
