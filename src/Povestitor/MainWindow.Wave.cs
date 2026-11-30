using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Povestitor.Services;

namespace Povestitor;

/// <summary>The waveform on the tape and evening out the loudness between books; both come from one quick measuring pass per book.</summary>
public partial class MainWindow
{
    // Loud books are turned down to this speaking level so books sound alike; quiet ones play as they are (the player can't go above 100%).
    private const double TargetLoudnessDb = -18, MinGain = 0.5;      // ordinary audiobooks read at about -16 dB

    private Waveform? _wave;
    private CancellationTokenSource? _waveCts;

    /// <summary>Shows the book's waveform, measuring it in the background the first time (a few seconds per hour of audio).</summary>
    private void LoadWave(Book book)
    {
        _waveCts?.Cancel();
        _wave = Waveform.Load(book.Id);
        ApplyWave();
        if (_wave != null || book.IsMissing) return;

        var cts = _waveCts = new CancellationTokenSource();
        _ = Task.Run(() => Waveform.MeasureAsync(book, cts.Token), cts.Token).ContinueWith(task => Dispatcher.BeginInvoke(() =>
        {
            if (task.IsCompletedSuccessfully)
            {
                try { task.Result.Save(book.Id); } catch { /* measured again next time */ }
                if (Current == book && !cts.IsCancellationRequested) { _wave = task.Result; ApplyWave(); }
            }
        }));
    }

    private void ApplyWave()
    {
        TapeWaveView.SetPeaks(_wave?.Peaks, Waveform.PerSecond);
        TapeWaveView.Visibility = _wave == null ? Visibility.Collapsed : Visibility.Visible;
        ApplyLoudness();
        UpdateTimeline(true);
    }

    private void ApplyLoudness()
    {
        _engine.Gain = Settings.LevelLoudness && _wave is { } wave
            ? Math.Clamp(Math.Pow(10, (TargetLoudnessDb - wave.LoudnessDb) / 20), MinGain, 1)
            : 1;
    }

    private void TapeWave_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Current == null || TapeWaveView.ActualWidth <= 0) return;
        var fraction = e.GetPosition(TapeWaveView).X / TapeWaveView.ActualWidth;
        JumpTo(SeekSlider.Minimum + fraction * (SeekSlider.Maximum - SeekSlider.Minimum));
    }

    private void LevelLoudness_Click(object sender, RoutedEventArgs e)
    {
        Settings.LevelLoudness = LevelLoudnessCheck.IsChecked == true;
        ApplyLoudness();
        MarkDirty();
    }

    /// <summary>For --wavetest: measures every book on the rack and reports its speaking level and the gain it would get.</summary>
    internal async Task<string> WaveTestAsync()
    {
        var text = new System.Text.StringBuilder();
        foreach (var book in _store.Books.ToList())
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var wave = await Waveform.MeasureAsync(book, CancellationToken.None);
                var gain = Math.Clamp(Math.Pow(10, (TargetLoudnessDb - wave.LoudnessDb) / 20), MinGain, 1);
                var expected = (int)Math.Ceiling(book.Duration * Waveform.PerSecond) + 1;
                text.AppendLine($"{(wave.Peaks.Length == expected ? "OK  " : "FAIL")} {book.Title}: {Fmt.Span(book.Duration)} measured in {clock.Elapsed.TotalSeconds:0.0}s, " +
                                $"speaking level {wave.LoudnessDb:0.0} dB, gain {gain:0.00}, {wave.Peaks.Length} peaks, {wave.Peaks.Count(p => p > 20) * 100 / Math.Max(1, wave.Peaks.Length)}% above the floor");
            }
            catch (Exception ex)
            {
                text.AppendLine($"FAIL {book.Title}: {ex.Message}");
            }
        }
        return text.ToString();
    }
}
