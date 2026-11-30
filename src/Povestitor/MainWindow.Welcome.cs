using System.Windows;
using System.Windows.Input;
using Povestitor.Services;

namespace Povestitor;

/// <summary>
/// Coming back to a book: the welcome-back card (smart rewind on the LCD, the last line heard, replay the last minute),
/// "where did you drift off?" after a long sleep timer, and the room that plays on for a while after the book stops.
/// </summary>
public partial class MainWindow
{
    private const double RoomTailSeconds = 600, RoomTailFadeSeconds = 60;
    private static readonly TimeSpan WelcomeAfter = TimeSpan.FromMinutes(20);

    private double _touchPosition;          // where the book was the last time the listener touched the app
    private double _roomTailStarted = -1;

    // ---------------------------------------------------------------------- welcome back

    /// <summary>Shows the card when the current book is part way through and was last played a while ago, or has a drift-off spot.</summary>
    private void ShowWelcome()
    {
        if (Current is not { } book || book.Finished || book.Position < 5 || book.IsMissing) return;
        var idle = DateTime.Now - (book.LastPlayed ?? DateTime.Now);
        var drift = book.DriftFrom is { } from && from < book.Position - 60;
        if (!drift && idle < WelcomeAfter) return;

        var rewind = Settings.SmartRewind ? PlayerEngine.RewindFor(idle) : 0;
        var resume = Math.Max(0, book.Position - rewind);
        WelcomeTitle.Text = drift ? "WHERE DID YOU DRIFT OFF?" : "WELCOME BACK";
        WelcomeLcdLabel.Text = drift ? "TIMER RAN ON" : "SMART REWIND";
        WelcomeLcd.Text = drift ? Fmt.Clock(book.Position - book.DriftFrom!.Value) : "-0:" + rewind.ToString("00");
        WelcomeAway.Text = "AWAY " + Away(idle);

        // The last thing you remember: where you last touched it, or just before where the book picks up.
        var remembered = drift ? book.DriftFrom!.Value : Math.Max(0, resume - 1);
        var line = SentenceAt(remembered);
        WelcomeLine.Text = line.Length > 0 ? "“" + line + "”" : "";
        WelcomeLine.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var chapter = _engine.ChapterIndexAt(remembered);
        WelcomeWhere.Text = (chapter >= 0 && book.Chapters.Count > 1 ? book.Chapters[chapter].Title + "  ·  " : "") + Fmt.Clock(remembered);

        _nextInSeries = null;
        WelcomeContinue.Content = "CONTINUE";
        var driftVisibility = drift ? Visibility.Visible : Visibility.Collapsed;
        DriftTouch.Visibility = DriftTimer.Visibility = driftVisibility;
        WelcomeContinue.Visibility = WelcomeReplay.Visibility = drift ? Visibility.Collapsed : Visibility.Visible;
        if (drift)
        {
            DriftTouch.Content = $"FROM {Fmt.Clock(book.DriftFrom!.Value)}, WHERE I LAST TOUCHED IT";
            DriftTimer.Content = $"FROM {Fmt.Clock(book.Position)}, WHERE THE TIMER STOPPED";
        }
        WelcomeCard.Visibility = Visibility.Visible;
    }

    private static string Away(TimeSpan idle) =>
        idle.TotalDays >= 2 ? $"{(int)idle.TotalDays} DAYS" :
        idle.TotalHours >= 2 ? $"{(int)idle.TotalHours} HOURS" :
        idle.TotalMinutes >= 2 ? $"{(int)idle.TotalMinutes} MIN" : "A MOMENT";

    private void HideWelcome()
    {
        WelcomeCard.Visibility = Visibility.Collapsed;
        _nextInSeries = null;
    }

    private void WelcomeClose_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } book) book.DriftFrom = null;
        HideWelcome();
        MarkDirty();
    }

    private void WelcomeContinue_Click(object sender, RoutedEventArgs e)
    {
        if (_nextInSeries is { } next) LoadBook(next, true);
        else _engine.Play();
    }

    private void WelcomeReplay_Click(object sender, RoutedEventArgs e)
    {
        if (Current == null) return;
        // Exactly one minute back: no smart rewind on top of it.
        var smart = _engine.SmartRewind;
        _engine.SmartRewind = false;
        _engine.Seek(Math.Max(0, _engine.Position - 60));
        _engine.Play();
        _engine.SmartRewind = smart;
        UpdateTimeline(false);
    }

    private void DriftTouch_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { DriftFrom: { } from } book) return;
        book.DriftFrom = null;
        JumpTo(from);
        _engine.Play();
    }

    private void DriftTimer_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } book) book.DriftFrom = null;
        _engine.Play();
    }

    // ---------------------------------------------------------------------- where did you drift off?

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _keyboardNav = false;
        NoteTouch();
    }

    private void NoteTouch()
    {
        if (Current != null) _touchPosition = _engine.Position;
    }

    /// <summary>The sleep timer just stopped the book: if it ran on a few minutes past the last touch, you may have been asleep since then.</summary>
    private void NoteDriftOff()
    {
        if (Current is not { } book) return;
        book.DriftFrom = _engine.Position - _touchPosition > 180 ? _touchPosition : null;
        if (book.DriftFrom != null) ShowWelcome();
    }

    // ---------------------------------------------------------------------- the room plays on

    private void StartRoomTail()
    {
        if (!Settings.RoomOn) return;
        _roomTailStarted = _clock.Elapsed.TotalSeconds;
        _engine.Room.Tail = 1;
    }

    private void StopRoomTail()
    {
        if (_roomTailStarted < 0) return;
        _roomTailStarted = -1;
        _engine.Room.Tail = 0;
    }

    /// <summary>Ten minutes of room after the book stops, the last minute fading out.</summary>
    private void UpdateRoomTail()
    {
        if (_roomTailStarted < 0) return;
        var left = RoomTailSeconds - (_clock.Elapsed.TotalSeconds - _roomTailStarted);
        if (left <= 0) { StopRoomTail(); return; }
        _engine.Room.Tail = Math.Min(1, left / RoomTailFadeSeconds);
    }
}
