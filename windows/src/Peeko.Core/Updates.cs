using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Peeko.Core;

/// <summary>
/// Launch at login is on by default, like the macOS app: the first launch turns it on once, without
/// asking, and a flag records that this ran, so switching it off in Settings keeps it off.
/// </summary>
public static class LaunchAtLoginDefault
{
    /// <summary>
    /// Whether to turn it on now. Not from a temporary folder (an exe opened straight from a zip
    /// runs from %TEMP%, which won't be there at the next sign-in); that launch is skipped and the
    /// next one tries again, like the Mac retrying when it runs from a disk image.
    /// </summary>
    public static bool ShouldApply(bool alreadyApplied, string? exePath, string tempDirectory)
    {
        if (alreadyApplied || string.IsNullOrEmpty(exePath)) return false;
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempDirectory)) + Path.DirectorySeparatorChar;
        return !Path.GetFullPath(exePath).StartsWith(temp, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A Windows release on GitHub: the N in its windows-vN tag, and the page to download it from.</summary>
public sealed record WindowsRelease(int Number, string Url);

/// <summary>
/// Looks for a newer Windows release (tags windows-vN; Mac releases are vX.Y.Z and never match).
/// The Mac installs updates with Sparkle; Windows builds aren't signed yet, so this only tells you
/// and opens the release page, it never downloads or runs anything.
/// </summary>
public sealed class UpdateChecker
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    public const string ReleasesUrl = "https://api.github.com/repos/STACK-42/peeko/releases?per_page=30";
    private static readonly Regex Tag = new(@"^windows-v(\d{1,6})$");

    private readonly IHttp _http;

    public UpdateChecker(IHttp http) => _http = http;

    /// <summary>The newest release, or a problem in words for the UI.</summary>
    public async Task<(WindowsRelease? Latest, string? Problem)> LatestAsync()
    {
        var request = new HttpRequest(ReleasesUrl, Headers: new Dictionary<string, string>
        {
            ["User-Agent"] = "Peeko-App",
            ["Accept"] = "application/vnd.github+json",
            ["X-GitHub-Api-Version"] = "2022-11-28",
        });
        try
        {
            var result = await _http.SendAsync(request).ConfigureAwait(false);
            if (result.Status != 200)
                return (null, result.Status is 403 or 429 ? "GitHub's rate limit · try again later" : $"GitHub answered {result.Status}");
            var latest = Newest(result.Body);
            return latest is null ? (null, "no Windows release found") : (latest, null);
        }
        catch (JsonException)
        {
            return (null, "GitHub sent something unexpected");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return (null, "can't reach GitHub · offline or a firewall?");
        }
    }

    /// <summary>The highest windows-vN that isn't a draft. Prereleases count: every Windows release is one.</summary>
    public static WindowsRelease? Newest(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        WindowsRelease? best = null;
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var match = Tag.Match(tag);
            if (!match.Success) continue;
            var number = int.Parse(match.Groups[1].Value);
            var url = r.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            if (best is null || number > best.Number)
                best = new WindowsRelease(number, url ?? $"https://github.com/STACK-42/peeko/releases/tag/{tag}");
        }
        return best;
    }

    /// <summary>A newer release worth a balloon: newer than this build and not announced before.</summary>
    public static bool ShouldAnnounce(WindowsRelease? latest, int current, int lastAnnounced) =>
        latest is not null && latest.Number > current && latest.Number > lastAnnounced;
}
