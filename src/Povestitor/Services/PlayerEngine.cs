using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Povestitor.Services;

/// <summary>
/// Plays a book that may span many files as one continuous timeline.
/// Uses the Windows media engine: it changes speed without changing pitch and
/// connects to the system media controls (keyboard media keys, volume flyout).
/// </summary>
public sealed class PlayerEngine : IDisposable
{
    private readonly MediaPlayer _player = new();
    private readonly SystemMediaTransportControls _smtc;
    private readonly Dispatcher _ui;

    private Book? _book;
    private double[] _offsets = Array.Empty<double>();

    // What we want to be playing.
    private int _trackIndex = -1;
    private bool _wantPlay;
    private double _pendingWithin = -1;      // position inside the track to apply once it has opened

    // What the media engine currently has.
    private string? _loadedPath;
    private bool _opening;
    private DateTime _openStarted;
    private Stream? _stream;
    private MediaSource? _source;

    // Windows can't play FLAC faster than 1×; above 1× a decoded WAV copy of the track plays instead.
    private bool _loadedIsCopy;
    private bool _decoding;
    private readonly HashSet<string> _noCopy = new(StringComparer.OrdinalIgnoreCase);

    // Right after a seek the engine briefly reports the old position; report the target instead.
    private double _holdWithin;
    private DateTime _holdUntil;

    private double _rate = 1, _volume = 1, _fade = 1, _gain = 1;
    private bool _muted;
    private DateTime? _idleSince;
    private string _smtcShown = "";

    public event Action? StateChanged;
    public event Action? BookFinished;
    public event Action<string>? Error;

    public bool SmartRewind { get; set; } = true;
    public int SkipBackSeconds { get; set; } = 15;
    public int SkipForwardSeconds { get; set; } = 30;

    /// <summary>Room sounds that play under the book; they follow its play state, volume and sleep fade.</summary>
    public RoomAmbience Room { get; }

    /// <summary>Where the narrator sits, -1 left to 1 right (most noticeable on headphones).</summary>
    public double NarratorBalance
    {
        get => _player.AudioBalance;
        set => _player.AudioBalance = Math.Clamp(value, -1, 1);
    }

    public PlayerEngine(Dispatcher ui)
    {
        _ui = ui;
        Room = new RoomAmbience(ui);
        _player.AudioCategory = MediaPlayerAudioCategory.Media;
        _player.AutoPlay = false;
        _player.CommandManager.IsEnabled = false;

        _smtc = _player.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsStopEnabled = true;
        _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = true;
        _smtc.IsFastForwardEnabled = _smtc.IsRewindEnabled = true;
        _smtc.ButtonPressed += (_, e) => OnUi(() => OnSystemButton(e.Button));

        _player.MediaOpened += (_, _) => OnUi(OnOpened);
        _player.MediaEnded += (_, _) => OnUi(OnEnded);
        _player.MediaFailed += (_, e) =>
        {
            var message = string.IsNullOrWhiteSpace(e.ErrorMessage) ? e.Error.ToString() : e.ErrorMessage.Trim();
            OnUi(() => OnFailed(message));
        };
    }

    private bool _disposed;

    // Media events can still arrive after the window closed (a file finishing opening at exit); the player is gone by then.
    private void OnUi(Action action) => _ui.BeginInvoke(() => { if (!_disposed) action(); });

    // ------------------------------------------------------------------ state

    public Book? Book => _book;
    public bool IsPlaying => _wantPlay;

