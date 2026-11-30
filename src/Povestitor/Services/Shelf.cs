using System.Text.Json;
using System.Text.RegularExpressions;

namespace Povestitor.Services;

/// <summary>Tidies chapter names that are really file names: "001 - Ender's Game", "002 - Ender's Game"… become "Chapter 1", "Chapter 2"….</summary>
public static class ChapterNames
{
    private static readonly Regex LeadingNumber = new(@"^\s*(?:(?:track|part|disc|cd)\s*)?\d{1,4}\s*[-–._):]*\s*", RegexOptions.IgnoreCase);
    private static readonly Regex TrailingNumber = new(@"\s*[-–._(]*\s*\d{1,4}\)?\s*$");

    /// <summary>Renames the book's chapters in place when they are numbered file names; returns true if anything changed.</summary>
    public static bool Tidy(Book book)
    {
        if (book.Chapters.Count < 2) return false;
        var titles = book.Chapters.Select(c => c.Title).ToList();
        var numbered = titles.Count(t => LeadingNumber.IsMatch(t) || TrailingNumber.IsMatch(t));
        if (numbered < titles.Count * 0.8) return false;               // real chapter names: leave them alone

        var stripped = titles.Select(t => TrailingNumber.Replace(LeadingNumber.Replace(t, ""), "").Trim()).ToList();
        var sameText = stripped.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        var changed = false;
        for (var i = 0; i < titles.Count; i++)
        {
            var s = stripped[i];
            var name = s.Length == 0 || sameText || s.Equals(book.Title, StringComparison.OrdinalIgnoreCase) ? $"Chapter {i + 1}" : s;
            if (name == titles[i]) continue;
            foreach (var bookmark in book.Bookmarks.Where(b => b.ChapterTitle == titles[i])) bookmark.ChapterTitle = name;
            book.Chapters[i].Title = name;
            changed = true;
        }
        return changed;
    }
}

/// <summary>Books that belong together: "The Two Towers" is book 2 of "The Lord of the Rings".</summary>
public static class Series
{
    // "Title (Series #2)", "Title [Series, Book 2]", "Series 2: Title", "Series, Book 2 - Title"
    private static readonly Regex InBrackets = new(@"^(?<title>.+?)\s*[(\[](?<series>[^()\[\]]+?)(?:,\s*|\s+)(?:#|book\s*|vol(?:ume)?\.?\s*|part\s*)(?<n>\d+(?:\.\d+)?)[)\]]\s*$", RegexOptions.IgnoreCase);
    private static readonly Regex BookOf = new(@"^(?<series>.+?),?\s+(?:book|vol(?:ume)?\.?|part)\s*(?<n>\d+)\s*[-:–]\s*(?<title>.+)$", RegexOptions.IgnoreCase);

    /// <summary>Finds a series in the title (and takes it out of the title) when the tags did not give one.</summary>
    public static void Detect(Book book)
    {
        if (!string.IsNullOrWhiteSpace(book.Series)) return;
        var match = InBrackets.Match(book.Title);
        if (!match.Success) match = BookOf.Match(book.Title);
        if (!match.Success) return;
        book.Series = match.Groups["series"].Value.Trim();
        book.SeriesIndex = double.Parse(match.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
        book.Title = match.Groups["title"].Value.Trim();
    }

    /// <summary>The next book of the same series on the rack, if there is one.</summary>
    public static Book? NextAfter(Book book, IEnumerable<Book> books)
    {
        if (string.IsNullOrWhiteSpace(book.Series) || book.SeriesIndex is not { } index) return null;
        return books
            .Where(b => b != book && b.SeriesIndex > index && string.Equals(b.Series.Trim(), book.Series.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(b => b.SeriesIndex)
            .FirstOrDefault();
    }
}

/// <summary>The listening diary: how long you listened each day, to which book, and the odometer of all listening (Data\diary.json).</summary>
public sealed class Diary
{
    public double TotalSeconds { get; set; }

    /// <summary>"2026-11-30" → book id → seconds listened that day (real time, not book time).</summary>
    public Dictionary<string, Dictionary<string, double>> Days { get; set; } = new();

    private static string FilePath => Path.Combine(LibraryStore.DataDir, "diary.json");

    public static Diary Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Diary>(File.ReadAllText(FilePath)) ?? new Diary() : new Diary(); }
        catch { return new Diary(); }
    }

    public void Save()
    {
        try
        {
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, FilePath, true);
        }
        catch
        {
            // Tried again at the next save.
        }
    }

    public static string Key(DateTime day) => day.ToString("yyyy-MM-dd");

    public void Add(string bookId, double seconds, DateTime now)
    {
        TotalSeconds += seconds;
        var key = Key(now);
        if (!Days.TryGetValue(key, out var day)) Days[key] = day = new Dictionary<string, double>();
        day[bookId] = day.GetValueOrDefault(bookId) + seconds;
    }

    public double SecondsOn(DateTime day) => Days.TryGetValue(Key(day), out var books) ? books.Values.Sum() : 0;

