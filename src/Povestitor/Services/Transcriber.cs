using System.Text.Json;
using Whisper.net;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Povestitor.Services;

/// <summary>One line of the lyric sheet: what was said between two moments of the book (seconds from the start).</summary>
public sealed record TranscriptLine(double S, double E, string T);

/// <summary>A book's lyric sheet, stored as Data\Transcripts\&lt;book id&gt;.json and written after every track so a stopped run can resume.</summary>
public sealed class Transcript
{
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "";
    public int TracksDone { get; set; }
    public bool Complete { get; set; }
    public List<TranscriptLine> Lines { get; set; } = new();

    public static string Folder => Path.Combine(LibraryStore.DataDir, "Transcripts");
    public static string FileFor(string bookId) => Path.Combine(Folder, bookId + ".json");

    public static Transcript? Load(string bookId)
    {
        try { return File.Exists(FileFor(bookId)) ? JsonSerializer.Deserialize<Transcript>(File.ReadAllText(FileFor(bookId))) : null; }
        catch { return null; }
    }

    public void Save(string bookId)
    {
        Directory.CreateDirectory(Folder);
        var temp = FileFor(bookId) + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, FileFor(bookId), true);
    }

    /// <summary>Whether a book has a sheet and if it is finished, from the first bytes of the file (Complete is written before the lines).</summary>
    public static (bool Exists, bool Complete) Peek(string bookId)
    {
        try
        {
            if (!File.Exists(FileFor(bookId))) return (false, false);
            using var stream = File.OpenRead(FileFor(bookId));
            var head = new byte[512];
            var n = stream.Read(head, 0, head.Length);
            return (true, System.Text.Encoding.UTF8.GetString(head, 0, n).Contains("\"Complete\":true"));
        }
        catch { return (false, false); }
    }

    public static void Delete(string bookId)
    {
        try { File.Delete(FileFor(bookId)); } catch { }
    }
}

/// <summary>A sentence on the lyric sheet and the moment it starts (seconds from the start of the book).</summary>
public sealed record Sentence(double Start, string Text);

/// <summary>
/// Turns Whisper's pieces (cut where the narrator breathes) into sentences and paragraphs that read like a book.
/// A sentence that starts inside a piece gets a time interpolated by its position in that piece.
/// </summary>
public static class LyricSheet
{
    private static readonly System.Text.RegularExpressions.Regex SentenceEnd =
        new(@"(?<=[.!?…][""”’)\]]?)\s+(?=[""“‘(\[]?[A-Z0-9ĂÂÎȘȚ])", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static List<List<Sentence>> Build(IReadOnlyList<TranscriptLine> lines, double pauseForParagraph = 1.2, int maxSentences = 6)
    {
        var paragraphs = new List<List<Sentence>>();
        var current = new List<Sentence>();
        System.Text.StringBuilder? open = null;          // a sentence still waiting for its full stop
        double openStart = 0, previousEnd = double.NegativeInfinity;

        void Close()
        {
            if (open == null) return;
            current.Add(new Sentence(openStart, open.ToString()));
            open = null;
        }

        foreach (var line in lines)
        {
            var text = line.T.Trim();
            if (text.Length == 0) continue;
            var pause = line.S - previousEnd;
            previousEnd = line.E;
            var position = 0;
            foreach (var piece in SentenceEnd.Split(text))
            {
                var at = text.IndexOf(piece, position, StringComparison.Ordinal);
                position = at + piece.Length;
                var start = line.S + (line.E - line.S) * at / Math.Max(1, text.Length);
                if (open != null) open.Append(' ').Append(piece);
                else
                {
                    // A new sentence after a long pause, or once a paragraph is long enough, starts a new paragraph.
                    if (current.Count > 0 && ((at == 0 && pause > pauseForParagraph) || current.Count >= maxSentences))
                    {
                        paragraphs.Add(current);
                        current = new List<Sentence>();
                    }
                    open = new System.Text.StringBuilder(piece);
                    openStart = start;
                }
                if (EndsSentence(piece)) Close();
            }
        }
        Close();
        if (current.Count > 0) paragraphs.Add(current);
        return paragraphs;
    }

    private static bool EndsSentence(string piece) =>
        piece.TrimEnd('"', '”', '’', ')', ']').EndsWith('.') || piece.TrimEnd('"', '”', '’', ')', ']').EndsWith('?') ||
        piece.TrimEnd('"', '”', '’', ')', ']').EndsWith('!') || piece.TrimEnd('"', '”', '’', ')', ']').EndsWith('…');
}

/// <summary>
/// Writes a book's lyric sheet with Whisper (whisper.cpp through Whisper.net), on this PC only.
/// Runs only when the listener asks for a book; nothing is sent anywhere.
/// </summary>
public static class Transcriber
{
    private const int Rate = 16000;                        // what Whisper listens at
    private const int ChunkSeconds = 600;                   // long tracks go in 10-minute pieces so memory stays small

