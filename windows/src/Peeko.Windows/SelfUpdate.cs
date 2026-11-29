using System.Diagnostics;
using Peeko.Core;

namespace Peeko.Windows;

/// <summary>
/// Peeko installing a new release by itself, like Sparkle on the Mac: download, check the Ed25519
/// signature (UpdatePackage), swap the files, restart. When it can't (a dev build, a protected
/// folder, an unsigned release) the caller opens the release page instead.
/// </summary>
internal static class SelfUpdate
{
    public const string AfterUpdateArg = "--after-update";

    // Its own client: a ~70 MB download needs more than the 15 s the checks' client allows.
    private static readonly HttpClient Downloads = MakeClient();

    private static HttpClient MakeClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Peeko-App");
        return client;
    }

    /// <summary>
    /// Only the published single-file Peeko.exe can replace itself. A dev build (dotnet run) has its
    /// assemblies beside it, and swapping just the exe would break it.
    /// </summary>
    public static bool Possible =>
        Environment.ProcessPath is { } path
        && string.Equals(Path.GetFileName(path), UpdatePackage.ExeName, StringComparison.OrdinalIgnoreCase)
        && !File.Exists(Path.Combine(AppContext.BaseDirectory, "Peeko.Core.dll"));

    /// <summary>Downloads, checks and installs the release. null when it's in place and Peeko should restart; else what went wrong.</summary>
    public static async Task<string?> InstallAsync(WindowsRelease release)
    {
        if (!Possible) return "only the released Peeko.exe can update itself";
        var (files, problem) = await UpdatePackage.FetchAsync(release, url => Downloads.GetByteArrayAsync(url));
        if (files is null) return problem;
        try
        {
            UpdatePackage.Install(Environment.ProcessPath!, files);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "couldn't replace Peeko.exe in its folder (is it somewhere protected, like Program Files?)";
        }
    }

    /// <summary>Starts the new exe, which waits for this one to quit before taking over.</summary>
    public static void StartNewVersion() =>
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{AfterUpdateArg} {Environment.ProcessId}")
        {
            UseShellExecute = false,
        });

    /// <summary>In the new exe: wait for the old one to quit, so the single-instance lock is free.</summary>
    public static void WaitForPreviousVersion(string[] args)
    {
        var i = Array.IndexOf(args, AfterUpdateArg);
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try
        {
            using var previous = Process.GetProcessById(pid);
            previous.WaitForExit(30_000);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }   // already gone
    }

    /// <summary>Removes what the last update left behind (Peeko.exe.old, the staging folder).</summary>
    public static void CleanUp()
    {
        if (Environment.ProcessPath is { } path && Possible) UpdatePackage.CleanUp(path);
    }
}
