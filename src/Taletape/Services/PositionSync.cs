using System.Text.Json;
using System.Text.RegularExpressions;

namespace Taletape.Services;

/// <summary>
/// Keeps your place in each book the same on every PC, through a folder they share (OneDrive, a network drive…).
/// Each PC writes only its own file (positions-&lt;PC name&gt;.json), so two PCs never write the same file, and
/// reads the others'; the newest change to a book wins. Books are matched by title, author and length, since the
/// files live in different places on different PCs. Only positions travel: no audio, no library, no notes.
/// </summary>
public sealed class PositionSync
{
    public sealed record Entry(double Position, double Furthest, bool Finished, DateTime UpdatedUtc, string Title);

    private readonly string _folder;
    private readonly string _device;
    private readonly Dictionary<string, Entry> _mine;

    public PositionSync(string folder, string? device = null)
    {
        _folder = folder;
        _device = device ?? Environment.MachineName;
        Directory.CreateDirectory(folder);
        _mine = Read(OwnFile) ?? new Dictionary<string, Entry>();
    }

    private string OwnFile => Path.Combine(_folder, $"positions-{Clips.SafeName(_device)}.json");

    /// <summary>The OneDrive folder for app data, when OneDrive is set up on this PC. It keeps the app's old name, so PCs on older versions still sync.</summary>
    public static string? DefaultFolder()
    {
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        return string.IsNullOrEmpty(oneDrive) || !Directory.Exists(oneDrive) ? null : Path.Combine(oneDrive, "Apps", "Povestitor");
    }

    public static string KeyOf(Book book) =>
        Regex.Replace($"{book.Title}|{book.Author}".ToLowerInvariant(), @"[^\p{L}\p{N}|]+", "") + "|" + Math.Round(book.Duration / 60);

    /// <summary>Writes this PC's positions for the books that moved since the last time.</summary>
    public void Push(IEnumerable<Book> books)
    {
        var changed = false;
        foreach (var book in books)
        {
            var key = KeyOf(book);
            if (_mine.TryGetValue(key, out var known) && Math.Abs(known.Position - book.Position) < 2 && known.Finished == book.Finished) continue;
            _mine[key] = new Entry(Math.Round(book.Position, 1), Math.Round(book.Furthest, 1), book.Finished, DateTime.UtcNow, book.Title);
            changed = true;
        }
        if (!changed) return;
        try
        {
            var temp = OwnFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_mine));
            File.Move(temp, OwnFile, true);
        }
        catch
        {
            // OneDrive may hold the file for a moment; the next push writes it.
        }
    }

    /// <summary>
    /// Takes newer positions from the other PCs. <paramref name="canMove"/> says whether a book may be moved now
    /// (not the one that is playing). Returns the books that moved and the PC each change came from.
    /// </summary>
    public List<(Book Book, string Device)> Pull(IEnumerable<Book> books, Func<Book, bool> canMove)
    {
        var moved = new List<(Book, string)>();
        var newest = new Dictionary<string, (Entry Entry, string Device)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(_folder, "positions-*.json"))
            {
                if (string.Equals(file, OwnFile, StringComparison.OrdinalIgnoreCase)) continue;
                var device = Path.GetFileNameWithoutExtension(file)["positions-".Length..];
                foreach (var (key, entry) in Read(file) ?? new Dictionary<string, Entry>())
                    if (!newest.TryGetValue(key, out var have) || entry.UpdatedUtc > have.Entry.UpdatedUtc) newest[key] = (entry, device);
            }
        }
        catch
        {
            return moved;
        }

        foreach (var book in books)
        {
            var key = KeyOf(book);
            if (!newest.TryGetValue(key, out var theirs)) continue;
            // This PC's own last change to the book: what it wrote, or when it was last played here.
            var ours = _mine.TryGetValue(key, out var mine) ? mine.UpdatedUtc : (book.LastPlayed?.ToUniversalTime() ?? DateTime.MinValue);
            if (theirs.Entry.UpdatedUtc <= ours.AddSeconds(5)) continue;
            if (Math.Abs(theirs.Entry.Position - book.Position) < 2 && theirs.Entry.Finished == book.Finished) { _mine[key] = theirs.Entry; continue; }
            if (!canMove(book)) continue;
            book.Position = theirs.Entry.Position;
            book.Furthest = Math.Max(book.Furthest, theirs.Entry.Furthest);
            book.Finished = theirs.Entry.Finished;
            _mine[key] = theirs.Entry;                    // taken over, so not pushed back as a change of ours
            moved.Add((book, theirs.Device));
        }
        return moved;
    }

    private static Dictionary<string, Entry>? Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file)) : null; }
        catch { return null; }
    }
}
