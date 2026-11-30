using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Povestitor.Services;
using Microsoft.Win32;

namespace Povestitor;

/// <summary>Lets the user correct a book's title, author, narrator and cover.</summary>
public partial class EditBookWindow : Window
{
    private readonly Book _book;
    private string? _newCover;

    public EditBookWindow(Book book)
    {
        _book = book;
        InitializeComponent();
        TitleBox.Text = book.Title;
        AuthorBox.Text = book.Author;
        NarratorBox.Text = book.Narrator;
        SeriesBox.Text = book.Series;
        SeriesIndexBox.Text = book.SeriesIndex?.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) ?? "";
        CoverBrush.ImageSource = book.CoverImage;
        Placeholder.Background = book.PlaceholderBrush;
        InitialText.Text = book.Initial;
        InfoText.Text = "Changes are saved in Povestitor only. Your audio files are not modified.";
        Loaded += (_, _) => { TitleBox.Focus(); TitleBox.SelectAll(); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var on = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void ChooseCover_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a cover image",
            Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.webp"
        };
        if (dialog.ShowDialog(this) != true) return;
        var image = ImageLoader.Load(dialog.FileName, 360);
        if (image == null)
        {
            MessageBox.Show(this, "That image could not be opened.", "Edit details", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _newCover = dialog.FileName;
        CoverBrush.ImageSource = image;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            TitleBox.Focus();
            return;
        }

        _book.Title = title;
        _book.Author = AuthorBox.Text.Trim();
        _book.Narrator = NarratorBox.Text.Trim();
        _book.Series = SeriesBox.Text.Trim();
        _book.SeriesIndex = double.TryParse(SeriesIndexBox.Text.Trim().TrimStart('#').Replace(',', '.'),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

        if (_newCover != null)
        {
            try
            {
                // Keep a private copy so the cover survives if the original image is moved.
                Directory.CreateDirectory(LibraryStore.CoversDir);
                var target = Path.Combine(LibraryStore.CoversDir,
                    $"{_book.Id}-{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(_newCover).ToLowerInvariant()}");
                File.Copy(_newCover, target, true);
                _book.CoverPath = target;
            }
            catch
            {
                _book.CoverPath = _newCover;
            }
        }

        DialogResult = true;
    }
}
