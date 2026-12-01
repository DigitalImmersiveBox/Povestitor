using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Taletape.Services;

namespace Taletape;

/// <summary>The phone remote and keeping your place in sync between PCs.</summary>
public partial class MainWindow
{
    private PhoneRemote? _remote;
    private PositionSync? _sync;
    private double _lastSync = -100;

    // ---------------------------------------------------------------------- phone remote

    private void StartRemote()
    {
        _remote?.Dispose();
        _remote = null;
        if (!Settings.PhoneRemoteOn) { UpdateRemoteUi(); return; }
        Settings.PhoneRemotePin ??= System.Security.Cryptography.RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("000000");
        try
        {
            _remote = new PhoneRemote(Settings.PhoneRemotePin, () => Dispatcher.Invoke(RemoteState), command => Dispatcher.Invoke(() => RemoteCommand(command)));
            _remote.Start(loopbackOnly: _startupArgs.Contains("--remote-loopback"));
        }
        catch (Exception ex)
        {
            _remote = null;
            ShowToast(Loc.F("s.Remote.CantStart", ex.Message), true);
        }
        UpdateRemoteUi();
    }

    private void Remote_Click(object sender, RoutedEventArgs e)
    {
        Settings.PhoneRemoteOn = RemoteCheck.IsChecked == true;
        MarkDirty();
        StartRemote();
    }

    private void RemoteNewPin_Click(object sender, RoutedEventArgs e)
    {
        Settings.PhoneRemotePin = null;
        MarkDirty();
        StartRemote();
    }

    private void UpdateRemoteUi()
    {
        RemoteCheck.IsChecked = Settings.PhoneRemoteOn;
        var on = _remote != null;
        RemoteInfo.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        var addresses = PhoneRemote.Addresses();
        RemoteAddress.Text = addresses.Count == 0 ? Loc.T("s.Remote.NoNetwork") : string.Join("\n", addresses.Take(2));
        RemotePin.Text = Loc.F("s.Remote.Pin", Settings.PhoneRemotePin);
    }

    /// <summary>After a language change: the remote's address and PIN lines.</summary>
    private void RelabelRemote() => UpdateRemoteUi();

    private string RemoteState()
    {
        if (Current is not { } book) return JsonSerializer.Serialize(new { title = "", playing = false });
        var position = _engine.Position;
        var index = _engine.ChapterIndexAt(position);
        var chapters = _chapters.Count > 1 && index >= 0 && index < _chapters.Count;
        var (start, end) = chapters ? (_chapters[index].Start, _chapters[index].End) : (0.0, book.Duration);
        return JsonSerializer.Serialize(new
        {
            title = book.Title,
            author = book.AuthorLine,
            chapter = chapters ? _chapters[index].Title : "",
            time = Fmt.Clock(position - start),
            left = Fmt.Clock(end - position),
            progress = book.Progress,
            playing = _engine.IsPlaying,
            speed = Fmt.Speed(_engine.Rate),
            sleep = _sleepMode == SleepMode.Off ? "" : SleepText.Text,
        });
    }

    private void RemoteCommand(string command)
    {
        if (Current == null) return;
        switch (command)
        {
            case "toggle": _engine.TogglePlay(); break;
            case "back": Skip(-Settings.SkipBack); break;
            case "forward": Skip(Settings.SkipForward); break;
            case "prevchapter": ChapterStep(-1); break;
            case "nextchapter": ChapterStep(1); break;
            case "slower": SetSpeed(_engine.Rate - 0.05); break;
            case "faster": SetSpeed(_engine.Rate + 0.05); break;
            case "speed1": SetSpeed(1); break;
            case "quieter": VolumeSlider.Value = Math.Max(0, VolumeSlider.Value - 0.1); break;
            case "louder": VolumeSlider.Value = Math.Min(1, VolumeSlider.Value + 0.1); break;
            case "mute": ToggleMute(); break;
            case "sleep15": StartSleepTimer(15); break;
            case "sleep30": StartSleepTimer(30); break;
            case "sleepchapter": SleepChapter_Click(this, new RoutedEventArgs()); break;
            case "sleepoff": CancelSleepTimer(); break;
        }
    }

    // ---------------------------------------------------------------------- positions in sync between PCs

    private void StartSync()
    {
        _sync = null;
        if (Settings.SyncFolder is { } folder)
        {
            var device = Array.IndexOf(_startupArgs, "--device");          // tests: pretend to be another PC
            try { _sync = new PositionSync(folder, device >= 0 && device + 1 < _startupArgs.Length ? _startupArgs[device + 1] : null); }
            catch (Exception ex) { ShowToast(Loc.F("s.Remote.CantUseSyncFolder", ex.Message), true); }
        }
        SyncCheck.IsChecked = _sync != null;
        SyncInfo.Text = _sync != null ? Settings.SyncFolder : "";
        SyncInfo.Visibility = _sync != null ? Visibility.Visible : Visibility.Collapsed;
        SyncNow(pushToo: true);
    }

    private void Sync_Click(object sender, RoutedEventArgs e)
    {
        if (SyncCheck.IsChecked == true)
        {
            var folder = PositionSync.DefaultFolder();
            if (folder == null)
            {
                var dialog = new OpenFolderDialog { Title = Loc.T("s.Remote.ChooseSyncFolder") };
                if (dialog.ShowDialog(this) != true) { SyncCheck.IsChecked = false; return; }
                folder = dialog.FolderName;
            }
            Settings.SyncFolder = folder;
        }
        else
        {
            Settings.SyncFolder = null;
        }
        MarkDirty();
        StartSync();
    }

    /// <summary>Takes newer positions from the other PCs (never moving the book that is playing), then shares ours.</summary>
    private void SyncNow(bool pushToo)
    {
        if (_sync == null) return;
        _lastSync = _clock.Elapsed.TotalSeconds;
        _engine.SyncBookPosition();
        var moved = _sync.Pull(_store.Books, book => book != Current || !_engine.IsPlaying);
        foreach (var (book, device) in moved)
        {
            if (book == Current) { _engine.Seek(book.Position); UpdateTimeline(true); }
            ShowToast(Loc.F("s.Remote.PickedUp", book.Title, device, Fmt.Clock(book.Position)));
        }
        if (moved.Count > 0) { SaveNow(); RefreshLibrary(); }
        if (pushToo) _sync.Push(_store.Books);
    }

    /// <summary>Every minute while the app runs; also when the window comes back to the front.</summary>
    private void SyncTick()
    {
        if (_sync != null && _clock.Elapsed.TotalSeconds - _lastSync > 60) SyncNow(pushToo: true);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_ready && _sync != null && _clock.Elapsed.TotalSeconds - _lastSync > 10) SyncNow(pushToo: false);
    }
}
