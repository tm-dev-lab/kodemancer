using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kodemancer.Cli;

/// <summary>
/// Windows Credential Manager, generic credentials (<c>CredReadW</c>, type CRED_TYPE_GENERIC). Guarded P/Invoke:
/// only called on Windows. The blob is read as UTF-16 (what <c>cmdkey</c> and the Credential Manager UI store);
/// a blob of odd length is read as UTF-8.
/// </summary>
public static class CredentialManager
{
    private const int CredTypeGeneric = 1;

    public static string? ReadGeneric(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        return Read(target);
    }

    [SupportedOSPlatform("windows")]
    private static string? Read(string target)
    {
        if (!CredRead(target, CredTypeGeneric, 0, out var handle) || handle == IntPtr.Zero)
        {
            return null;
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
            var text = bytes.Length % 2 == 0 ? System.Text.Encoding.Unicode.GetString(bytes) : System.Text.Encoding.UTF8.GetString(bytes);
            Array.Clear(bytes);
            return text.TrimEnd('\0');
        }
        finally
        {
            CredFree(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CredFree(IntPtr buffer);
}
