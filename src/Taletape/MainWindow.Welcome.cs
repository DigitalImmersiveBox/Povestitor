using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Taletape.Services;

namespace Taletape;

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
        WelcomeTitle.Text = Loc.T(drift ? "s.Welcome.DriftTitle" : "s.Welcome.Title");
        WelcomeLcdLabel.Text = Loc.T(drift ? "s.Welcome.TimerRanOn" : "s.Welcome.SmartRewind");
        WelcomeLcd.Text = drift ? Fmt.Clock(book.Position - book.DriftFrom!.Value) : "-0:" + rewind.ToString("00");
        WelcomeAway.Text = Loc.F("s.Welcome.Away", Away(idle));

        // The last thing you remember: where you last touched it, or just before where the book picks up.
        var remembered = drift ? book.DriftFrom!.Value : Math.Max(0, resume - 1);
        var line = SentenceAt(remembered);
        WelcomeLine.Text = line.Length > 0 ? Loc.F("s.Text.Quote", line) : "";
        WelcomeLine.Visibility = line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var chapter = _engine.ChapterIndexAt(remembered);
        WelcomeWhere.Text = (chapter >= 0 && book.Chapters.Count > 1 ? book.Chapters[chapter].Title + "  ·  " : "") + Fmt.Clock(remembered);

        _nextInSeries = null;
        _endOfTape = null;
        WelcomeContinue.Content = Loc.T("s.Welcome.Continue");
        var driftVisibility = drift ? Visibility.Visible : Visibility.Collapsed;
        DriftTouch.Visibility = DriftTimer.Visibility = driftVisibility;
        WelcomeContinue.Visibility = WelcomeReplay.Visibility = drift ? Visibility.Collapsed : Visibility.Visible;
        if (drift)
        {
            DriftTouch.Content = Loc.F("s.Welcome.FromTouch", Fmt.Clock(book.DriftFrom!.Value));
            DriftTimer.Content = Loc.F("s.Welcome.FromTimer", Fmt.Clock(book.Position));
        }
        WelcomeCard.Visibility = Visibility.Visible;
    }

    private static string Away(TimeSpan idle) =>
        idle.TotalDays >= 2 ? Loc.P((int)idle.TotalDays, "s.Welcome.Days") :
        idle.TotalHours >= 2 ? Loc.P((int)idle.TotalHours, "s.Welcome.Hours") :
        idle.TotalMinutes >= 2 ? Loc.F("s.Welcome.Minutes", (int)idle.TotalMinutes) : Loc.T("s.Welcome.Moment");

    private void HideWelcome()
    {
        WelcomeCard.Visibility = Visibility.Collapsed;
        _nextInSeries = null;
        _endOfTape = null;
    }

    /// <summary>The language changed: the welcome-back card says it again if it is up (END OF TAPE is RelabelShelf's).</summary>
    private void RelabelWelcome()
    {
        if (WelcomeCard.Visibility == Visibility.Visible && _endOfTape == null) ShowWelcome();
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
        if (_lightsDown) LightsUp();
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

    // ---------------------------------------------------------------------- lights down

    private const double ShadeDarkest = 0.6;
    private double _shade;              // 0 lights up ... 1 lights down
    private bool _lightsDown;           // the sleep timer stopped the book: the deck stays dim until it is touched

    /// <summary>Dims the whole window: 0 is fully lit, 1 is lights down for the night.</summary>
    private void DimDeck(double amount, double seconds)
    {
        amount = Math.Clamp(amount, 0, 1);
        if (Math.Abs(amount - _shade) < 0.005) return;
        _shade = amount;
        Shade.BeginAnimation(OpacityProperty, new DoubleAnimation(amount * ShadeDarkest,
            TimeSpan.FromSeconds(SystemParameters.ClientAreaAnimation ? seconds : 0)));
    }

    private void LightsUp()
    {
        _lightsDown = false;
        DimDeck(0, 0.3);
    }

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_lightsDown) LightsUp();
    }

    /// <summary>For --selftest: the deck dims with the sleep timer's fade, stays dim once it stops the book, and lights up on a touch.</summary>
    internal string LightsTest()
    {
        _sleepMode = SleepMode.Timed;
        _sleepRemaining = SleepFadeSeconds / 2 + 0.1;
        RunSleepTimer(0.1);
        var half = _shade;
        RunSleepTimer(SleepFadeSeconds);
        var night = _shade == 1 && _lightsDown;
        if (_lightsDown) LightsUp();
        var ok = Math.Abs(half - 0.5) < 0.05 && night && _shade == 0;
        return $"lights: half way through the fade {half:0.00}, down after the timer {night}, up on a touch {_shade == 0}" + (ok ? " (OK)" : " (LIGHTS WRONG)");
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
