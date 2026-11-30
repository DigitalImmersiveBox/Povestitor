using System.Net.Http;
using System.Security.Cryptography;

namespace Povestitor.Services;

/// <summary>
/// Fetches the Whisper model the lyric sheet needs, only when the listener presses the button that says what it is,
/// where it comes from and how big it is. Checked against its known SHA-256 before it is used.
/// </summary>
public static class ModelDownload
{
    public const string FileName = "ggml-large-v3-turbo-q5_0.bin";
    public const string Url = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + FileName;
    public const long Size = 574_041_195;
    private const string Sha256 = "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2";

    /// <summary>Where it goes: the Models folder next to the program if that can be written, else the data folder.</summary>
    public static string Folder
    {
        get
        {
            var beside = Path.Combine(AppContext.BaseDirectory, "Models");
            return LibraryStore.CanWrite(AppContext.BaseDirectory) && !LibraryStore.Installed ? beside : Path.Combine(LibraryStore.DataDir, "Models");
        }
    }

    public static async Task RunAsync(IProgress<double> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Folder);
        await Download.ToFileAsync(Url, Path.Combine(Folder, FileName), Sha256, Size, progress, TimeSpan.FromMinutes(30), cancel);
    }
}

/// <summary>A download through a .part file that only takes its real name once its SHA-256 matches (the model, updates).</summary>
public static class Download
{
    public static async Task ToFileAsync(string url, string target, string sha256, long size, IProgress<double> progress, TimeSpan timeout, CancellationToken cancel)
    {
        var part = target + ".part";
        using var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Povestitor/1.1");
        using (var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? size;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
            var buffer = new byte[1 << 20];
            long done = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, n), cancel);
                done += n;
                progress.Report(Math.Min(0.99, done / (double)total));
            }
        }

        await using (var check = File.OpenRead(part))
        {
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel)).ToLowerInvariant();
            if (hash != sha256.ToLowerInvariant())
            {
                File.Delete(part);
                throw new InvalidDataException("the downloaded file is not the expected one (its checksum differs), so it was deleted");
            }
        }
        File.Move(part, target, true);
        progress.Report(1);
    }
}
