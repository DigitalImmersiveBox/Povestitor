using System.Windows;
using System.Windows.Input;

namespace Taletape;

/// <summary>The mini deck: the deck's cassette, always on top while the deck is minimised; the main window runs everything.</summary>
public partial class MiniDeck : Window
{
    public event Action? PlayPause, Back, Forward, Expand;

    public MiniDeck() => InitializeComponent();

    public void Display(Book book, string chapter, double chapterPosition, double chapterLeft, bool playing)
    {
        DataContext = book;     // label, cover and reels bind to the book
        ChapterText.Text = chapter.Length > 0 && chapter != book.Title ? chapter : book.AuthorLine;
        TimeText.Text = Fmt.Clock(chapterPosition);
        TimeText.ToolTip = Loc.F("s.Mini.LeftInChapter", Fmt.Clock(chapterLeft));
        PlayIcon.Text = playing ? "" : "";     // pause / play
        PlayIcon.Margin = playing ? new Thickness(0) : new Thickness(2, 0, 0, 0);
    }

    /// <summary>The reels turn with the deck's, which the main window winds each frame while a book plays.</summary>
    public void TurnReels(double left, double right)
    {
        ReelLeft.Angle = left;
        ReelRight.Angle = right;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlayPause?.Invoke();
    private void Back_Click(object sender, RoutedEventArgs e) => Back?.Invoke();
    private void Forward_Click(object sender, RoutedEventArgs e) => Forward?.Invoke();
    private void Expand_Click(object sender, RoutedEventArgs e) => Expand?.Invoke();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Space) { PlayPause?.Invoke(); e.Handled = true; }
        else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Escape) { Expand?.Invoke(); e.Handled = true; }
    }
}
