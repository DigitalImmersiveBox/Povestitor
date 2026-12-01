using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Taletape;

public static class Fmt
{
    /// <summary>1:02:03 or 2:03.</summary>
    public static string Clock(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>5h 12m, 12m or 45s.</summary>
    public static string Span(double seconds)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var t = TimeSpan.FromSeconds(Math.Round(seconds));
        if (t.TotalHours >= 1) return Loc.F("s.Fmt.HoursMinutes", (int)t.TotalHours, t.Minutes);
        if (t.TotalMinutes >= 10 || (t.TotalMinutes >= 1 && t.Seconds == 0)) return Loc.F("s.Fmt.Minutes", t.Minutes);
        if (t.TotalMinutes >= 1) return Loc.F("s.Fmt.MinutesSeconds", t.Minutes, t.Seconds);
        return Loc.F("s.Fmt.Seconds", t.Seconds);
    }

    public static string Speed(double rate) => rate.ToString("0.0#", CultureInfo.InvariantCulture) + "×";
}

/// <summary>Sorts "Chapter 2" before "Chapter 10", the way Explorer does.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public int Compare(string? a, string? b) => StrCmpLogicalW(a ?? "", b ?? "");
}

public static class ImageLoader
{
    public static ImageSource? Load(string? path, int decodeWidth)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}

public static class Tape
{
    /// <summary>
    /// Radius of a reel's tape pack holding this fraction of the tape, from <paramref name="empty"/> (just the hub) to
    /// <paramref name="full"/>. The two reels share one area of tape, as on a real cassette, so they swap sizes smoothly.
    /// </summary>
    public static double PackRadius(double fraction, double empty, double full) =>
        Math.Sqrt(empty * empty + Math.Clamp(fraction, 0, 1) * (full * full - empty * empty));
}

/// <summary>Background colours for books that have no cover art.</summary>
public static class Palette
{
    private static readonly Brush[] Brushes = new[]
    {
        "#8C4A2F", "#2F5D62", "#5B4B8A", "#7A5C2E", "#3F6B4A", "#8A3F52", "#2F4F7F", "#6B5B4B"
    }.Select(hex =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return (Brush)brush;
    }).ToArray();

    public static Brush For(string? text)
    {
        var hash = 17;
        foreach (var c in text ?? "") hash = unchecked(hash * 31 + c);
        return Brushes[(hash & 0x7fffffff) % Brushes.Length];
    }
}
