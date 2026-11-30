// Builds the sample audiobooks in the Samples folder from the chapter WAVs in tools\work
// (created by make-sample-speech.ps1):
//   1. "The Lighthouse Radio.m4b"            - one file with embedded chapters and cover art
//   2. "The Lighthouse Radio (MP3 chapters)" - a folder with one MP3 per chapter and a cover image
//
// Usage: dotnet run --project tools\MakeSamples -- <work folder> <samples folder>

using ATL;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

const string BookTitle = "The Lighthouse Radio";
const string Author = "Povestitor Sample";
const string Narrator = "Windows Speech";

var work = Path.GetFullPath(args.Length > 0 ? args[0] : "work");
var samples = Path.GetFullPath(args.Length > 1 ? args[1] : "Samples");
var wavs = Directory.GetFiles(work, "?? - *.wav").OrderBy(f => f).ToList();
if (wavs.Count == 0) { Console.Error.WriteLine($"No chapter WAVs found in {work}"); return 1; }
var cover = Path.Combine(work, "cover.png");
Directory.CreateDirectory(samples);

// ---- MP3 book: one file per chapter ----
var mp3Folder = Path.Combine(samples, BookTitle + " (MP3 chapters)");
Directory.CreateDirectory(mp3Folder);
var number = 0;
foreach (var wav in wavs)
{
    number++;
    var mp3 = Path.Combine(mp3Folder, Path.GetFileNameWithoutExtension(wav) + ".mp3");
    await TranscodeAsync(wav, mp3, MediaEncodingProfile.CreateMp3(AudioEncodingQuality.Medium));
    var tag = new Track(mp3)
    {
        Title = ChapterTitle(wav),
        Album = BookTitle + " (MP3 chapters)",
        Artist = Author,
        AlbumArtist = Author,
        Composer = Narrator,
        TrackNumber = number,
        Genre = "Audiobook"
    };
    tag.Save();
    Console.WriteLine($"wrote {mp3}");
}
if (File.Exists(cover)) File.Copy(cover, Path.Combine(mp3Folder, "cover.png"), true);

// ---- M4B book: one file with chapter marks ----
var combined = Path.Combine(work, "combined.wav");
var starts = ConcatenateWavs(wavs, combined);
var m4a = Path.Combine(work, "combined.m4a");
await TranscodeAsync(combined, m4a, MediaEncodingProfile.CreateM4a(AudioEncodingQuality.Medium));
var m4b = Path.Combine(samples, BookTitle + ".m4b");
File.Copy(m4a, m4b, true);

var book = new Track(m4b)
{
    Title = BookTitle,
    Album = BookTitle,
    Artist = Author,
    AlbumArtist = Author,
    Composer = Narrator,
    Genre = "Audiobook"
};
book.Chapters = new List<ChapterInfo>();
for (var i = 0; i < wavs.Count; i++)
    book.Chapters.Add(new ChapterInfo((uint)Math.Round(starts[i] * 1000), ChapterTitle(wavs[i])));
if (File.Exists(cover))
    book.EmbeddedPictures.Add(PictureInfo.fromBinaryData(File.ReadAllBytes(cover), PictureInfo.PIC_TYPE.Front));
book.Save();
Console.WriteLine($"wrote {m4b} with {wavs.Count} chapters");

File.Delete(combined);
File.Delete(m4a);
return 0;

static string ChapterTitle(string wav)
{
    var name = Path.GetFileNameWithoutExtension(wav);      // "01 - The Radio"
    return name[(name.IndexOf(" - ", StringComparison.Ordinal) + 3)..];
}

static async Task TranscodeAsync(string source, string target, MediaEncodingProfile profile)
{
    var input = await StorageFile.GetFileFromPathAsync(source);
    var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(target)!);
    var output = await folder.CreateFileAsync(Path.GetFileName(target), CreationCollisionOption.ReplaceExisting);
    var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(input, output, profile);
    if (!prepared.CanTranscode) throw new InvalidOperationException($"Cannot convert {source}: {prepared.FailureReason}");
    await prepared.TranscodeAsync();
}

// Joins PCM WAV files that share one format; returns where each one starts, in seconds.
static List<double> ConcatenateWavs(List<string> files, string target)
{
    byte[]? format = null;
    var bytesPerSecond = 0;
    var chunks = new List<byte[]>();
    var starts = new List<double>();
    long total = 0;

    foreach (var file in files)
    {
        using var reader = new BinaryReader(File.OpenRead(file));
        reader.ReadBytes(12);                                        // RIFF, size, WAVE
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadInt32();
            if (id == "fmt ")
            {
                var bytes = reader.ReadBytes(size);
                format ??= bytes;
                bytesPerSecond = BitConverter.ToInt32(bytes, 8);
            }
            else if (id == "data")
            {
                starts.Add((double)total / bytesPerSecond);
                var data = reader.ReadBytes(size);
                chunks.Add(data);
                total += data.Length;
                break;
            }
            else
            {
                reader.BaseStream.Seek(size + (size & 1), SeekOrigin.Current);
            }
        }
    }

    using var writer = new BinaryWriter(File.Create(target));
    writer.Write("RIFF"u8);
    writer.Write((int)(4 + 8 + format!.Length + 8 + total));
    writer.Write("WAVE"u8);
    writer.Write("fmt "u8);
    writer.Write(format.Length);
    writer.Write(format);
    writer.Write("data"u8);
    writer.Write((int)total);
    foreach (var chunk in chunks) writer.Write(chunk);
    return starts;
}
