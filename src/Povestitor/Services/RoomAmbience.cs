using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Povestitor.Services;

/// <summary>
/// The listening room: fire, rain and night sounds that loop under the narration.
/// The sounds are made by the program itself (no sound files to ship or license), once, when a layer is first turned up.
/// Each layer sits somewhere in the room through its stereo balance; the narrator's own position is set on the book player.
/// </summary>
public sealed class RoomAmbience : IDisposable
{
    public enum Kind { Fire, Rain, Night }

    // Where each sound sits: the hearth behind on the right, rain at the window ahead, the night outside a little right.
    private static readonly (Kind Kind, double Balance)[] Layers = { (Kind.Fire, 0.45), (Kind.Rain, 0.0), (Kind.Night, 0.2) };

    private readonly Dispatcher _ui;
    private readonly MediaPlayer?[] _players = new MediaPlayer?[Layers.Length];
    private readonly bool[] _making = new bool[Layers.Length];
    private readonly double[] _levels = new double[Layers.Length];
    private readonly double[] _boosts = new double[Layers.Length];
    private bool _enabled, _playing, _muted;
    private double _master = 1, _tail;

    public RoomAmbience(Dispatcher ui) => _ui = ui;

    public bool Enabled { get => _enabled; set { _enabled = value; Apply(); } }

    public double LevelOf(Kind kind) => _levels[(int)kind];

    /// <summary>After the sleep timer stops the book, the room plays on at this level (1 down to 0) while the book is paused.</summary>
    public double Tail { get => _tail; set { _tail = Math.Clamp(value, 0, 1); Apply(); } }

    public void SetLevel(Kind kind, double level)
    {
        _levels[(int)kind] = Math.Clamp(level, 0, 1);
        Apply();
    }

    /// <summary>
    /// Brings a sound up while the story describes it (a fire, rain, the night): the layer plays at least at this level.
    /// 0 lets it go back to the listener's own level.
    /// </summary>
    public void SetBoost(Kind kind, double level)
    {
        _boosts[(int)kind] = Math.Clamp(level, 0, 1);
        Apply();
    }

    public double BoostOf(Kind kind) => _boosts[(int)kind];

    /// <summary>Called by the book player: the room plays only while the book plays, at the book's volume and sleep fade.</summary>
    public void Follow(bool playing, double master, bool muted)
    {
        _playing = playing;
        _master = Math.Clamp(master, 0, 1);
        _muted = muted;
        Apply();
    }

    private void Apply()
    {
        for (var i = 0; i < Layers.Length; i++)
        {
            var level = Math.Max(_levels[i], _boosts[i]);
            var gain = _playing ? 1 : _tail;
            var audible = _enabled && gain > 0.001 && level > 0.001;
            var player = _players[i];
            if (player == null)
            {
                if (audible) Make(i);
                continue;
            }
            // Ambience sits well under the voice: full scale on the slider is about half the narrator's level.
            player.Volume = level * level * 0.55 * _master * gain;
            player.IsMuted = _muted;
            if (audible) player.Play(); else player.Pause();
        }
    }

    private void Make(int index)
    {
        if (_making[index]) return;
        _making[index] = true;
        var (kind, balance) = Layers[index];
        Task.Run(() => AmbienceSynth.Wav(kind)).ContinueWith(task => _ui.BeginInvoke(() =>
        {
            _making[index] = false;
            if (task.IsFaulted || _players[index] != null) return;
            var player = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Media,
                AutoPlay = false,
                IsLoopingEnabled = true,
                AudioBalance = balance,
            };
            player.CommandManager.IsEnabled = false;          // keep the media keys for the book
            player.Source = MediaSource.CreateFromStream(new MemoryStream(task.Result).AsRandomAccessStream(), "audio/wav");
            _players[index] = player;
            Apply();
        }));
    }

    public void Dispose()
    {
        foreach (var player in _players) player?.Dispose();
    }
}

/// <summary>Makes seamless loops of room sound as 16-bit stereo WAV.</summary>
public static class AmbienceSynth
{
    public const int Rate = 44100;
    private const int Seconds = 24, CrossfadeSeconds = 2;

