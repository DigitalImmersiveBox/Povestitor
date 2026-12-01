using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace Taletape.Services;

/// <summary>
/// New versions from the GitHub Releases page, asked for only when the listener turns the check on (Settings, UPDATES).
/// The request carries nothing but a generic user agent. The installer is downloaded only when the listener presses the
/// key, and only runs if it matches the SHA-256 GitHub publishes for it.
/// </summary>
public static class Updates
{
    private const string Repo = "DigitalImmersiveBox/Povestitor";   // the repository keeps the app's old name: older copies check here
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";

    public sealed record Release(Version Version, string Page, string? SetupUrl, string? SetupSha256, long SetupSize);

    /// <summary>This copy's version (major.minor.build; the release workflow sets the build number).</summary>
    public static Version Current => Three(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0));

    private static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>The latest release when it is newer than this copy, else null.</summary>
    public static async Task<Release?> NewerAsync(CancellationToken cancel)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Taletape/1.1");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var latest = Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", cancel));
        return latest != null && latest.Version > Current ? latest : null;
    }

    /// <summary>Reads GitHub's answer. Links that don't point into this repository's releases are ignored.</summary>
    public static Release? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (tag is null || !Version.TryParse(tag.TrimStart('v'), out var version)) return null;
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() : null;
        if (page is null || !Ours(page, "releases/tag/")) page = ReleasesPage;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                if (!name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase) || !Ours(url, "releases/download/")) continue;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest[7..] : null;
                return new Release(Three(version), page, url, sha, asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0);
            }
        }
        return new Release(Three(version), page, null, null, 0);
    }

    private static bool Ours(string url, string under) =>
        url.StartsWith($"https://github.com/{Repo}/{under}", StringComparison.Ordinal) && !url.Contains("..", StringComparison.Ordinal);

    /// <summary>Downloads the installer into the temp folder, checked against GitHub's SHA-256, and returns where it is.</summary>
    public static async Task<string> DownloadSetupAsync(Release release, IProgress<double> progress, CancellationToken cancel)
    {
        if (release.SetupUrl is null || release.SetupSha256 is null)
            throw new InvalidDataException(Loc.T("s.Svc.NoCheckedInstaller"));
        var folder = Path.Combine(Path.GetTempPath(), "Taletape-update");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"Taletape-{release.Version}-setup.exe");
        await Download.ToFileAsync(release.SetupUrl, target, release.SetupSha256, release.SetupSize, progress, TimeSpan.FromMinutes(10), cancel);
        return target;
    }
}