    private bool IsLoadedCurrent =>
        !_opening && _book != null && _trackIndex >= 0 && _loadedPath != null &&
        string.Equals(_book.Tracks[_trackIndex].Path, _loadedPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>Position in seconds from the start of the book.</summary>
    public double Position
    {
        get
        {
            if (_book == null) return 0;
            if (_trackIndex < 0) return _book.Position;
            double within;
            if (!IsLoadedCurrent) within = Math.Max(0, _pendingWithin);
            else if (DateTime.UtcNow < _holdUntil) within = _holdWithin;
            else within = _player.PlaybackSession.Position.TotalSeconds;
            return _offsets[_trackIndex] + Math.Clamp(within, 0, _book.Tracks[_trackIndex].Duration);
        }
    }

    public double Rate
    {
        get => _rate;
        set
        {
            _rate = Math.Clamp(Math.Round(value, 2), 0.5, 3.5);
            if (!IsLoadedCurrent) return;
            _player.PlaybackSession.PlaybackRate = _rate;
            // A FLAC track playing as itself can't go faster: switch to its WAV copy from the same spot.
            if (WantsCopy(_trackIndex) && !_loadedIsCopy)
                BeginOpen(_trackIndex, _player.PlaybackSession.Position.TotalSeconds);
        }
    }

    private bool WantsCopy(int index)
    {
        if (_book == null || _rate <= 1.001 || index < 0) return false;
        var track = _book.Tracks[index];
        if (!SpeedCopies.IsFlac(track.Path) || _noCopy.Contains(track.Path)) return false;
        if (track.Duration <= SpeedCopies.MaxSeconds) return true;
        _noCopy.Add(track.Path);
        Error?.Invoke($"\"{Path.GetFileName(track.Path)}\" is a FLAC file over 2 hours long, so it plays at 1× speed at most.");
        return false;
    }

    /// <summary>Makes the WAV copy in the background, then opens the track again (now as the copy) if it is still wanted.</summary>
    private void MakeCopyThenOpen(int index, double within)
    {
        var path = _book!.Tracks[index].Path;
        _decoding = true;
        _opening = true;
        _openStarted = DateTime.UtcNow;
        _loadedPath = path;
        _pendingWithin = within;
        Task.Run(() => SpeedCopies.Make(path)).ContinueWith(task => OnUi(() =>
        {
            _decoding = false;
            _opening = false;
            if (task.IsFaulted)
            {
                _noCopy.Add(path);
                Error?.Invoke($"Can't speed up \"{Path.GetFileName(path)}\": {task.Exception?.InnerException?.Message}. It plays at 1×.");
            }
            if (_book != null && _trackIndex >= 0) BeginOpen(_trackIndex, Math.Max(0, _pendingWithin));
        }));
    }

    /// <summary>Prepares the next FLAC track's copy while this one plays, so the change of file has no wait.</summary>
    private void PrefetchNextCopy()
    {
        if (_book == null || !WantsCopy(_trackIndex + 1 < _book.Tracks.Count ? _trackIndex + 1 : -1)) return;
        var next = _book.Tracks[_trackIndex + 1].Path;
        if (File.Exists(SpeedCopies.PathFor(next))) return;
        Task.Run(() => { try { SpeedCopies.Make(next); } catch { /* it is made again when needed */ } });
    }

    public double Volume { get => _volume; set { _volume = Math.Clamp(value, 0, 1); ApplyVolume(); } }
    public bool Muted { get => _muted; set { _muted = value; ApplyVolume(); } }

    /// <summary>Per-book level (0..1) that brings loud recordings down to the others.</summary>
    public double Gain { get => _gain; set { _gain = Math.Clamp(value, 0, 1); ApplyVolume(); } }

    /// <summary>Extra volume factor (0..1) used to fade out when the sleep timer runs down.</summary>
    public double Fade { get => _fade; set { _fade = Math.Clamp(value, 0, 1); ApplyVolume(); } }

    private void ApplyVolume()
    {
        _player.Volume = _volume * _fade * _gain;
        _player.IsMuted = _muted;
        Room.Follow(_wantPlay, _volume, _muted);       // the room does not fade with the sleep timer: it stays a while, then goes
    }

    // ------------------------------------------------------------------ loading

    public void Load(Book book, bool autoplay)
    {
        SyncBookPosition();
        if (_wantPlay) _player.Pause();

        _book = book;
        _offsets = new double[book.Tracks.Count];
        double sum = 0;
        for (var i = 0; i < book.Tracks.Count; i++) { _offsets[i] = sum; sum += book.Tracks[i].Duration; }

        var start = book.Position >= book.Duration - 2 ? (book.Finished ? book.Position : 0) : book.Position;
        var (index, within) = Locate(start);
        _trackIndex = index;
        _wantPlay = false;
        _idleSince = book.LastPlayed;
        _smtcShown = "";
        RequestTrack(index, within);

        if (autoplay) Play(); else Notify();
    }

    public void Unload()
    {
        SyncBookPosition();
        _book = null;
        _trackIndex = -1;
        _wantPlay = false;
        _pendingWithin = -1;
        if (!_opening) ClearSource();
        Notify();
    }

    private (int Index, double Within) Locate(double position)
    {
        var tracks = _book!.Tracks;
        position = Math.Clamp(position, 0, Math.Max(0, _book.Duration));
        var index = 0;
        for (var i = tracks.Count - 1; i >= 0; i--)
        {
            if (_offsets[i] <= position + 0.001) { index = i; break; }
        }
        var within = position - _offsets[index];
        if (within > tracks[index].Duration - 0.05 && index + 1 < tracks.Count) return (index + 1, 0);
        return (index, Math.Max(0, within));
    }

    /// <summary>Makes sure the given track is (being) opened and positioned.</summary>
    private void RequestTrack(int index, double within)
    {
        _trackIndex = index;
        if (_opening)
        {
            _pendingWithin = within;                 // applied when the current open finishes
        }
        else if (IsLoadedCurrent)
        {
            _pendingWithin = -1;
            _player.PlaybackSession.Position = TimeSpan.FromSeconds(within);
            _holdWithin = within;
            _holdUntil = DateTime.UtcNow.AddMilliseconds(400);
        }
        else
        {
            BeginOpen(index, within);
        }
    }

    private void BeginOpen(int index, double within)
    {
        var path = _book!.Tracks[index].Path;
        var copy = WantsCopy(index) ? SpeedCopies.PathFor(path) : null;
        if (copy != null && !File.Exists(copy)) { MakeCopyThenOpen(index, within); return; }
        var oldStream = _stream;
        var oldSource = _source;
        _stream = null;
        _source = null;
        _trackIndex = index;
        _pendingWithin = within;

        try
        {
            var playPath = copy ?? path;
            _stream = new FileStream(playPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16);
            _source = MediaSource.CreateFromStream(_stream.AsRandomAccessStream(), MimeFor(playPath));
            _loadedIsCopy = copy != null;
            _opening = true;
            _openStarted = DateTime.UtcNow;
            _loadedPath = path;
            _player.Source = _source;
        }
        catch (Exception ex)
        {
            _opening = false;
            _loadedPath = null;
            _wantPlay = false;
            _stream?.Dispose();
            _stream = null;
            _player.Source = null;
            var reason = ex is FileNotFoundException or DirectoryNotFoundException ? "the file was not found" : ex.Message;
            Error?.Invoke($"Can't open \"{Path.GetFileName(path)}\": {reason}");
            Notify();
        }
        finally
        {
            oldSource?.Dispose();
            oldStream?.Dispose();
        }
    }

    private void ClearSource()
    {
        _player.Source = null;
        _source?.Dispose();
        _stream?.Dispose();
        _source = null;
        _stream = null;
        _loadedPath = null;
    }

    private static string MimeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp3" => "audio/mpeg",
        ".m4b" or ".m4a" or ".mp4" => "audio/mp4",
        ".aac" => "audio/aac",
        ".flac" => "audio/flac",
        ".wav" => "audio/wav",
        ".wma" => "audio/x-ms-wma",
        ".ogg" or ".oga" or ".opus" => "audio/ogg",
        _ => ""
    };