    public static byte[] Wav(RoomAmbience.Kind kind)
    {
        var (left, right) = Samples(kind);
        return ToWav(left, right);
    }

    /// <summary>The loop as float samples (-1..1), exposed for the self-test.</summary>
    public static (float[] Left, float[] Right) Samples(RoomAmbience.Kind kind)
    {
        var length = (Seconds + CrossfadeSeconds) * Rate;
        var (left, right) = kind switch
        {
            RoomAmbience.Kind.Fire => Fire(length),
            RoomAmbience.Kind.Rain => Rain(length),
            _ => Night(length),
        };
        // Dense noise sounds much louder than sparse crackles at the same peak, so rain and night get a lower ceiling.
        var peak = kind switch { RoomAmbience.Kind.Rain => 0.36f, RoomAmbience.Kind.Night => 0.64f, _ => 0.8f };
        return (Normalize(Loop(left), peak), Normalize(Loop(right), peak));
    }

    // ------------------------------------------------------------------ the three rooms

    private static (float[], float[]) Fire(int n)
    {
        var rng = new Random(11);
        var bed = new float[n];
        double brown = 0, low = 0, flicker = 0;
        var aLow = OnePole(380);
        for (var i = 0; i < n; i++)
        {
            brown = (brown + 0.02 * White(rng)) / 1.02;
            low += aLow * (brown * 3.5 - low);
            flicker += 0.0004 * (White(rng) - flicker * 0.02);           // slow wander of the flames
            bed[i] = (float)(low * (0.75 + 0.25 * Math.Sin(i * 2 * Math.PI * 0.21 / Rate) + Math.Clamp(flicker, -0.2, 0.2)));
        }
        // Crackles: short bright snaps, now and then a bigger pop.
        AddBursts(bed, rng, perSecond: 7, minMs: 2, maxMs: 10, gain: 0.9, bright: true);
        AddBursts(bed, rng, perSecond: 0.5, minMs: 25, maxMs: 60, gain: 0.7, bright: false);
        return (bed, (float[])bed.Clone());
    }

    private static (float[], float[]) Rain(int n)
    {
        var rng = new Random(23);
        float[] Channel()
        {
            var s = new float[n];
            double b0 = 0, b1 = 0, b2 = 0, soft = 0, rumble = 0;
            var aSoft = OnePole(1800);
            var aRumble = OnePole(140);
            var phase = rng.NextDouble() * Math.PI * 2;
            for (var i = 0; i < n; i++)
            {
                var w = White(rng);
                b0 = 0.99765 * b0 + w * 0.0990460;
                b1 = 0.96300 * b1 + w * 0.2965164;
                b2 = 0.57000 * b2 + w * 1.0526913;
                var pink = (b0 + b1 + b2 + w * 0.1848) * 0.18;
                // Band 140 Hz to 1.8 kHz: steady rain heard from indoors, not hiss on a tin roof.
                soft += aSoft * (pink - soft);
                rumble += aRumble * (soft - rumble);
                var swell = 0.85 + 0.15 * Math.Sin(i * 2 * Math.PI * 0.05 / Rate + phase);
                s[i] = (float)((soft - rumble) * swell);
            }
            AddBursts(s, rng, perSecond: 22, minMs: 4, maxMs: 12, gain: 0.12, bright: false);   // soft patter on the window
            AddBursts(s, rng, perSecond: 10, minMs: 1, maxMs: 2, gain: 0.03, bright: true);     // just a hint of detail
            return s;
        }
        return (Channel(), Channel());
    }

    private static (float[], float[]) Night(int n)
    {
        var rng = new Random(37);
        var left = new float[n];
        double brown = 0, low = 0;
        var aLow = OnePole(200);
        for (var i = 0; i < n; i++)
        {
            brown = (brown + 0.02 * White(rng)) / 1.02;
            low += aLow * (brown * 3.5 - low);
            left[i] = (float)(low * 0.35 * (0.8 + 0.2 * Math.Sin(i * 2 * Math.PI * 0.07 / Rate)));   // faint wind
        }
        var right = (float[])left.Clone();
        AddCrickets(left, rng, pitch: 4300, period: 0.72, gain: 0.35);
        AddCrickets(right, rng, pitch: 4800, period: 0.93, gain: 0.3);
        AddCrickets(left, rng, pitch: 3900, period: 1.31, gain: 0.12);   // one further away
        return (left, right);
    }

