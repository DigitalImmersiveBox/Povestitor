using System.Text.RegularExpressions;
using ATL;

namespace Taletape.Services;

/// <summary>Turns files and folders into books: reads tags, chapters, durations and cover art.</summary>
public static class Importer
{
    public static readonly string[] AudioExtensions =
        { ".mp3", ".m4b", ".m4a", ".aac", ".flac", ".wav", ".wma", ".ogg", ".oga", ".opus", ".mp4" };

    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };

    /// <summary>Audible's copy-protected formats: Windows cannot play them, so they are reported, not imported.</summary>
    private static readonly string[] ProtectedExtensions = { ".aa", ".aax" };

    // "CD 1", "Disc 02", and also "The Two Towers Disc 3": folders that are one disc of a book.
    private static readonly Regex DiscFolder =
        new(@"(^(cd|disc|disk|part|vol|volume)[\s._-]*\d+$)|([\s._-](cd|disc|disk)[\s._-]*\d+$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // The same " Disc 3" at the end of an album tag, removed so the book is not named after its first disc.
    private static readonly Regex DiscSuffix =
        new(@"[\s._-]*\(?(cd|disc|disk)[\s._-]*\d+\)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "01 - Ender's Game - Orson Scott Card - 1985", the naming used by many downloaded collections.
    private static readonly Regex NumberedName = new(@"^\s*\d{1,3}\s*[-.]\s*(?<rest>.+)$", RegexOptions.Compiled);
    private static readonly Regex Year = new(@"^\d{4}$", RegexOptions.Compiled);

    /// <summary>
    /// Splits "NN - Title - Author - Year" (year optional) into title and author.
    /// Returns null when the name is not in that shape, or the would-be author has digits (then it is more likely a chapter).
    /// </summary>
    public static (string Title, string Author)? SplitCollectionName(string? name)
    {
        var match = NumberedName.Match(name ?? "");
        if (!match.Success) return null;
        var parts = match.Groups["rest"].Value
            .Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && Year.IsMatch(parts[^1])) parts.RemoveAt(parts.Count - 1);
        if (parts.Count < 2 || parts[^1].Any(char.IsDigit)) return null;
        return (string.Join(" - ", parts.Take(parts.Count - 1)), parts[^1]);
    }

    public static bool IsAudio(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private sealed record FileInfoEx(string Path, Track? Tag, double Duration);

    /// <summary>
    /// Imports the given files and folders (folders are searched recursively).
    /// Runs on a background thread; returns the new books, the number of unreadable files,
    /// and the names of books that only exist in Audible's copy-protected format.
    /// </summary>
    public static (List<Book> Books, int Skipped, List<string> ProtectedBooks) Import(
        IEnumerable<string> paths, ISet<string> knownKeys, IProgress<string>? progress, CancellationToken cancel)
    {
        // 1. Collect audio files (and note copy-protected ones).
        var files = new List<string>();
        var protectedFiles = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) CollectFiles(path, files, protectedFiles);
            else if (File.Exists(path) && IsAudio(path)) files.Add(Path.GetFullPath(path));
            else if (File.Exists(path) && IsProtected(path)) protectedFiles.Add(Path.GetFullPath(path));
        }
        // A protected file next to playable ones is just an extra copy; only books with nothing playable are reported.
        var playableFolders = files.Select(GroupFolder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var protectedBooks = protectedFiles.Select(GroupFolder).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(folder => !playableFolders.Contains(folder)).Select(Path.GetFileName).OfType<string>().ToList();

        // 2. Group them by folder; "CD 1", "CD 2" ... below the same parent count as one book.
        var groups = files.Distinct(StringComparer.OrdinalIgnoreCase)
            .GroupBy(GroupFolder, StringComparer.OrdinalIgnoreCase);

        var books = new List<Book>();
        var skipped = 0;
        var done = 0;

        foreach (var group in groups)
        {
            cancel.ThrowIfCancellationRequested();
            var ordered = group
                .OrderBy(f => Path.GetDirectoryName(f) ?? "", NaturalComparer.Instance)
                .ThenBy(f => Path.GetFileName(f), NaturalComparer.Instance)
                .ToList();

            var read = new List<FileInfoEx>();
            foreach (var file in ordered)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report(Loc.F("s.Svc.Reading", ++done, files.Count, Path.GetFileName(file)));
                var info = ReadFile(file);
                if (info.Duration <= 0) skipped++; else read.Add(info);
            }
            if (read.Count == 0) continue;

            // Each .m4b is normally a whole book; several with the same album are parts of one book.
            var containers = read.Where(f => IsContainer(f.Path)).ToList();
            var loose = read.Except(containers).ToList();

            foreach (var set in containers.GroupBy(f =>
                         string.IsNullOrWhiteSpace(f.Tag?.Album) ? f.Path : f.Tag!.Album.Trim().ToLowerInvariant()))
            {
                AddBook(BuildBook(set.ToList(), group.Key), books, knownKeys);
            }
            if (loose.Count > 0) AddBook(BuildBook(SortByTrackNumber(loose), group.Key), books, knownKeys);
        }

        return (books, skipped, protectedBooks);
    }

    private static bool IsProtected(string path) =>
        ProtectedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static void AddBook(Book book, List<Book> books, ISet<string> knownKeys)
    {
        if (knownKeys.Add(book.Key)) books.Add(book);
    }

    private static bool IsContainer(string path) =>
        Path.GetExtension(path).Equals(".m4b", StringComparison.OrdinalIgnoreCase);

    private static void CollectFiles(string folder, List<string> files, List<string> protectedFiles)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (IsAudio(file)) files.Add(file);
                else if (IsProtected(file)) protectedFiles.Add(file);
            }
            foreach (var sub in Directory.EnumerateDirectories(folder))
                CollectFiles(sub, files, protectedFiles);
        }
        catch
        {
            // Folders we are not allowed to read are skipped.
        }
    }

    private static string GroupFolder(string file)
    {
        var dir = Path.GetDirectoryName(file) ?? "";
        var name = Path.GetFileName(dir);
        var parent = Path.GetDirectoryName(dir);
        return IsDiscFolder(name) && !string.IsNullOrEmpty(parent) ? parent : dir;
    }

    public static bool IsDiscFolder(string name) => DiscFolder.IsMatch(name);

    private static FileInfoEx ReadFile(string path)
    {
        try
        {
            var tag = new Track(path);
            return new FileInfoEx(path, tag, tag.DurationMs / 1000.0);
        }
        catch
        {
            return new FileInfoEx(path, null, 0);
        }
    }

    /// <summary>Uses disc/track numbers when every file has a distinct one, else keeps name order.</summary>
    private static List<FileInfoEx> SortByTrackNumber(List<FileInfoEx> files)
    {
        var keys = files.Select(f => (Disc: f.Tag?.DiscNumber ?? 0, Track: f.Tag?.TrackNumber ?? 0)).ToList();
        if (keys.Any(k => k.Track <= 0) || keys.Distinct().Count() != keys.Count) return files;
        return files.Zip(keys).OrderBy(p => p.Second.Disc).ThenBy(p => p.Second.Track).Select(p => p.First).ToList();
    }

    private static Book BuildBook(List<FileInfoEx> files, string folder)
    {
        var first = files[0];
        var single = files.Count == 1;
        var book = new Book();

        var album = DiscSuffix.Replace(Clean(first.Tag?.Album), "");
        var tagTitle = Clean(first.Tag?.Title);
        book.Title = single
            ? FirstNonEmpty(tagTitle, album, Path.GetFileNameWithoutExtension(first.Path))
            : FirstNonEmpty(album, Path.GetFileName(folder), Path.GetFileNameWithoutExtension(first.Path));
        book.Author = FirstNonEmpty(Clean(first.Tag?.AlbumArtist), Clean(first.Tag?.Artist));

        // Collections often tag every book with the collection's name as the artist and "NN - Title - Author - Year"
        // as the album; the folder usually has the same shape. Trust that shape over the tags.
        if ((SplitCollectionName(book.Title) ?? SplitCollectionName(Path.GetFileName(folder))) is { } named)
        {
            book.Title = named.Title;
            book.Author = named.Author;
        }
        var narrator = Clean(first.Tag?.Composer);
        book.Narrator = narrator.Equals(book.Author, StringComparison.OrdinalIgnoreCase) ? "" : narrator;

        // Track titles are only useful as chapter names when they differ from each other.
        var titles = files.Select(f => Clean(f.Tag?.Title)).ToList();
        var useTagTitles = titles.All(t => t.Length > 0) && titles.Distinct().Count() == titles.Count;

        double offset = 0;
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var name = useTagTitles ? titles[i] : Path.GetFileNameWithoutExtension(file.Path);
            if (single) name = book.Title;
            book.Tracks.Add(new TrackFile { Path = file.Path, Duration = file.Duration, Title = name });

            var embedded = file.Tag?.Chapters?
                .Where(c => c.StartTime / 1000.0 < file.Duration)
                .OrderBy(c => c.StartTime).ToList();
            if (embedded is { Count: >= 2 })
            {
                var number = 0;
                foreach (var chapter in embedded)
                {
                    number++;
                    book.Chapters.Add(new Chapter
                    {
                        Title = FirstNonEmpty(Clean(chapter.Title), $"Chapter {number}"),
                        Start = offset + chapter.StartTime / 1000.0
                    });
                }
            }
            else
            {
                book.Chapters.Add(new Chapter { Title = name, Start = offset });
            }
            offset += file.Duration;
        }

        if (book.Chapters.Count > 0) book.Chapters[0].Start = 0;
        book.Duration = offset;
        book.Series = DiscSuffix.Replace(Clean(first.Tag?.SeriesTitle), "");
        if (double.TryParse(Clean(first.Tag?.SeriesPart), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var part))
            book.SeriesIndex = part;
        Services.Series.Detect(book);
        ChapterNames.Tidy(book);
        book.CoverPath = SaveEmbeddedCover(first.Tag, book.Id) ?? FindCoverFile(first.Path, folder);
        return book;
    }

    private static string? SaveEmbeddedCover(Track? tag, string bookId)
    {
        try
        {
            var picture = tag?.EmbeddedPictures?.FirstOrDefault(p => p.PictureData is { Length: > 64 });
            if (picture == null) return null;
            var data = picture.PictureData;
            var isPng = data[0] == 0x89 && data[1] == 0x50;
            Directory.CreateDirectory(LibraryStore.CoversDir);
            var file = Path.Combine(LibraryStore.CoversDir, bookId + (isPng ? ".png" : ".jpg"));
            File.WriteAllBytes(file, data);
            return file;
        }
        catch
        {
            return null;
        }
    }

    private static string? FindCoverFile(string firstFile, string folder)
    {
        try
        {
            var folders = new[] { Path.GetDirectoryName(firstFile) ?? folder, folder }
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in folders)
            {
                var images = Directory.EnumerateFiles(dir)
                    .Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .ToList();
                if (images.Count == 0) continue;
                var preferred = new[] { "cover", "folder", "front", Path.GetFileNameWithoutExtension(firstFile).ToLowerInvariant() };
                return images.FirstOrDefault(f => preferred.Contains(Path.GetFileNameWithoutExtension(f).ToLowerInvariant()))
                       ?? images.OrderBy(f => f, NaturalComparer.Instance).First();
            }
        }
        catch
        {
            // No cover is fine.
        }
        return null;
    }

    private static string Clean(string? value) => (value ?? "").Replace('\0', ' ').Trim();

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";
}