    // ------------------------------------------------------------------ engine events

    private void OnOpened()
    {
        _opening = false;
        if (_book == null) { ClearSource(); return; }

        // The user moved to another file while this one was still opening.
        if (!IsLoadedCurrent) { BeginOpen(_trackIndex, Math.Max(0, _pendingWithin)); return; }

        var within = Math.Max(0, _pendingWithin);
        _pendingWithin = -1;
        var session = _player.PlaybackSession;
        if (within > 0.05) session.Position = TimeSpan.FromSeconds(within);
        _holdWithin = within;
        _holdUntil = DateTime.UtcNow.AddMilliseconds(500);
        session.PlaybackRate = _rate;
        ApplyVolume();
        if (_wantPlay) _player.Play();
        if (_loadedIsCopy) PrefetchNextCopy();
        Notify();
    }

    private void OnEnded()
    {
        if (_book == null || !IsLoadedCurrent) return;
        var session = _player.PlaybackSession;
        if (session.NaturalDuration.TotalSeconds - session.Position.TotalSeconds > 3) return;   // stale event

        if (_trackIndex + 1 < _book.Tracks.Count)
        {
            BeginOpen(_trackIndex + 1, 0);           // keeps playing: _wantPlay is unchanged
            return;
        }

        _wantPlay = false;
        _idleSince = null;
        _book.Position = _book.Duration;
        _book.Finished = true;
        Notify();
        BookFinished?.Invoke();
    }