    // ------------------------------------------------------------------ building blocks

    private static double White(Random rng) => rng.NextDouble() * 2 - 1;

    /// <summary>Coefficient of a one-pole low-pass at the given cut-off.</summary>
    private static double OnePole(double hz) => 1 - Math.Exp(-2 * Math.PI * hz / Rate);

    private static void AddBursts(float[] s, Random rng, double perSecond, double minMs, double maxMs, double gain, bool bright)
    {
        var count = (int)(s.Length / (double)Rate * perSecond);
        for (var k = 0; k < count; k++)
        {
            var start = rng.Next(s.Length);
            var len = (int)((minMs + rng.NextDouble() * (maxMs - minMs)) / 1000 * Rate);
            var amp = gain * Math.Pow(rng.NextDouble(), 2);
            double prev = 0, low = 0;
            var aLow = OnePole(bright ? 6000 : 900);
            for (var j = 0; j < len && start + j < s.Length; j++)
            {
                var w = White(rng);
                low += aLow * (w - low);
                var x = bright ? w - prev : low;                         // bright: differenced noise snaps; dull: a thump
                prev = w;
                s[start + j] += (float)(x * amp * Math.Exp(-5.0 * j / len));
            }
        }
    }

    private static void AddCrickets(float[] s, Random rng, double pitch, double period, double gain)
    {
        var pulse = (int)(0.018 * Rate);
        var gap = (int)(0.012 * Rate);
        for (var t = rng.NextDouble() * period; t < s.Length / (double)Rate; t += period * (0.9 + 0.2 * rng.NextDouble()))
        {
            var start = (int)(t * Rate);
            var pulses = 3 + rng.Next(2);
            for (var p = 0; p < pulses; p++)
            {
                var at = start + p * (pulse + gap);
                for (var j = 0; j < pulse && at + j < s.Length; j++)
                {
                    var window = Math.Sin(Math.PI * j / pulse);
                    s[at + j] += (float)(Math.Sin(2 * Math.PI * pitch * (at + j) / Rate) * window * window * gain);
                }
            }
        }
    }

    /// <summary>Folds the extra tail onto the start so the end flows into the beginning without a click.</summary>
    private static float[] Loop(float[] s)
    {
        var fade = CrossfadeSeconds * Rate;
        var length = s.Length - fade;
        var loop = new float[length];
        Array.Copy(s, loop, length);
        for (var i = 0; i < fade; i++)
        {
            var t = (double)i / fade;
            // Equal-power crossfade: the tail fades out over the start, which fades in.
            loop[i] = (float)(s[length + i] * Math.Cos(t * Math.PI / 2) + s[i] * Math.Sin(t * Math.PI / 2));
        }
        return loop;
    }

    private static float[] Normalize(float[] s, float target)
    {
        var peak = 0f;
        foreach (var x in s) peak = Math.Max(peak, Math.Abs(x));
        if (peak > 0) for (var i = 0; i < s.Length; i++) s[i] = s[i] / peak * target;
        return s;
    }

    private static byte[] ToWav(float[] left, float[] right)
    {
        var frames = left.Length;
        using var ms = new MemoryStream(44 + frames * 4);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + frames * 4);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);            // PCM
        w.Write((short)2);            // stereo
        w.Write(Rate);
        w.Write(Rate * 4);            // bytes per second
        w.Write((short)4);            // bytes per frame
        w.Write((short)16);           // bits per sample
        w.Write("data"u8);
        w.Write(frames * 4);
        for (var i = 0; i < frames; i++)
        {
            w.Write((short)Math.Clamp(left[i] * 32767, -32768, 32767));
            w.Write((short)Math.Clamp(right[i] * 32767, -32768, 32767));
        }
        w.Flush();
        return ms.ToArray();
    }
}
