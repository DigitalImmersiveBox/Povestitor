using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Povestitor;

/// <summary>The mini deck: a small always-on-top player; the main window shows what to play and runs everything.</summary>
public partial class MiniDeck : Window
{
    public event Action? PlayPause, Back, Forward, Expand;

    public MiniDeck() => InitializeComponent();

    public void Display(Book book, string chapter, double chapterPosition, double chapterLeft, bool playing)
    {
        TitleText.Text = book.Title;
        ChapterText.Text = chapter.Length > 0 && chapter != book.Title ? chapter : book.AuthorLine;
        TimeText.Text = Fmt.Clock(chapterPosition);
        LeftText.Text = "-" + Fmt.Clock(chapterLeft);
        Progress.Value = book.Progress;
        PlayIcon.Text = playing ? "" : "";
        PlayIcon.Margin = playing ? new Thickness(0) : new Thickness(2, 0, 0, 0);
        if (CoverInitial.Text != book.Initial || CoverBrush.ImageSource != book.CoverImage)
        {
            CoverBrush.ImageSource = book.CoverImage;
            CoverPlaceholder.Background = book.PlaceholderBrush;
            CoverInitial.Text = book.Initial;
        }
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
