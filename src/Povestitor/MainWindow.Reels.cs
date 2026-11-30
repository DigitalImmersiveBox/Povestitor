using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Povestitor.Services;

namespace Povestitor;

/// <summary>The deck's moving parts: reels that wind the tape across as the book plays, and lights that follow playback.</summary>
public partial class MainWindow
{
    // The tape on the deck's cassette, in the drawing's units: from just over the hub to a full reel.
    private const double ReelEmpty = 14, ReelFull = 29;
    // The tape runs past the head at one speed (degrees x drawing units per second at 1x): a full reel turns once in 3.2 s.
    private const double TapeSpeed = 360 * ReelFull / 3.2;

    // How far the tape lifts out of the well when books are switched (Windows units; the well is 151 tall).
    private const double TapeTravel = 160;

    private double _reelSpin;           // 0 still ... 1 full speed, eased so the reels spin up and run down
    private TimeSpan? _lastFrame;
    private bool _reelsTurning;
    private bool _tapeOut;              // the old tape is on its way out: its label and reels stay until the new one goes in
    private double _meterLevel, _flutter;

    private static readonly DoubleAnimation Breathe = Frozen(new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(1.4))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

    private static readonly DoubleAnimationUsingKeyFrames Flicker = Frozen(MakeFlicker());

    /// <summary>Winds the tape on the deck's reels to this point in the book; the second half of a book is side B.</summary>
    private void ShowReels(double progress)
    {
        TapeLeft.Width = TapeLeft.Height = Math.Round(2 * Tape.PackRadius(1 - progress, ReelEmpty, ReelFull), 1);
        TapeRight.Width = TapeRight.Height = Math.Round(2 * Tape.PackRadius(progress, ReelEmpty, ReelFull), 1);
        CassetteSide.Text = progress < 0.5 ? "A" : "B";
    }