    private void OnFailed(string message)
    {
        var wasOpening = _opening;
        _opening = false;
        if (_book == null) { ClearSource(); return; }

        var failedPath = _loadedPath;
        if (!wasOpening && _pendingWithin < 0)
        {
            // Remember where playback stopped so a retry resumes from there.
            try { _pendingWithin = _player.PlaybackSession.Position.TotalSeconds; } catch { _pendingWithin = 0; }
        }
        _loadedPath = null;
        var wanted = _trackIndex >= 0 ? _book.Tracks[_trackIndex].Path : null;
        if (wasOpening && wanted != null && !string.Equals(wanted, failedPath, StringComparison.OrdinalIgnoreCase))
        {
            BeginOpen(_trackIndex, Math.Max(0, _pendingWithin));
            return;
        }

        if (_pendingWithin < 0) _pendingWithin = 0;
        _wantPlay = false;
        Error?.Invoke($"Can't play \"{Path.GetFileName(failedPath ?? wanted ?? "")}\": {message}");
        Notify();
    }

    /// <summary>Called regularly by the window; recovers if a file never finishes opening.</summary>
    public void Watchdog()
    {
        if (_opening && !_decoding && DateTime.UtcNow - _openStarted > TimeSpan.FromSeconds(20))
            OnFailed("the file took too long to open");
    }

    // ------------------------------------------------------------------ transport

    public void Play()
    {
        if (_book == null) return;

        if (Position >= _book.Duration - 1.5) Seek(0);
        else if (SmartRewind && _idleSince is { } since)
        {
            // Rewind a little after a break so it is easy to pick up the thread again.
            var back = RewindFor(DateTime.Now - since);
            if (back > 0) Seek(Math.Max(0, Position - back));
        }

        _idleSince = null;
        _wantPlay = true;
        _book.Finished = false;
        _book.LastPlayed = DateTime.Now;

        if (IsLoadedCurrent) _player.Play();
        else if (!_opening) BeginOpen(_trackIndex, Math.Max(0, _pendingWithin));
        Notify();
    }

    /// <summary>How far smart rewind goes back after a break of this length.</summary>
    public static int RewindFor(TimeSpan idle) =>
        idle < TimeSpan.FromSeconds(20) ? 0 : idle < TimeSpan.FromMinutes(5) ? 3 : idle < TimeSpan.FromHours(1) ? 10 : 20;

    public void Pause()
    {
        if (_book == null) return;
        if (_wantPlay) { _idleSince = DateTime.Now; _book.LastPlayed = DateTime.Now; }
        _wantPlay = false;
        if (!_opening) _player.Pause();
        SyncBookPosition();
        Notify();
    }

    public void TogglePlay()
    {
        if (_wantPlay) Pause(); else Play();
    }

    public void Seek(double position)
    {
        if (_book == null) return;
        position = Math.Clamp(position, 0, Math.Max(0, _book.Duration - 0.25));
        var (index, within) = Locate(position);
        RequestTrack(index, within);
        _book.Position = position;
        if (position < _book.Duration - 2) _book.Finished = false;
        UpdateSystemControls();
    }

