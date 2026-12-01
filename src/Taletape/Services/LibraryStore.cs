using System.Collections.ObjectModel;
using System.Text.Json;

namespace Taletape.Services;

/// <summary>
/// Keeps the library and settings in a "Data" folder next to the program, so the whole
/// app (program, library, covers, bookmarks) lives in one place and can be moved as a unit.
/// </summary>
public sealed class LibraryStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DataDir { get; set; } = DefaultDataDir();

    /// <summary>True when the installer put the program here (it leaves an "installed" marker next to the program).</summary>
    public static bool Installed => File.Exists(Path.Combine(AppContext.BaseDirectory, "installed"));

    /// <summary>
    /// The portable copy keeps everything next to the program. An installed copy, or one in a folder it can't write to
    /// (Program Files), keeps the library in %LocalAppData%\Taletape\Data instead, where it survives updates.
    /// </summary>
    private static string DefaultDataDir()
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "Data");
        if (!Installed && (Directory.Exists(beside) || CanWrite(AppContext.BaseDirectory))) return beside;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var data = Path.Combine(local, "Taletape", "Data");
        var old = Path.Combine(local, "Povestitor", "Data");   // the app's name before 1.2
        if (Directory.Exists(data) || !Directory.Exists(old)) return data;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(data)!);
            Directory.Move(old, data);
            return data;
        }
        catch
        {
            return old;   // in use (an older copy is still open) or not movable: keep using it where it is
        }
    }

    public static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $".taletape-write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
    public static string CoversDir => Path.Combine(DataDir, "Covers");
    private static string LibraryFile => Path.Combine(DataDir, "library.json");
    private static string BackupFile => Path.Combine(DataDir, "library.backup.json");

    public ObservableCollection<Book> Books { get; } = new();
    public AppSettings Settings { get; private set; } = new();

    /// <summary>True when no library existed yet, i.e. the app is being started for the first time.</summary>
    public bool IsFirstRun { get; private set; }

    public void Load()
    {
        IsFirstRun = !File.Exists(LibraryFile) && !File.Exists(BackupFile);
        Directory.CreateDirectory(CoversDir);
        var data = TryRead(LibraryFile) ?? TryRead(BackupFile) ?? new LibraryData();
        Settings = data.Settings ?? new AppSettings();
        Books.Clear();
        foreach (var book in data.Books ?? new List<Book>())
        {
            if (book.Tracks.Count == 0) continue;
            ChapterNames.Tidy(book);                  // books added before the tidy-up get it now
            Books.Add(book);
        }
    }

    private static LibraryData? TryRead(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            return JsonSerializer.Deserialize<LibraryData>(File.ReadAllText(file), Json);
        }
        catch
        {
            // Keep the unreadable file for inspection instead of silently overwriting it.
            try { File.Copy(file, file + ".unreadable", true); } catch { }
            return null;
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var data = new LibraryData { Settings = Settings, Books = Books.ToList() };
            var temp = LibraryFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, Json));
            if (File.Exists(LibraryFile)) File.Replace(temp, LibraryFile, BackupFile);
            else File.Move(temp, LibraryFile);
        }
        catch
        {
            // Saving is retried on the next change; a failed save must never stop playback.
        }
    }
}
