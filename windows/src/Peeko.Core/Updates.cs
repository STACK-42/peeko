using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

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
    public static bool ShouldApply(bool alreadyApplied, string? exePath, string tempDirectory) =>
        !alreadyApplied && !string.IsNullOrEmpty(exePath) && !IsTemporary(exePath, tempDirectory);

    /// <summary>The exe a Run value starts: "C:\…\Peeko.exe" with or without quotes, and any arguments after it dropped.</summary>
    public static string? PathIn(string? runValue)
    {
        var value = runValue?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value[0] == '"')
        {
            var end = value.IndexOf('"', 1);
            return end > 1 ? value[1..end] : null;
        }
        var exe = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? value[..(exe + 4)] : value;
    }

    /// <summary>
    /// Whether the Run value starts this exe. Settings shows launch at login as on only then, so a
    /// value left pointing at a moved or deleted copy (issue #6) reads as off instead of quietly failing.
    /// </summary>
    public static bool PointsAt(string? runValue, string? exePath) =>
        PathIn(runValue) is { } path && !string.IsNullOrEmpty(exePath) && SamePath(path, exePath);

    /// <summary>
    /// Launch at login is on, but for another copy: a newer build unzipped elsewhere, or the old folder
    /// moved or deleted. Point it at this exe, unless this one runs from a temporary folder.
    /// </summary>
    public static bool ShouldRepair(string? runValue, string? exePath, string tempDirectory) =>
        PathIn(runValue) is not null && !string.IsNullOrEmpty(exePath)
        && !PointsAt(runValue, exePath) && !IsTemporary(exePath, tempDirectory);

    private static bool IsTemporary(string exePath, string tempDirectory)
    {
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempDirectory)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(exePath).StartsWith(temp, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

/// <summary>
/// A Windows release on GitHub: the N in its windows-vN tag (what updates compare), its page, (from
/// windows-v2 on) the zip and its Ed25519 signature, which is what lets Peeko install it by itself, and
/// the version from its title ("Peeko for Windows 1.2.0"), which is only for showing.
/// </summary>
public sealed record WindowsRelease(int Number, string Url, string? ZipUrl = null, string? SignatureUrl = null, string? Version = null)
{
    public bool CanInstall => ZipUrl is not null && SignatureUrl is not null;

    /// <summary>"1.2.0", or "release 3" when the title has no version.</summary>
    public string Label => Version ?? $"release {Number}";
}

/// <summary>
/// Looks for a newer Windows release (tags windows-vN; Mac releases are vX.Y.Z and never match).
/// Installing it is <see cref="UpdatePackage"/>'s job, and only happens when the zip's signature checks out.
/// </summary>
public sealed class UpdateChecker
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    public const string ReleasesUrl = "https://api.github.com/repos/STACK-42/peeko/releases?per_page=30";
    private static readonly Regex Tag = new(@"^windows-v(\d{1,6})$");
    private static readonly Regex TitleVersion = new(@"\b(\d{1,4}\.\d{1,4}\.\d{1,4})\b");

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
            var title = r.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString() ?? "" : "";
            var version = TitleVersion.Match(title) is { Success: true } vm ? vm.Groups[1].Value : null;
            string? zip = null, signature = null;
            if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var link = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                    if (name == $"Peeko-Windows-v{number}.zip") zip = link;
                    else if (name == $"Peeko-Windows-v{number}.zip.sig") signature = link;
                }
            if (best is null || number > best.Number)
                best = new WindowsRelease(number, url ?? $"https://github.com/STACK-42/peeko/releases/tag/{tag}", zip, signature, version);
        }
        return best;
    }

    /// <summary>A newer release worth a balloon: newer than this build and not announced before.</summary>
    public static bool ShouldAnnounce(WindowsRelease? latest, int current, int lastAnnounced) =>
        latest is not null && latest.Number > current && latest.Number > lastAnnounced;
}

/// <summary>
/// Ed25519 signatures with the same key as the Mac's Sparkle updates: SUPublicEDKey in
/// Resources/Info.plist, whose private half is the SPARKLE_PRIVATE_KEY repository secret. The Windows
/// release workflow signs the zip with it, and Peeko only installs a zip whose signature matches.
/// </summary>
public static class UpdateSignature
{
    public const string PublicKey = "Km+IExw6QEK/jBbJHgsXKY/JXOTT+3VMOEns6mMNgQc=";

