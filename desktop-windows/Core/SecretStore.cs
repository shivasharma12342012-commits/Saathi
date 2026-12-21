using System.Runtime.InteropServices;
using System.Text;

namespace Saathi.Windows.Core;

/// <summary>
/// Secure secret storage backed by Windows Credential Manager (advapi32.dll).
/// Keys are stored per-user as Generic credentials under "Saathi:&lt;ACCOUNT&gt;"
/// and never written to plain-text files or logs.
/// </summary>
public static class SecretStore
{
    private const string TargetPrefix = "Saathi:";
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref CREDENTIAL credential, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string targetName, uint type, uint flags, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string targetName, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);

    private static string Target(string account) => TargetPrefix + account.Trim().ToUpperInvariant();

    public static bool Save(string account, string secret)
    {
        if (string.IsNullOrWhiteSpace(account)) return false;
        var value = (secret ?? "").Trim();
        if (string.IsNullOrEmpty(value)) return false;
        var bytes = Encoding.UTF8.GetBytes(value);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new CREDENTIAL
            {
                Type = CredTypeGeneric,
                TargetName = Target(account),
                UserName = account.Trim().ToUpperInvariant(),
                CredentialBlob = blob,
                CredentialBlobSize = (uint)bytes.Length,
                Persist = CredPersistLocalMachine,
                Comment = "Saathi API Key"
            };
            return CredWriteW(ref cred, 0);
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    public static string? Read(string account)
    {
        if (string.IsNullOrWhiteSpace(account)) return null;
        if (!CredReadW(Target(account), CredTypeGeneric, 0, out var ptr))
            return null;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0) return null;
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public static bool Has(string account) => !string.IsNullOrEmpty(Read(account));

    public static bool Delete(string account) =>
        !string.IsNullOrWhiteSpace(account) && CredDeleteW(Target(account), CredTypeGeneric, 0);

    public static Dictionary<string, string> ReadMany(IEnumerable<string> accounts)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var acc in accounts)
        {
            var v = Read(acc);
            if (!string.IsNullOrEmpty(v)) map[acc] = v;
        }
        return map;
    }

    public static List<string> AllSecrets(IEnumerable<string>? extraAccounts = null)
    {
        var accounts = BrainLaunch.KeyAccounts.Concat(extraAccounts ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
        return accounts.Select(Read).Where(v => !string.IsNullOrEmpty(v)).Cast<string>().ToList();
    }
}
