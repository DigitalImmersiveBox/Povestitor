using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace Taletape;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    protected void Raise(params string[] names)
    {
        foreach (var n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>One audio file belonging to a book.</summary>
public class TrackFile
{
    public string Path { get; set; } = "";
    public double Duration { get; set; }
    public string Title { get; set; } = "";
}

/// <summary>A chapter. Start is measured in seconds from the beginning of the whole book.</summary>
public class Chapter
{
    public string Title { get; set; } = "";
    public double Start { get; set; }
}

public class Bookmark : ObservableObject
{
    private string _note = "", _quote = "";

    public double Position { get; set; }
    public string ChapterTitle { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public string Note { get => _note; set => Set(ref _note, value); }

    /// <summary>The sentence being spoken at this spot, from the lyric sheet (empty when the book has none).</summary>
    public string Quote { get => _quote; set { if (Set(ref _quote, value)) Raise(nameof(HasQuote)); } }

    [JsonIgnore] public bool HasQuote => Quote.Length > 0;

    [JsonIgnore] public string PositionText => Fmt.Clock(Position);
    [JsonIgnore] public string CreatedText => Created.ToString("d MMM yyyy, HH:mm", Loc.Culture);

    // What a screen reader says for the row.
    public override string ToString() => Loc.F("s.Book.CueAt", PositionText) + (Note.Length > 0 ? $": {Note}" : "") + (Quote.Length > 0 ? $". {Quote}" : "");

    /// <summary>The language changed: bound text is read again.</summary>
    public void Relabel() => Raise(nameof(CreatedText));
}

public class Book : ObservableObject
{
    private string _title = "", _author = "", _narrator = "";
    private string? _coverPath;
    private double _position;
    private bool _finished, _isCurrent, _isPlaying, _isMissing, _coverLoaded, _thumbLoaded;
    private ImageSource? _cover, _thumb;
    private string _textBadge = "";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get => _title; set { if (Set(ref _title, value)) Raise(nameof(Initial), nameof(PlaceholderBrush)); } }
    public string Author { get => _author; set { if (Set(ref _author, value)) Raise(nameof(AuthorLine)); } }
    public string Narrator { get => _narrator; set => Set(ref _narrator, value); }

    /// <summary>The series the book belongs to and its place in it ("The Lord of the Rings", 2), when known.</summary>
    public string Series { get; set; } = "";
    public double? SeriesIndex { get; set; }

    [JsonIgnore]
    public string SeriesLine => string.IsNullOrWhiteSpace(Series) ? "" :
        SeriesIndex is { } n ? $"{Series} #{n.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}" : Series;

    public List<TrackFile> Tracks { get; set; } = new();
    public List<Chapter> Chapters { get; set; } = new();
    public ObservableCollection<Bookmark> Bookmarks { get; set; } = new();

    public double Duration { get; set; }
    public double Speed { get; set; } = 1.0;
    public DateTime DateAdded { get; set; } = DateTime.Now;
    public DateTime? LastPlayed { get; set; }

    public double Position
    {
        get => _position;
        set
        {
            if (!Set(ref _position, value)) return;
            if (value > Furthest) Furthest = value;
            Raise(nameof(Progress), nameof(StatusText), nameof(SupplyReel), nameof(TakeUpReel));
        }
    }

    /// <summary>The furthest point reached in this book; searching the lyric sheet keeps what lies beyond it hidden.</summary>
    public double Furthest { get; set; }

    /// <summary>Set when the sleep timer ran on long after the last touch: the spot where the listener probably fell asleep.</summary>
    public double? DriftFrom { get; set; }

    public bool Finished
    {
        get => _finished;
        set { if (Set(ref _finished, value)) Raise(nameof(Progress), nameof(StatusText), nameof(FinishToggleText), nameof(SupplyReel), nameof(TakeUpReel)); }
    }

    [JsonIgnore] public string FinishToggleText => Loc.T(Finished ? "s.Book.MarkNotFinished" : "s.Book.MarkFinished");

    public string? CoverPath
    {
        get => _coverPath;
        set { if (Set(ref _coverPath, value)) { _coverLoaded = _thumbLoaded = false; Raise(nameof(CoverImage), nameof(CoverThumb)); } }
    }

    // ---- view state (not saved) ----

    [JsonIgnore] public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    /// <summary>In the deck and playing: the rack's LED breathes.</summary>
    [JsonIgnore] public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }

    /// <summary>The lyric sheet's state on the rack: "TEXT", "64%", "QUEUE" or "" (none).</summary>
    [JsonIgnore]
    public string TextBadge
    {
        get => _textBadge;
        set { if (Set(ref _textBadge, value)) Raise(nameof(TextMenuText), nameof(TextBadgeLabel)); }
    }

    [JsonIgnore] public string TextMenuText => TextBadge switch
    {
        "TEXT" => Loc.T("s.Book.MenuTextDone"),
        "QUEUE" => Loc.T("s.Book.MenuTextUnqueue"),
        "" => Loc.T("s.Book.MenuTextWrite"),
        _ => Loc.T("s.Book.MenuTextWriting"),
    };

    /// <summary>The badge as shown on the rack (TextBadge keeps the language-free code the triggers test).</summary>
    [JsonIgnore] public string TextBadgeLabel => TextBadge switch
    {
        "TEXT" => Loc.T("s.Book.BadgeText"),
        "QUEUE" => Loc.T("s.Book.BadgeQueue"),
        _ => TextBadge,
    };

    [JsonIgnore]
    public bool IsMissing
    {
        get => _isMissing;
        set { if (Set(ref _isMissing, value)) Raise(nameof(StatusText)); }
    }

    [JsonIgnore]
    public ImageSource? CoverImage
    {
        get
        {
            if (!_coverLoaded) { _coverLoaded = true; _cover = ImageLoader.Load(CoverPath, 360); }
            return _cover;
        }
    }

    /// <summary>The cover as a small picture for the rack's cassettes (every tile is built at once, so the full size would add up).</summary>
    [JsonIgnore]
    public ImageSource? CoverThumb
    {
        get
        {
            if (!_thumbLoaded) { _thumbLoaded = true; _thumb = ImageLoader.Load(CoverPath, 96); }
            return _thumb;
        }
    }

    [JsonIgnore] public string Initial => string.IsNullOrWhiteSpace(Title) ? "?" : Title.TrimStart()[..1].ToUpperInvariant();
    [JsonIgnore] public Brush PlaceholderBrush => Palette.For(Title);
    [JsonIgnore] public string AuthorLine => string.IsNullOrWhiteSpace(Author) ? Loc.T("s.Book.UnknownAuthor") : Author;

    [JsonIgnore]
    public double Progress => Finished ? 1 : Duration <= 0 ? 0 : Math.Clamp(Position / Duration, 0, 1);

    /// <summary>Diameters of the tape on the two reels of the rack's cassette: it winds from left to right as the book plays.</summary>
    [JsonIgnore] public double SupplyReel => 2 * Tape.PackRadius(1 - Progress, 5, 13);
    [JsonIgnore] public double TakeUpReel => 2 * Tape.PackRadius(Progress, 5, 13);

    [JsonIgnore]
    public string StatusText
    {
        get
        {
            if (IsMissing) return Loc.T("s.Book.FilesNotFound");
            if (Finished) return Loc.F("s.Book.FinishedSpan", Fmt.Span(Duration));
            if (Position < 1) return Fmt.Span(Duration);
            return Loc.F("s.Book.PercentLeft", Math.Floor(Progress * 100), Fmt.Span(Duration - Position));
        }
    }

    /// <summary>Stable identity used to avoid importing the same book twice.</summary>
    [JsonIgnore] public string Key => Tracks.Count > 0 ? Tracks[0].Path.ToLowerInvariant() : Id;

    public override string ToString() => $"{Title}, {AuthorLine}. {StatusText}" + (TextBadge == "TEXT" ? Loc.T("s.Book.HasLyricSheet") : "");

    /// <summary>The language changed: bound text is read again.</summary>
    public void Relabel() => Raise(nameof(FinishToggleText), nameof(TextMenuText), nameof(TextBadgeLabel), nameof(AuthorLine), nameof(StatusText));

    public void RefreshMissing() => IsMissing = Tracks.Count == 0 || !Tracks.All(t => File.Exists(t.Path));
}

public class AppSettings
{
    public int SkipBack { get; set; } = 15;
    public int SkipForward { get; set; } = 30;
    public bool SmartRewind { get; set; } = true;
    public bool PerBookSpeed { get; set; } = true;
    public double GlobalSpeed { get; set; } = 1.0;
    public double Volume { get; set; } = 0.9;
    public bool Muted { get; set; }
    public string Sort { get; set; } = "Recent";
    public string Filter { get; set; } = "All";
    public bool SeekWholeBook { get; set; }
    public string? LastBookId { get; set; }
    public double WindowWidth { get; set; } = 1180;
    public double WindowHeight { get; set; } = 760;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }

    // The listening room (fire, rain, night) and where the narrator sits: -1 left, 0 centre, 1 right.
    public bool RoomOn { get; set; }
    public double RoomFire { get; set; } = 0.6;
    public double RoomRain { get; set; } = 0.35;
    public double RoomNight { get; set; }
    public double NarratorBalance { get; set; }

    // The lyric sheet: text size, and whether the room follows what the story describes (fire, rain, night).
    public double LyricSize { get; set; } = 17;

    // The rack as cassettes instead of spines, and where the mini deck was left.
    public bool RackGrid { get; set; }

    /// <summary>Turn loud books down so every book plays at about the same level.</summary>
    public bool LevelLoudness { get; set; } = true;

    /// <summary>Which graphics card writes lyric sheets (Vulkan number), -1 for the processor, null to choose automatically.</summary>
    public int? GpuDevice { get; set; }

    // The phone remote (off unless turned on) and its PIN; the folder positions are shared through (null: no sync).
    public bool PhoneRemoteOn { get; set; }
    public string? PhoneRemotePin { get; set; }
    public string? SyncFolder { get; set; }
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public bool RoomFollowStory { get; set; } = true;

    /// <summary>Ask GitHub's Releases page for a newer version at start-up (off unless turned on: nothing leaves the PC by default).</summary>
    public bool CheckUpdates { get; set; }

    /// <summary>The UI language ("en", "ro", "de", "fr"); empty follows the language Windows is shown in.</summary>
    public string Language { get; set; } = "";
}

public class LibraryData
{
    public int Version { get; set; } = 1;
    public AppSettings Settings { get; set; } = new();
    public List<Book> Books { get; set; } = new();
}
