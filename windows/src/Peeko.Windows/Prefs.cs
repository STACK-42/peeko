using System.Reflection;
using Microsoft.Win32;
using Peeko.Core;

namespace Peeko.Windows;

/// <summary>
/// Per-user switches that belong to this machine, not to the shared JSON files: launch at login
/// (the HKCU Run key) and small flags under HKCU\Software\Peeko, the counterpart of the Mac's
/// UserDefaults.
/// </summary>
internal static class Prefs
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string PeekoKey = @"Software\Peeko";
    private const string LaunchAtLoginDefaultApplied = "LaunchAtLoginDefaultApplied";
    private const string AnnouncedReleaseName = "AnnouncedRelease";

    /// <summary>On only when the Run value starts this exe, not a copy that was moved or deleted (issue #6).</summary>
    public static bool LaunchAtLogin
    {
        get => LaunchAtLoginDefault.PointsAt(RunValue, Environment.ProcessPath);
        set
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            if (value) key.SetValue("Peeko", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Peeko", throwOnMissingValue: false);
        }
    }

    private static string? RunValue
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Peeko") as string;
        }
    }

    /// <summary>
    /// Launch at login was on for another copy of Peeko (a newer build unzipped elsewhere, the old
    /// folder moved or deleted): point it at this one, so the next sign-in starts an exe that exists.
    /// Only the released exe does this, so running a dev build never takes it over.
    /// </summary>
    public static void RepairLaunchAtLogin()
    {
        try
        {
            if (SelfUpdate.Possible && LaunchAtLoginDefault.ShouldRepair(RunValue, Environment.ProcessPath, Path.GetTempPath()))
                LaunchAtLogin = true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    /// <summary>
    /// Peeko only sees what happens while it runs, so it starts at login unless you say otherwise.
    /// The first launch turns it on once; the flag is only set once that worked, so a launch from a
    /// temporary folder (or a failed write) tries again next time.
    /// </summary>
    public static void TurnOnLaunchAtLoginOnce()
    {
        try
        {
            if (!LaunchAtLoginDefault.ShouldApply(GetInt(LaunchAtLoginDefaultApplied) == 1, Environment.ProcessPath, Path.GetTempPath()))
                return;
            LaunchAtLogin = true;
            if (LaunchAtLogin) SetInt(LaunchAtLoginDefaultApplied, 1);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    /// <summary>The last release number a balloon told you about, so each one is announced once.</summary>
    public static int AnnouncedRelease
    {
        get => GetInt(AnnouncedReleaseName);
        set { try { SetInt(AnnouncedReleaseName, value); } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { } }
    }

    /// <summary>This build's release number: the N in windows-vN (PeekoRelease in the csproj), which updates compare.</summary>
    public static int CurrentRelease =>
        int.TryParse(Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "PeekoRelease")?.Value, out var n) ? n : 0;

    /// <summary>The version people see, like "1.1.0" (Version in the csproj).</summary>
    public static string DisplayVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    private static int GetInt(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(PeekoKey);
        return key?.GetValue(name) is int i ? i : 0;
    }

    private static void SetInt(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(PeekoKey, writable: true);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }
}
