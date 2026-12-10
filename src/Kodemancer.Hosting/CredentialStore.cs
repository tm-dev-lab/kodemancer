using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Kodemancer.Hosting;

/// <summary>
/// Generic credentials of Windows Credential Manager (M1-19: the only home of provider keys). Tests use an in-memory
/// fake; <see cref="HostContext.System"/> supplies <see cref="WindowsCredentialStore"/> on Windows only.
/// </summary>
public interface ICredentialStore
{
    /// <summary>The stored secret, or null when no credential has this target.</summary>
    string? Read(string target);

    /// <summary>Creates or replaces the credential.</summary>
    void Write(string target, string secret);

    /// <summary>True when a credential was deleted, false when none had this target.</summary>
    bool Delete(string target);
}

/// <summary>A Credential Manager call failed for a reason other than "not found" (Win32 error code only).</summary>
public sealed class CredentialStoreException(string operation, int error)
    : Exception($"Credential Manager {operation} failed (Win32 error {error})")
{
    public int Error { get; } = error;
}

/// <summary>
/// Guarded P/Invoke over <c>CredReadW</c>, <c>CredWriteW</c> and <c>CredDeleteW</c> (CRED_TYPE_GENERIC). Written like
/// <c>cmdkey /generic</c>: blob UTF-16LE, UserName <c>kodemancer</c>, <c>CRED_PERSIST_LOCAL_MACHINE</c> (never roams).
/// A blob of odd length (written by another tool) is read as UTF-8.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCredentialStore : ICredentialStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    /// <summary>CRED_MAX_CREDENTIAL_BLOB_SIZE (5 * 512 bytes).</summary>
    public const int MaxBlobBytes = 2560;

    public string? Read(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (!CredRead(target, CredTypeGeneric, 0, out var handle))
        {
            var error = Marshal.GetLastWin32Error();
            return error == ErrorNotFound ? null : throw new CredentialStoreException("read", error);
        }
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(handle);
            if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == IntPtr.Zero)
            {
                return null;
            }
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            var text = bytes.Length % 2 == 0 ? Encoding.Unicode.GetString(bytes) : Encoding.UTF8.GetString(bytes);
            Array.Clear(bytes);
            return text.TrimEnd('\0');
        }
        finally
        {
            CredFree(handle);
        }
    }

    public void Write(string target, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentException.ThrowIfNullOrEmpty(secret);
        var bytes = Encoding.Unicode.GetBytes(secret);
        if (bytes.Length > MaxBlobBytes)
        {
            Array.Clear(bytes);
            throw new ArgumentException("the key is longer than Credential Manager allows", nameof(secret));
        }
        var blob = Marshal.AllocHGlobal(bytes.Length);
        var targetPtr = Marshal.StringToHGlobalUni(target);
        var userPtr = Marshal.StringToHGlobalUni("kodemancer");
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = userPtr,
            };
            if (!CredWrite(ref cred, 0))
            {
                throw new CredentialStoreException("write", Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
            Marshal.FreeHGlobal(targetPtr);
            Marshal.FreeHGlobal(userPtr);
        }
    }

    public bool Delete(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (CredDelete(target, CredTypeGeneric, 0))
        {
            return true;
        }
        var error = Marshal.GetLastWin32Error();
        return error == ErrorNotFound ? false : throw new CredentialStoreException("delete", error);
    }

    /// <summary>CREDENTIALW (wincred.h). <c>LastWritten</c> is a FILETIME: two DWORDs, 4-byte aligned like the native struct.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CredFree(IntPtr buffer);
}
