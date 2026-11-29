using System.Runtime.InteropServices;
using System.Text;

namespace Peeko.Windows;

/// <summary>
/// One generic credential per account in Windows Credential Manager, the Windows counterpart of the
/// macOS Keychain. Stored for this user on this machine (it doesn't roam), never in settings.json.
/// </summary>
internal static class CredentialStore
{
    /// <summary>The optional GitHub token, so pushes to private repos count.</summary>
    public const string GitHubToken = "github-token";

    private const string Prefix = "Peeko/";
    private const uint Generic = 1;            // CRED_TYPE_GENERIC
    private const uint PersistLocal = 2;       // CRED_PERSIST_LOCAL_MACHINE
    private const int MaxBlobBytes = 5 * 512;  // CRED_MAX_CREDENTIAL_BLOB_SIZE

    public static string? Read(string account)
    {
        try
        {
            if (!CredRead(Prefix + account, Generic, 0, out var ptr)) return null;
            try
            {
                var cred = Marshal.PtrToStructure<Credential>(ptr);
                if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == IntPtr.Zero) return null;
                var bytes = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.Unicode.GetString(bytes);
            }
            finally { CredFree(ptr); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public static bool Save(string value, string account)
    {
        var bytes = Encoding.Unicode.GetBytes(value);
        if (bytes.Length > MaxBlobBytes) return false;
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new Credential
            {
                Type = Generic,
                TargetName = Prefix + account,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = PersistLocal,
                UserName = account,
            };
            return CredWrite(ref cred, 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);   // don't leave the token in freed memory
            Marshal.FreeHGlobal(blob);
        }
    }

    public static void Delete(string account)
    {
        try { CredDelete(Prefix + account, Generic, 0); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
