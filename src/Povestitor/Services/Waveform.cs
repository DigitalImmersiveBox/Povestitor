namespace Povestitor.Services;

/// <summary>
/// A book's waveform (two peaks a second, for the tape) and how loud its reading is (to even out books),
/// measured once in one quick pass over the audio and kept in Data\Waves\&lt;book id&gt;.wave.
/// </summary>
public sealed class Waveform
{
    public const double PerSecond = 2;
    private const int Version = 1;

    public required byte[] Peaks { get; init; }

    /// <summary>The typical level of the reading in dB below full scale (the 75th percentile of 50 ms loudness while speaking).</summary>
    public double LoudnessDb { get; init; }

    private static string FileFor(string bookId) => Path.Combine(LibraryStore.DataDir, "Waves", bookId + ".wave");

    public static Waveform? Load(string bookId)
    {
        try
        {
            if (!File.Exists(FileFor(bookId))) return null;
            using var reader = new BinaryReader(File.OpenRead(FileFor(bookId)));
            if (reader.ReadInt32() != Version) return null;
            var loudness = reader.ReadDouble();
            var peaks = reader.ReadBytes(reader.ReadInt32());
            return new Waveform { Peaks = peaks, LoudnessDb = loudness };
        }
        catch { return null; }
    }

    public void Save(string bookId)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileFor(bookId))!);
        using var writer = new BinaryWriter(File.Create(FileFor(bookId)));
        writer.Write(Version);
        writer.Write(LoudnessDb);
        writer.Write(Peaks.Length);
        writer.Write(Peaks);
    }

    public static void Delete(string bookId)
    {
        try { File.Delete(FileFor(bookId)); } catch { }
    }

    public static async Task<Waveform> MeasureAsync(Book book, CancellationToken cancel)
    {
        const int rate = 16000, frame = rate / 20;
        var peaks = new float[(int)Math.Ceiling(book.Duration * PerSecond) + 1];
        var levels = new List<float>();
        double offset = 0;
        foreach (var track in book.Tracks)
        {
            cancel.ThrowIfCancellationRequested();
            var wav = await Transcriber.ToSpeechWavAsync(track.Path, cancel);
            try
            {
                await foreach (var (start, samples) in Transcriber.ReadChunks(wav))
                {
                    cancel.ThrowIfCancellationRequested();
                    for (var i = 0; i < samples.Length; i++)
                    {
                        var slot = (int)((offset + start + i / (double)rate) * PerSecond);
                        var value = Math.Abs(samples[i]);
                        if (slot < peaks.Length && value > peaks[slot]) peaks[slot] = value;
                    }
                    for (var i = 0; i + frame <= samples.Length; i += frame)
                    {
                        double sum = 0;
                        for (var j = i; j < i + frame; j++) sum += samples[j] * samples[j];
                        levels.Add((float)Math.Sqrt(sum / frame));
                    }
                }
            }
            finally
            {
                try { File.Delete(wav); } catch { }
            }
            offset += track.Duration;
        }

        // Scale so the loudest ordinary peaks fill the tape (a few clicks shouldn't flatten everything else).
        var ordered = peaks.Where(p => p > 0).OrderBy(p => p).ToArray();
        var top = ordered.Length == 0 ? 1 : Math.Max(0.01f, ordered[(int)(ordered.Length * 0.99)]);
        var bytes = peaks.Select(p => (byte)Math.Clamp(p / top * 255, 0, 255)).ToArray();

        // Speaking level: ignore the pauses (the quietest half), then take the 75th percentile.
        var speaking = levels.OrderBy(l => l).Skip(levels.Count / 2).ToArray();
        var level = speaking.Length == 0 ? 0.05 : Math.Max(1e-4, speaking[speaking.Length / 2]);
        return new Waveform { Peaks = bytes, LoudnessDb = 20 * Math.Log10(level) };
    }
}