    /// <summary>Days in a row with at least five minutes of listening, ending today (or yesterday, if today has none yet).</summary>
    public int Streak(DateTime today)
    {
        var day = SecondsOn(today) >= 300 ? today : today.AddDays(-1);
        var count = 0;
        while (SecondsOn(day) >= 300) { count++; day = day.AddDays(-1); }
        return count;
    }

    /// <summary>The time spent with one book (real time, not book time) and the first day it was played.</summary>
    public (double Seconds, DateTime? FirstDay) ForBook(string bookId)
    {
        var days = Days.Where(d => d.Value.ContainsKey(bookId)).ToList();
        if (days.Count == 0) return (0, null);
        var first = days.Select(d => d.Key).Min(StringComparer.Ordinal)!;
        return (days.Sum(d => d.Value[bookId]), DateTime.ParseExact(first, "yyyy-MM-dd", System.Globalization.CultureInfo.CurrentCulture));
    }

    /// <summary>Seconds per book over the given days, most listened first.</summary>
    public List<(string BookId, double Seconds)> TopBooks(DateTime from, DateTime to) =>
        Days.Where(d => string.CompareOrdinal(d.Key, Key(from)) >= 0 && string.CompareOrdinal(d.Key, Key(to)) <= 0)
            .SelectMany(d => d.Value)
            .GroupBy(p => p.Key)
            .Select(g => (g.Key, g.Sum(p => p.Value)))
            .OrderByDescending(p => p.Item2)
            .ToList();
}

/// <summary>Chapters for a book that came as one long file with none: from the lyric sheet's "Chapter …" headings, or from long silences.</summary>
public static class ChapterFinder
{
    private static readonly Regex Heading = new(@"^(chapter|capitolul|part|partea)\s+([0-9]+|[ivxlc]+|[a-zăâîșț]+(?:[- ][a-zăâîșț]+)?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private const double MinSpacing = 180;            // chapters shorter than three minutes are more likely a pause in the story

    public static List<Chapter> FromSheet(IEnumerable<Sentence> sentences)
    {
        var chapters = new List<Chapter> { new() { Title = "Opening", Start = 0 } };
        foreach (var sentence in sentences)
        {
            var match = Heading.Match(sentence.Text);
            if (!match.Success || sentence.Start - chapters[^1].Start < MinSpacing) continue;
            var title = sentence.Text.Length <= 60 ? sentence.Text.TrimEnd('.', ' ') : match.Value;
            chapters.Add(new Chapter { Title = char.ToUpper(title[0]) + title[1..], Start = Math.Max(0, sentence.Start - 0.5) });
        }
        return chapters;
    }

    /// <summary>Listens for pauses of two seconds or more (well under the reader's usual level) and puts a chapter at the longest ones.</summary>
    public static async Task<List<Chapter>> FromSilenceAsync(Book book, IProgress<double>? progress, CancellationToken cancel)
    {
        const int rate = 16000, frame = rate / 20;          // 50 ms frames
        var pauses = new List<(double Start, double Length)>();
        double offset = 0;
        for (var t = 0; t < book.Tracks.Count; t++)
        {
            var wav = await Transcriber.ToSpeechWavAsync(book.Tracks[t].Path, cancel);
            try
            {
                var levels = new List<float>();
                await foreach (var (_, samples) in Transcriber.ReadChunks(wav))
                    for (var i = 0; i + frame <= samples.Length; i += frame)
                    {
                        double sum = 0;
                        for (var j = i; j < i + frame; j++) sum += samples[j] * samples[j];
                        levels.Add((float)Math.Sqrt(sum / frame));
                    }
                if (levels.Count == 0) continue;
                // "Quiet" is relative to this recording: a fifth of its typical speaking level.
                var sorted = levels.OrderBy(l => l).ToArray();
                var threshold = Math.Max(sorted[sorted.Length / 2] * 0.2, 0.002);
                var run = 0;
                for (var i = 0; i <= levels.Count; i++)
                {
                    if (i < levels.Count && levels[i] < threshold) { run++; continue; }
                    if (run >= 40) pauses.Add((offset + (i - run) * 0.05, run * 0.05));
                    run = 0;
                }
            }
            finally
            {
                try { File.Delete(wav); } catch { }
            }
            offset += book.Tracks[t].Duration;
            progress?.Report((t + 1.0) / book.Tracks.Count);
        }

        // Longest pauses first, keeping chapters at least MinSpacing apart, about one per 20 minutes at most.
        var starts = new List<double> { 0 };
        foreach (var (start, length) in pauses.OrderByDescending(p => p.Length))
        {
            if (starts.Count > book.Duration / 1200 + 1) break;
            var at = start + length - 0.4;
            if (starts.All(s => Math.Abs(s - at) >= MinSpacing) && book.Duration - at >= MinSpacing) starts.Add(at);
        }
        return starts.OrderBy(s => s).Select((s, i) => new Chapter { Title = $"Chapter {i + 1}", Start = s }).ToList();
    }
}
