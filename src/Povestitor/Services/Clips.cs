using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Povestitor.Services;

/// <summary>Quote clips: a sentence of the book as a sound file (AAC) and as a picture to share.</summary>
public static class Clips
{
    public static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return name.Length > 80 ? name[..80].TrimEnd() : name;
    }

    /// <summary>Cuts start..end (seconds in the book) out of the track it starts in and saves it as .m4a.</summary>
    public static async Task SaveAudioAsync(Book book, double start, double end, string output)
    {
        double offset = 0;
        var index = 0;
        while (index < book.Tracks.Count - 1 && offset + book.Tracks[index].Duration <= start) offset += book.Tracks[index++].Duration;
        var track = book.Tracks[index];
        var from = Math.Max(0, start - offset);
        var to = Math.Min(track.Duration, end - offset);           // a clip that runs into the next file stops at its end
        if (to - from < 0.3) throw new InvalidOperationException("the clip is too short");

        // Windows can't read FLAC for converting: use the WAV copy made for speed, or decode one now.
        var source = track.Path;
        string? temp = null;
        if (SpeedCopies.IsFlac(source))
        {
            var copy = SpeedCopies.PathFor(source);
            if (File.Exists(copy)) source = copy;
            else
            {
                temp = Path.Combine(Path.GetTempPath(), "povestitor-clip-" + Guid.NewGuid().ToString("N") + ".wav");
                await Task.Run(() => FlacDecoder.ToWav(track.Path, temp));
                source = temp;
            }
        }

        try
        {
            if (File.Exists(output)) File.Delete(output);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(output)!);
            var outFile = await folder.CreateFileAsync(Path.GetFileName(output), CreationCollisionOption.ReplaceExisting);
            var transcoder = new MediaTranscoder
            {
                TrimStartTime = TimeSpan.FromSeconds(from),
                TrimStopTime = TimeSpan.FromSeconds(to),        // where the clip stops in the source (checked by --cliptest)
            };
            var prepared = await transcoder.PrepareFileTranscodeAsync(
                await StorageFile.GetFileFromPathAsync(source), outFile, MediaEncodingProfile.CreateM4a(AudioEncodingQuality.High));
            if (!prepared.CanTranscode) throw new InvalidOperationException($"Windows can't convert this file ({prepared.FailureReason})");
            await prepared.TranscodeAsync();
        }
        finally
        {
            if (temp != null) try { File.Delete(temp); } catch { }
        }
    }

    /// <summary>Draws the quote as a 1200×630 card (the size social sites use for previews) in the deck's colours.</summary>
    public static void SaveCard(string file, string quote, Book book, double start, FrameworkElement themeSource)
    {
        Brush B(string key) => (Brush)themeSource.FindResource(key);
        var mono = (FontFamily)themeSource.FindResource("MonoFont");
        var ui = (FontFamily)themeSource.FindResource("UiFont");
        const int width = 1200, height = 630;

        var quoteText = new TextBlock
        {
            Text = "“" + quote + "”",
            FontFamily = new FontFamily("Georgia, Cambria"),
            FontSize = 46,
            LineHeight = 64,
            TextWrapping = TextWrapping.Wrap,
            Foreground = B("Ink"),
            Width = 940,
        };
        var paper = new Border
        {
            Background = B("Paper"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(50, 40, 50, 40),
            Child = new Viewbox { Child = quoteText, StretchDirection = StretchDirection.DownOnly, MaxHeight = 330, HorizontalAlignment = HorizontalAlignment.Left },
        };

        var strip = new DockPanel { Margin = new Thickness(0, 0, 0, 26) };
        var counter = new TextBlock { Text = Fmt.Clock(start), FontFamily = mono, FontSize = 30, Foreground = B("Lcd"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(counter, Dock.Right);
        strip.Children.Add(counter);
        strip.Children.Add(new TextBlock { Text = "POVESTITOR  ·  LYRIC SHEET", FontFamily = mono, FontSize = 20, Foreground = B("Dim"), VerticalAlignment = VerticalAlignment.Center });

        var credit = new StackPanel { Margin = new Thickness(0, 28, 0, 0) };
        credit.Children.Add(new TextBlock { Text = book.Title, FontFamily = ui, FontSize = 34, FontWeight = FontWeights.Bold, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrWhiteSpace(book.Author))
            credit.Children.Add(new TextBlock { Text = book.Author, FontFamily = ui, FontSize = 24, Foreground = B("Dim"), Margin = new Thickness(0, 4, 0, 0) });

        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(strip, Dock.Top);
        DockPanel.SetDock(credit, Dock.Bottom);
        layout.Children.Add(strip);
        layout.Children.Add(credit);
        layout.Children.Add(paper);

        var card = new Grid { Width = width, Height = height, Background = B("Bg0") };
        card.Children.Add(new Border { Background = B("Accent"), Height = 12, VerticalAlignment = VerticalAlignment.Top });
        card.Children.Add(new Border { Padding = new Thickness(70, 54, 70, 50), Child = layout });

        card.Measure(new Size(width, height));
        card.Arrange(new Rect(0, 0, width, height));
        card.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(card);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
}