    /// <summary>Switching books: the old tape lifts out of the deck and the new one drops in and settles, in about 0.4 s.</summary>
    private void SwapTape()
    {
        if (!SystemParameters.ClientAreaAnimation || !IsVisible || WindowState == WindowState.Minimized) return;
        _tapeOut = true;
        var lift = new DoubleAnimation(-TapeTravel, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        lift.Completed += (_, _) =>
        {
            _tapeOut = false;
            LabelTape();
            CassetteSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-TapeTravel, 0, TimeSpan.FromMilliseconds(240))
                { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 } });
        };
        CassetteSlide.BeginAnimation(TranslateTransform.YProperty, lift);
    }

    /// <summary>Writes the book in the deck on the cassette's label, in its own colour, and winds its reels to where it is.</summary>
    private void LabelTape()
    {
        CassetteTitle.Text = TitleText.Text;
        CassetteAuthor.Text = AuthorText.Text;
        if (Current is not { } book) return;
        CassetteStripe.Fill = book.PlaceholderBrush;
        ShowReels(book.Progress);
    }

    /// <summary>Starts the reels' frame loop; it stops itself once they have run down.</summary>
    private void StartReels()
    {
        if (_reelsTurning) return;
        _reelsTurning = true;
        _lastFrame = null;
        CompositionTarget.Rendering += TurnReels;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        StartReels();
        MiniDeckFollowsWindow();
    }

    private void TurnReels(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        var seconds = _lastFrame is { } last ? Math.Min(0.1, (now - last).TotalSeconds) : 0;
        _lastFrame = now;
        if (seconds <= 0) return;   // called again for the same frame

        // Still when paused, minimised (unless the mini deck shows them), or when Windows animations are off.
        var target = _engine.IsPlaying && SystemParameters.ClientAreaAnimation && (WindowState != WindowState.Minimized || _mini != null) ? 1 : 0;
        _reelSpin += (target - _reelSpin) * Math.Min(1, seconds / 0.2);
        if (target == 0 && _reelSpin < 0.01)
        {
            _reelSpin = _meterLevel = 0;
            Meter.Level = 0;
            _reelsTurning = false;
            CompositionTarget.Rendering -= TurnReels;
            return;
        }

        // The reel with less tape on it turns faster, and both follow the playback speed.
        var run = _reelSpin * _engine.Rate * TapeSpeed * seconds;
        ReelLeft.Angle = (ReelLeft.Angle + run / (TapeLeft.Width / 2)) % 360;
        ReelRight.Angle = (ReelRight.Angle + run / (TapeRight.Width / 2)) % 360;
        _mini?.TurnReels(ReelLeft.Angle, ReelRight.Angle);
        ShowLevel(seconds, target == 1);
    }

    /// <summary>The LCD's meter follows the book's measured waveform: quick to rise, slower to fall, like a real one.</summary>
    private void ShowLevel(double seconds, bool playing)
    {
        if (_wave is not { Peaks: var peaks }) return;
        var level = 0.0;
        if (playing)
        {
            double Peak(int k) => k >= 0 && k < peaks.Length ? peaks[k] / 255.0 : 0;
            var at = _engine.Position * Waveform.PerSecond;
            var i = (int)at;
            // The waveform has two peaks a second, slower than speech: a flutter on top makes it move like a meter.
            _flutter += (Random.Shared.NextDouble() - _flutter) * Math.Min(1, seconds * 10);
            level = (Peak(i) + (Peak(i + 1) - Peak(i)) * (at - i)) * (0.6 + 0.35 * _flutter);
        }
        _meterLevel += (level - _meterLevel) * Math.Min(1, seconds / (level > _meterLevel ? 0.04 : 0.3));
        Meter.Level = _meterLevel;
    }

    /// <summary>The lights follow playback: PLAY breathes, so does the LED on the book in the deck, and the ROOM light.</summary>
    private void UpdateLights()
    {
        var playing = _engine.IsPlaying;
        foreach (var book in _store.Books) book.IsPlaying = playing && book == Current;
        PlayLed.BeginAnimation(OpacityProperty, playing && SystemParameters.ClientAreaAnimation ? Breathe : null);
        UpdateRoomLed();
    }

    /// <summary>The ROOM key's light: off, or the colour of the loudest sound; it flickers like a fire while the fire plays.</summary>
    private void UpdateRoomLed()
    {
        var (key, level) = new[] { ("Fire", Settings.RoomFire), ("Rain", Settings.RoomRain), ("Lcd", Settings.RoomNight) }.MaxBy(s => s.Item2);
        var on = Settings.RoomOn && level > 0;
        RoomLed.Fill = (Brush)FindResource(on ? key : "Faint");
        var fire = on && key == "Fire" && _engine.IsPlaying && SystemParameters.ClientAreaAnimation;
        RoomLed.BeginAnimation(OpacityProperty, fire ? Flicker : null);
    }

    private static DoubleAnimationUsingKeyFrames MakeFlicker()
    {
        var flicker = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (at, value) in new[] { (0.0, 1.0), (0.15, 0.6), (0.3, 0.95), (0.5, 0.75), (0.65, 1.0), (0.95, 0.55), (1.1, 0.9), (1.35, 0.7), (1.6, 1.0) })
            flicker.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
        return flicker;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    /// <summary>For --selftest: switching books lifts the old tape out with its own label, and the new tape lands labelled.</summary>
    internal async Task<string> TapeSwapTestAsync()
    {
        if (Current is not { } from || _store.Books.FirstOrDefault(b => b != from) is not { } to) return "tape swap: needs two books (skipped)";
        if (!SystemParameters.ClientAreaAnimation) return "tape swap: no animation, because Windows animations are off (OK)";
        var oldLabel = CassetteTitle.Text;
        LoadBook(to, false);
        var held = _tapeOut && CassetteTitle.Text == oldLabel;
        await Task.Delay(700);
        var landed = !_tapeOut && CassetteTitle.Text == to.Title && Math.Abs(CassetteSlide.Y) < 0.5;
        return $"tape swap: old label held while lifting {held}, new tape in and labelled {landed}" + (held && landed ? " (OK)" : " (TAPE SWAP WRONG)");
    }

    /// <summary>For --selftest: the reels turn while a book plays, run down after a pause and stay where they stopped.</summary>
    internal async Task<string> ReelTestAsync()
    {
        if (!SystemParameters.ClientAreaAnimation) return "reels: still, because Windows animations are off (OK)";
        var before = ReelLeft.Angle;
        var loudest = 0.0;
        for (var i = 0; i < 5; i++) { await Task.Delay(100); loudest = Math.Max(loudest, _meterLevel); }
        var turned = ReelLeft.Angle != before;
        var meter = _wave == null ? "meter: no waveform measured yet" : loudest > 0.05 ? $"meter moved (to {loudest:0.00})" : "METER STILL";
        _engine.Pause();
        await Task.Delay(1500);
        var stopped = ReelLeft.Angle;
        await Task.Delay(300);
        var stayed = ReelLeft.Angle == stopped && stopped != 0 && !_reelsTurning;
        var rested = Meter.Level == 0;
        _engine.Play();
        return $"reels: turned while playing {turned}, stayed put after a pause {stayed} at {stopped:0} deg, tape {TapeLeft.Width:0.0} / {TapeRight.Width:0.0}"
            + (turned && stayed ? " (OK)" : " (REELS WRONG)") + $"; {meter}, rests on pause {rested}" + (meter.Contains("STILL") || !rested ? " (METER WRONG)" : "");
    }
}