    public void Skip(double seconds) => Seek(Position + seconds);

    public int ChapterIndexAt(double position)
    {
        if (_book == null) return -1;
        var chapters = _book.Chapters;
        for (var i = chapters.Count - 1; i >= 0; i--)
            if (chapters[i].Start <= position + 0.05) return i;
        return chapters.Count > 0 ? 0 : -1;
    }

    public void NextChapter()
    {
        if (_book == null) return;
        var i = ChapterIndexAt(Position);
        if (i + 1 < _book.Chapters.Count) Seek(_book.Chapters[i + 1].Start);
    }

    public void PreviousChapter()
    {
        if (_book == null) return;
        var i = ChapterIndexAt(Position);
        if (i < 0) return;
        var restart = Position - _book.Chapters[i].Start > 3 || i == 0;
        Seek(_book.Chapters[restart ? i : i - 1].Start);
    }

    /// <summary>Copies the live position into the book so it is saved with the library.</summary>
    public void SyncBookPosition()
    {
        if (_book == null || _trackIndex < 0) return;
        if (_book.Finished && !_wantPlay && _book.Position >= _book.Duration - 2) return;
        var position = Position;
        if (Math.Abs(position - _book.Position) > 0.2) _book.Position = position;
    }

    // ------------------------------------------------------------------ system media controls

    private void OnSystemButton(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play: Play(); break;
            case SystemMediaTransportControlsButton.Pause:
            case SystemMediaTransportControlsButton.Stop: Pause(); break;
            case SystemMediaTransportControlsButton.Next: NextChapter(); break;
            case SystemMediaTransportControlsButton.Previous: PreviousChapter(); break;
            case SystemMediaTransportControlsButton.FastForward: Skip(SkipForwardSeconds); break;
            case SystemMediaTransportControlsButton.Rewind: Skip(-SkipBackSeconds); break;
        }
    }

    private void Notify()
    {
        Room.Follow(_wantPlay, _volume, _muted);
        UpdateSystemControls();
        StateChanged?.Invoke();
    }

    /// <summary>Shows the book and chapter in the Windows media overlay.</summary>
    public void UpdateSystemControls()
    {
        try
        {
            _smtc.PlaybackStatus = _book == null ? MediaPlaybackStatus.Closed
                : _wantPlay ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (_book == null) return;

            var chapter = ChapterIndexAt(Position);
            var chapterTitle = chapter >= 0 ? _book.Chapters[chapter].Title : "";
            var key = _book.Id + "|" + chapter + "|" + _book.Title + "|" + _book.Author;
            if (key == _smtcShown) return;
            _smtcShown = key;

            var display = _smtc.DisplayUpdater;
            display.Type = MediaPlaybackType.Music;
            display.MusicProperties.Title = string.IsNullOrEmpty(chapterTitle) || chapterTitle == _book.Title
                ? _book.Title : $"{_book.Title} — {chapterTitle}";
            display.MusicProperties.Artist = _book.Author;
            display.MusicProperties.AlbumTitle = _book.Title;
            display.Update();
            _ = SetThumbnailAsync(_book, key);
        }
        catch
        {
            // The media overlay is a convenience; never let it break playback.
        }
    }

    private async Task SetThumbnailAsync(Book book, string key)
    {
        try
        {
            if (string.IsNullOrEmpty(book.CoverPath) || !File.Exists(book.CoverPath)) return;
            var file = await StorageFile.GetFileFromPathAsync(book.CoverPath);
            if (key != _smtcShown) return;
            _smtc.DisplayUpdater.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
            _smtc.DisplayUpdater.Update();
        }
        catch
        {
            // No thumbnail.
        }
    }

    public void Dispose()
    {
        SyncBookPosition();
        _disposed = true;
        try
        {
            _smtc.IsEnabled = false;
            Room.Dispose();
            _player.Dispose();
            _source?.Dispose();
            _stream?.Dispose();
        }
        catch
        {
            // Shutting down anyway.
        }
    }
}
