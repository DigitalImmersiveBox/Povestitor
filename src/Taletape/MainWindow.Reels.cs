using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Taletape.Services;

namespace Taletape;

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
    private double _whirrTo;            // a skip spins the reels fast for a moment: forwards (+) or back (-)
    private long _whirrUntil;           // Environment.TickCount64
    private bool _runOut;               // the book has ended: the reels run down slowly, then the tape tugs them back
    private string _side = "A";         // the side the label is turning to

    // Skipping whirrs the reels at this many times play speed, for this long.
    private const double WhirrSpeed = 7;
    private const int WhirrMs = 450;

    private static readonly DoubleAnimation Breathe = Frozen(new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(1.4))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

    private static readonly DoubleAnimationUsingKeyFrames Flicker = Frozen(MakeFlicker());

    /// <summary>Winds the tape on the deck's reels to this point in the book; the second half of a book is side B.
    /// While playing (<paramref name="turnOver"/>) the label flips over to the new side instead of just changing.</summary>
    private void ShowReels(double progress, bool turnOver = false)
    {
        TapeLeft.Width = TapeLeft.Height = ReelSize(1 - progress);
        TapeRight.Width = TapeRight.Height = ReelSize(progress);
        var side = progress < 0.5 ? "A" : "B";
        if (side == _side) return;
        _side = side;
        if (!turnOver || !SystemParameters.ClientAreaAnimation || _tapeOut || !IsVisible)
        {
            SideFlip.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CassetteSide.Text = side;
            return;
        }
        // Edge on in 130 ms, the new letter, face on again; a seek back mid-flip lands on whichever side is right by then.
        var away = new DoubleAnimation(0, TimeSpan.FromMilliseconds(130)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        away.Completed += (_, _) =>
        {
            CassetteSide.Text = _side;
            SideFlip.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        };
        SideFlip.BeginAnimation(ScaleTransform.ScaleXProperty, away);
    }

    /// <summary>The tape pack's diameter on a reel holding this fraction of the tape (also the mini deck's).</summary>
    internal static double ReelSize(double fraction) => Math.Round(2 * Tape.PackRadius(fraction, ReelEmpty, ReelFull), 1);

    /// <summary>Skipping whirrs the reels fast for a moment, backwards for a skip back.</summary>
    private void Whirr(double seconds)
    {
        if (!SystemParameters.ClientAreaAnimation || seconds == 0) return;
        _whirrTo = Math.Sign(seconds) * WhirrSpeed;
        _whirrUntil = Environment.TickCount64 + WhirrMs;
        StartReels();
    }

    /// <summary>The book has ended: the reels run down slowly instead of stopping at once, then the tape tugs them back.</summary>
    private void RunOutReels()
    {
        if (SystemParameters.ClientAreaAnimation) _runOut = true;
    }

    /// <summary>The end of the tape pulls both reels back a few degrees and lets go, as the leader comes tight.</summary>
    private void TugReels()
    {
        foreach (var reel in new[] { ReelLeft, ReelRight })
        {
            var at = reel.Angle;
            // FillBehavior.Stop hands the angle back to the frame loop when it is done.
            var tug = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            tug.KeyFrames.Add(new EasingDoubleKeyFrame(at - 9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            tug.KeyFrames.Add(new EasingDoubleKeyFrame(at, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420)), new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 }));
            reel.BeginAnimation(RotateTransform.AngleProperty, tug);
        }
    }

    /// <summary>PLAY seats the cassette: it sinks a little while playing and rises on pause.</summary>
    private void SeatTape(bool playing)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            CassetteSeat.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }
        CassetteSeat.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(playing ? 1.5 : 0, TimeSpan.FromMilliseconds(180))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>Matte grain on the cassette's plastic and paper grain on its label: speckle tiles, the same every time (fixed seeds).</summary>
    private void GrainTape()
    {
        ShellGrain.Fill = ShellGrainBrush;
        LabelGrain.Fill = LabelGrainBrush;
    }

    // Shared with the mini deck, so both cassettes are the same plastic and paper.
    internal static readonly ImageBrush ShellGrainBrush = Speckle((Color)Application.Current.FindResource("GrainInk"), 0.1, 7, new Rect(0, 0, 64, 64));
    // Stretched along the label, so the specks read as paper fibres.
    internal static readonly ImageBrush LabelGrainBrush = Speckle((Color)Application.Current.FindResource("PaperInk"), 0.14, 11, new Rect(0, 0, 96, 20));

    private static ImageBrush Speckle(Color ink, double strength, int seed, Rect tile)
    {
        const int size = 64;
        var random = new Random(seed);
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var speck = random.NextDouble();
            pixels[i] = ink.B;
            pixels[i + 1] = ink.G;
            pixels[i + 2] = ink.R;
            pixels[i + 3] = (byte)(255 * strength * speck * speck * speck);   // mostly clear, a few darker specks
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        return Frozen(new ImageBrush(bitmap) { TileMode = TileMode.Tile, Viewport = tile, ViewportUnits = BrushMappingMode.Absolute });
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

    /// <summary>After a language change, once the deck's title and author lines are relabelled: the cassette label copies them.</summary>
    private void RelabelReels()
    {
        if (!_tapeOut) LabelTape();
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
        var shown = SystemParameters.ClientAreaAnimation && (WindowState != WindowState.Minimized || _mini != null);
        var playing = _engine.IsPlaying && shown;
        var whirring = shown && Environment.TickCount64 < _whirrUntil;
        var target = whirring ? _whirrTo : playing ? 1 : 0;
        if (playing) _runOut = false;
        _reelSpin += (target - _reelSpin) * Math.Min(1, seconds / (_runOut ? 0.6 : 0.2));
        if (target == 0 && Math.Abs(_reelSpin) < 0.01)
        {
            _reelSpin = _meterLevel = 0;
            Meter.Level = 0;
            _reelsTurning = false;
            CompositionTarget.Rendering -= TurnReels;
            if (_runOut) { _runOut = false; TugReels(); }
            return;
        }

        // The reel with less tape on it turns faster, and both follow the playback speed.
        var run = _reelSpin * _engine.Rate * TapeSpeed * seconds;
        ReelLeft.Angle = (ReelLeft.Angle + run / (TapeLeft.Width / 2)) % 360;
        ReelRight.Angle = (ReelRight.Angle + run / (TapeRight.Width / 2)) % 360;
        // The tape across the head opening moves as fast as the tape on the reels (dashes are in units of its thickness, 3).
        TapeRunning.StrokeDashOffset = (TapeRunning.StrokeDashOffset - run * Math.PI / 180 / 3) % 3.67;   // one dash and gap
        _mini?.TurnReels(ReelLeft.Angle, ReelRight.Angle, TapeRunning.StrokeDashOffset);
        ShowLevel(seconds, playing);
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
        SeatTape(playing);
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

    /// <summary>For --selftest (while a book plays): the cassette sits down, the tape runs past the head, a skip whirrs the reels,
    /// and crossing half way turns the label over to side B and back.</summary>
    internal async Task<string> TapeMotionTestAsync()
    {
        if (!SystemParameters.ClientAreaAnimation) return "tape motion: still, because Windows animations are off (OK)";
        if (Current is not { } book || !_engine.IsPlaying) return "tape motion: needs a book playing (skipped)";
        await Task.Delay(300);
        var seated = Math.Abs(CassetteSeat.Y - 1.5) < 0.01;
        var dash = TapeRunning.StrokeDashOffset;
        await Task.Delay(200);
        var running = TapeRunning.StrokeDashOffset != dash;
        Whirr(1);
        await Task.Delay(250);
        var whirred = _reelSpin > WhirrSpeed / 2;
        var from = _engine.Position;
        _engine.Seek(book.Duration * 0.6);
        UpdateTimeline(false);
        await Task.Delay(600);
        var toB = CassetteSide.Text == "B" && SideFlip.ScaleX == 1;
        _engine.Seek(from);
        UpdateTimeline(false);
        await Task.Delay(600);
        var toA = CassetteSide.Text == (book.Progress < 0.5 ? "A" : "B") && SideFlip.ScaleX == 1;
        var ok = seated && running && whirred && toB && toA;
        return $"tape motion: seated {seated}, tape running {running}, skip whirrs {whirred}, turned to B {toB} and back {toA}"
            + (ok ? " (OK)" : " (TAPE MOTION WRONG)");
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