    public static bool IsValid(byte[] data, string signatureBase64, string publicKeyBase64 = PublicKey)
    {
        try
        {
            var signature = Convert.FromBase64String(signatureBase64.Trim());
            var key = Convert.FromBase64String(publicKeyBase64.Trim());
            if (signature.Length != 64 || key.Length != 32) return false;
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(key, 0));
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(signature);
        }
        catch (FormatException) { return false; }
    }

    /// <summary>For the release workflow (windows/tools/Peeko.SignUpdate): a base64 signature from a 32-byte seed.</summary>
    public static string Sign(byte[] data, byte[] seed)
    {
        var signer = new Ed25519Signer();
        signer.Init(true, new Ed25519PrivateKeyParameters(seed, 0));
        signer.BlockUpdate(data, 0, data.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    public static string PublicKeyFor(byte[] seed) =>
        Convert.ToBase64String(new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded());
}

/// <summary>
/// Fetching, checking and installing a release, the Windows side of what Sparkle does on the Mac.
/// The zip holds Peeko.exe plus files beside it (catalog.windows.json), so every file is installed.
/// Nothing is written next to the running exe until the signature has checked out.
/// </summary>
public static class UpdatePackage
{
    public const string ExeName = "Peeko.exe";
    /// <summary>Where the new files wait, next to the exe; only Peeko ever writes or deletes in here.</summary>
    public const string StagingFolder = ".peeko-update";
    private const long MaxZipBytes = 300L * 1024 * 1024;

    /// <summary>
    /// Downloads the signature and the zip, checks the signature over the zip's bytes, and returns
    /// its files by name. <paramref name="get"/> downloads a URL's bytes (a slow link may take minutes).
    /// </summary>
    public static async Task<(Dictionary<string, byte[]>? Files, string? Problem)> FetchAsync(WindowsRelease release,
        Func<string, Task<byte[]>> get, string publicKey = UpdateSignature.PublicKey)
    {
        if (!release.CanInstall) return (null, "this release has no signed download");
        byte[] zip;
        string signature;
        try
        {
            signature = System.Text.Encoding.ASCII.GetString(await get(release.SignatureUrl!).ConfigureAwait(false));
            zip = await get(release.ZipUrl!).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return (null, "couldn't download it · offline or a firewall?");
        }
        if (zip.LongLength > MaxZipBytes) return (null, "the download is far bigger than expected");
        if (!UpdateSignature.IsValid(zip, signature, publicKey))
            return (null, "the download isn't signed by Peeko, so it wasn't installed");
        var files = FilesIn(zip);
        return files is null || !files.ContainsKey(ExeName)
            ? (null, "the download has no Peeko.exe in it")
            : (files, null);
    }

    /// <summary>The zip's files by name. Only plain names at the top: anything in a folder or with ".." is refused.</summary>
    public static Dictionary<string, byte[]>? FilesIn(byte[] zip)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue;   // a folder entry
                if (entry.FullName != entry.Name || entry.Name.Contains("..") || entry.Name.Length == 0) return null;
                using var stream = entry.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                files[entry.Name] = copy.ToArray();
            }
            return files;
        }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>
    /// Installs the files next to the running exe. Windows lets a running exe be renamed but not
    /// overwritten, so: write every file into .peeko-update, rename the running exe to Peeko.exe.old,
    /// then move each file into place. If the exe can't be moved in, the old one is put back and nothing
    /// else changes, so Peeko always starts. Throws IOException or UnauthorizedAccessException
    /// (say, Peeko lives in Program Files).
    /// </summary>
    public static void Install(string currentExe, IReadOnlyDictionary<string, byte[]> files)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(currentExe))!;
        var staging = Path.Combine(dir, StagingFolder);
        var staged = new List<(string New, string Target)>();
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var (name, bytes) in files)
            {
                var isExe = string.Equals(name, ExeName, StringComparison.OrdinalIgnoreCase);
                var target = isExe ? currentExe : Path.Combine(dir, name);
                var path = Path.Combine(staging, isExe ? ExeName : name);
                File.WriteAllBytes(path, bytes);
                staged.Add((path, target));
            }
            var old = currentExe + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(currentExe, old);
            try
            {
                File.Move(staged.First(f => f.Target == currentExe).New, currentExe);
            }
            catch
            {
                File.Move(old, currentExe);
                throw;
            }
        }
        catch
        {
            TryDeleteFolder(staging);
            throw;
        }
        // The exe is in; the rest (catalog, symbols) aren't held open, so they can simply be replaced.
        foreach (var (n, target) in staged.Where(f => f.Target != currentExe))
        {
            try { File.Move(n, target, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        TryDeleteFolder(staging);
    }

    /// <summary>The previous exe, left behind by the last update; gone once nothing runs it.</summary>
    public static void CleanUp(string currentExe)
    {
        TryDelete(currentExe + ".old");
        TryDeleteFolder(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(currentExe))!, StagingFolder));
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
