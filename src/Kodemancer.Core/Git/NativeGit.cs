using System.Reflection;
using System.Runtime.InteropServices;

namespace Kodemancer.Core.Git;

/// <summary>
/// The only <c>LibraryImport</c> file (M2-01 decision): direct libgit2 calls for what LibGit2Sharp 0.32 does
/// not expose. <c>Refs.UpdateTarget</c> is not a compare-and-swap (both writers won 98 of 100 Windows rounds);
/// <c>git_reference_create_matching</c> checks the old value under the ref lock. <c>git_worktree_prune</c> works
/// when the worktree folder is gone, where LibGit2Sharp's enumeration throws. Calls go to the native library
/// LibGit2Sharp ships, named once in <see cref="LibraryName"/>.
/// </summary>
public static partial class NativeGit
{
    /// <summary>The native lib of LibGit2Sharp.NativeBinaries 2.0.324 (LibGit2Sharp 0.32.0); change it with the package.</summary>
    public const string LibraryName = "git2-5853918";

    internal const int Ok = 0;
    internal const int ENotFound = -3;
    internal const int ELocked = -14;
    internal const int EModified = -15;

    /// <summary>The functions this file imports, checked by <see cref="TryResolve"/>.</summary>
    public static readonly IReadOnlyList<string> Functions =
    [
        "git_libgit2_init", "git_repository_open", "git_repository_free", "git_repository_set_ident", "git_error_last",
        "git_reference_create_matching", "git_reference_free",
        "git_worktree_lookup", "git_worktree_validate", "git_worktree_prune", "git_worktree_free",
    ];

    private static readonly Lazy<int> Init = new(git_libgit2_init);
    private static readonly Lazy<IntPtr> Handle = new(Load);

    static NativeGit()
    {
        // One resolver per assembly; this is Core's only one.
        NativeLibrary.SetDllImportResolver(typeof(NativeGit).Assembly, Resolve);
    }

    /// <summary>Loads the library and resolves every imported function; false with the reason otherwise (smoke check).</summary>
    public static bool TryResolve(out string detail)
    {
        var handle = Handle.Value;
        if (handle == IntPtr.Zero)
        {
            detail = $"native library '{LibraryName}' not found next to the app or LibGit2Sharp";
            return false;
        }

        var missing = Functions.Where(f => !NativeLibrary.TryGetExport(handle, f, out _)).ToList();
        detail = missing.Count == 0 ? "ok" : "missing exports: " + string.Join(", ", missing);
        return missing.Count == 0;
    }

    /// <summary>Moves <paramref name="refName"/> to <paramref name="newSha"/> only if it still points at <paramref name="expectedSha"/>.</summary>
    /// <remarks>
    /// The reflog entry is signed by <paramref name="name"/> and <paramref name="email"/> (set as the handle's
    /// identity), not libgit2's <c>unknown</c> fallback. An all-zero <paramref name="expectedSha"/> means "create
    /// only if absent": libgit2 then fails with -15 when the ref exists.
    /// </remarks>
    internal static (int Code, string Message) CreateMatching(string gitDir, string refName, string newSha, string expectedSha,
        string logMessage, string name, string email) =>
        WithRepository(gitDir, repo =>
        {
            var rc = git_repository_set_ident(repo, name, email);
            if (rc != Ok)
                return (rc, LastError());
            rc = git_reference_create_matching(out var reference, repo, refName, Convert.FromHexString(newSha), 1,
                Convert.FromHexString(expectedSha), logMessage);
            if (rc != Ok)
                return (rc, LastError());
            git_reference_free(reference);
            return (Ok, "ok");
        });

    /// <summary>Looks the worktree up, validates it and prunes its admin data; <paramref name="flags"/> 0 refuses a valid one.</summary>
    internal static (int Code, bool Valid, string Message) PruneWorktree(string gitDir, string name, uint flags)
    {
        var valid = false;
        var (code, message) = WithRepository(gitDir, repo =>
        {
            var rc = git_worktree_lookup(out var worktree, repo, name);
            if (rc != Ok)
                return (rc, LastError());
            try
            {
                valid = git_worktree_validate(worktree) == Ok;
                if (valid && (flags & 1) == 0)
                    return (-1, "the worktree is still valid"); // refused here, not left to libgit2's own check
                rc = git_worktree_prune(worktree, [1, flags]); // git_worktree_prune_options { version = 1, flags }
                return (rc, rc == Ok ? "ok" : LastError());
            }
            finally
            {
                git_worktree_free(worktree);
            }
        });
        return (code, valid, message);
    }

    private static (int Code, string Message) WithRepository(string gitDir, Func<IntPtr, (int, string)> op)
    {
        _ = Init.Value;
        var rc = git_repository_open(out var repo, gitDir);
        if (rc != Ok)
            return (rc, LastError());
        try
        {
            return op(repo);
        }
        finally
        {
            git_repository_free(repo);
        }
    }

    private static string LastError()
    {
        var error = git_error_last(); // const git_error* { char *message; int klass; }
        return error == IntPtr.Zero ? "(no libgit2 error)" : Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error)) ?? "(null)";
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name == LibraryName ? Handle.Value : IntPtr.Zero;

    /// <summary>The same file LibGit2Sharp loads: <c>runtimes/&lt;rid&gt;/native/</c> beside the app or LibGit2Sharp, or flat beside them.</summary>
    private static IntPtr Load()
    {
        var file = OperatingSystem.IsWindows() ? $"{LibraryName}.dll"
            : OperatingSystem.IsMacOS() ? $"lib{LibraryName}.dylib"
            : $"lib{LibraryName}.so";
        var roots = new[] { AppContext.BaseDirectory, Path.GetDirectoryName(typeof(LibGit2Sharp.Repository).Assembly.Location) ?? "" };
        foreach (var root in roots.Where(r => r.Length > 0).Distinct())
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(root, "runtimes", RuntimeInformation.RuntimeIdentifier, "native", file),
                         Path.Combine(root, file),
                     })
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                    return handle;
            }
        }

        return NativeLibrary.TryLoad(file, typeof(NativeGit).Assembly, null, out var fallback) ? fallback : IntPtr.Zero;
    }

    [LibraryImport(LibraryName)]
    private static partial int git_libgit2_init();

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int git_repository_open(out IntPtr repo, string path);

    [LibraryImport(LibraryName)]
    private static partial void git_repository_free(IntPtr repo);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int git_repository_set_ident(IntPtr repo, string name, string email);

    [LibraryImport(LibraryName)]
    private static partial IntPtr git_error_last();

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int git_reference_create_matching(out IntPtr reference, IntPtr repo, string name, byte[] id, int force,
        byte[] currentId, string logMessage);

    [LibraryImport(LibraryName)]
    private static partial void git_reference_free(IntPtr reference);

    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int git_worktree_lookup(out IntPtr worktree, IntPtr repo, string name);

    [LibraryImport(LibraryName)]
    private static partial int git_worktree_validate(IntPtr worktree);

    [LibraryImport(LibraryName)]
    private static partial int git_worktree_prune(IntPtr worktree, uint[] options);

    [LibraryImport(LibraryName)]
    private static partial void git_worktree_free(IntPtr worktree);
}