    /// <summary>Which graphics card Whisper uses (Vulkan device index); -1 means the processor.</summary>
    public static int GpuDevice { get; set; } = 0;

    /// <summary>The model file: the first ggml-*.bin in Models next to the program or in the data folder.</summary>
    public static string? ModelPath =>
        new[] { Path.Combine(AppContext.BaseDirectory, "Models"), Path.Combine(LibraryStore.DataDir, "Models") }
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "ggml-*.bin"))
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();

    public sealed record Progress(double Fraction, int Track, int Tracks, TranscriptLine Line);

    /// <summary>Transcribes the book's remaining tracks and returns the (complete) transcript.</summary>
    public static async Task<Transcript> RunAsync(Book book, IProgress<Progress>? progress, CancellationToken cancel)
    {
        var model = ModelPath ?? throw new FileNotFoundException("The Whisper model is missing: put a ggml-*.bin file in the Models folder next to Povestitor.exe.");
        var transcript = Transcript.Load(book.Id) is { Complete: false } partial ? partial : new Transcript();
        if (transcript.TracksDone == 0) transcript.Lines.Clear();

        using var factory = WhisperFactory.FromPath(model, new WhisperFactoryOptions { UseGpu = GpuDevice >= 0, GpuDevice = Math.Max(0, GpuDevice) });
        var offsets = new double[book.Tracks.Count];
        for (var i = 1; i < offsets.Length; i++) offsets[i] = offsets[i - 1] + book.Tracks[i - 1].Duration;

        for (var t = transcript.TracksDone; t < book.Tracks.Count; t++)
        {
            cancel.ThrowIfCancellationRequested();
            var track = book.Tracks[t];
            var wav = await ToSpeechWavAsync(track.Path, cancel);
            try
            {
                await foreach (var (start, samples) in ReadChunks(wav))
                {
                    cancel.ThrowIfCancellationRequested();
                    var language = string.IsNullOrEmpty(transcript.Language) ? "auto" : transcript.Language;
                    using var processor = factory.CreateBuilder().WithLanguage(language).Build();
                    await foreach (var segment in processor.ProcessAsync(samples, cancel))
                    {
                        var text = segment.Text.Trim();
                        if (text.Length == 0 || IsNoise(text)) continue;
                        if (string.IsNullOrEmpty(transcript.Language) && !string.IsNullOrEmpty(segment.Language)) transcript.Language = segment.Language;
                        var s = offsets[t] + start + segment.Start.TotalSeconds;
                        var e = offsets[t] + start + segment.End.TotalSeconds;
                        var line = new TranscriptLine(Math.Round(s, 2), Math.Round(e, 2), text);
                        transcript.Lines.Add(line);
                        progress?.Report(new Progress(Math.Clamp(e / Math.Max(1, book.Duration), 0, 1), t + 1, book.Tracks.Count, line));
                    }
                }
            }
            finally
            {
                try { File.Delete(wav); } catch { }
            }
            transcript.TracksDone = t + 1;
            transcript.Complete = transcript.TracksDone == book.Tracks.Count;
            transcript.Save(book.Id);
        }
        return transcript;
    }

    /// <summary>For --whispertest: transcribes the first <paramref name="seconds"/> of a file on each graphics card and reports speed and text.</summary>
    public static async Task<string> BenchmarkAsync(string audioPath, int seconds, int[] devices)
    {
        var report = new System.Text.StringBuilder();
        var model = ModelPath ?? throw new FileNotFoundException("no model");
        report.AppendLine($"model: {Path.GetFileName(model)}");
        var wav = await ToSpeechWavAsync(audioPath, CancellationToken.None);
        try
        {
            float[] samples = Array.Empty<float>();
            await foreach (var (_, chunk) in ReadChunks(wav)) { samples = chunk[..Math.Min(chunk.Length, seconds * Rate)]; break; }
            foreach (var device in devices)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using var factory = WhisperFactory.FromPath(model, new WhisperFactoryOptions { UseGpu = device >= 0, GpuDevice = Math.Max(0, device) });
                // Warm up on 5 seconds: the first run loads the model onto the card and builds its shaders.
                using (var warm = factory.CreateBuilder().WithLanguage("en").Build())
                    await foreach (var _ in warm.ProcessAsync(samples[..(5 * Rate)])) { }
                var load = clock.Elapsed.TotalSeconds;
                clock.Restart();
                using var processor = factory.CreateBuilder().WithLanguage("auto").Build();
                var text = new System.Text.StringBuilder();
                var language = "";
                await foreach (var segment in processor.ProcessAsync(samples)) { text.Append(segment.Text); language = segment.Language; }
                var took = clock.Elapsed.TotalSeconds;
                report.AppendLine($"device {(device < 0 ? "CPU" : device.ToString())}: load {load:0.0}s, then {samples.Length / (double)Rate:0}s of audio in {took:0.0}s ({samples.Length / (double)Rate / took:0}x real time), language {language}; runtime {WhisperFactory.GetRuntimeInfo()?.Split('\n')[0]}");
                report.AppendLine("  " + text.ToString().Trim()[..Math.Min(400, text.ToString().Trim().Length)]);
            }
        }
        finally
        {
            try { File.Delete(wav); } catch { }
        }
        return report.ToString();
    }

    /// <summary>What Whisper writes for music or silence, which does not belong on the lyric sheet.</summary>
    private static bool IsNoise(string text) =>
        text.StartsWith('[') && text.EndsWith(']') || text.StartsWith('(') && text.EndsWith(')') || text.All(c => !char.IsLetterOrDigit(c));

    /// <summary>Makes a 16 kHz mono WAV of one track in the temp folder (FLAC goes through our decoder first, since Windows won't convert it).</summary>
    internal static async Task<string> ToSpeechWavAsync(string path, CancellationToken cancel)
    {
        var temp = Path.Combine(Path.GetTempPath(), "povestitor-speech");
        Directory.CreateDirectory(temp);
        var source = path;
        string? decoded = null;
        if (SpeedCopies.IsFlac(path))
        {
            decoded = Path.Combine(temp, Guid.NewGuid().ToString("N") + ".src.wav");
            await Task.Run(() => FlacDecoder.ToWav(path, decoded, cancel), cancel);
            source = decoded;
        }
        try
        {
            var output = Path.Combine(temp, Guid.NewGuid().ToString("N") + ".wav");
            var outFile = await (await StorageFolder.GetFolderFromPathAsync(temp)).CreateFileAsync(Path.GetFileName(output));
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
            profile.Audio = AudioEncodingProperties.CreatePcm(Rate, 1, 16);
            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(await StorageFile.GetFileFromPathAsync(source), outFile, profile);
            if (!prepared.CanTranscode) throw new InvalidOperationException($"Windows can't read \"{Path.GetFileName(path)}\" for transcription ({prepared.FailureReason}).");
            await prepared.TranscodeAsync().AsTask(cancel);
            return output;
        }
        finally
        {
            if (decoded != null) try { File.Delete(decoded); } catch { }
        }
    }

    /// <summary>Reads a 16-bit mono WAV in pieces of <see cref="ChunkSeconds"/>, as float samples with their start in seconds.</summary>
    internal static async IAsyncEnumerable<(double Start, float[] Samples)> ReadChunks(string wav)
    {
        await using var stream = new FileStream(wav, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        using var reader = new BinaryReader(stream);
        // Find the "data" chunk; Windows' writer may put other chunks before it.
        stream.Position = 12;
        long remaining = 0;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadUInt32();
            if (id == "data") { remaining = Math.Min(size, stream.Length - stream.Position); break; }
            stream.Position += size + (size & 1);
        }
        var chunkBytes = ChunkSeconds * Rate * 2;
        var buffer = new byte[chunkBytes];
        double start = 0;
        while (remaining > 0)
        {
            var want = (int)Math.Min(chunkBytes, remaining);
            var read = 0;
            while (read < want)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read, want - read));
                if (n == 0) break;
                read += n;
            }
            if (read < 2) yield break;
            var samples = new float[read / 2];
            for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(buffer, i * 2) / 32768f;
            yield return (start, samples);
            start += samples.Length / (double)Rate;
            remaining -= read;
        }
    }
}
