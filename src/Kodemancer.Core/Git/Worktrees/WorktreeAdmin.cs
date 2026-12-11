namespace Kodemancer.Core.Git.Worktrees;

/// <summary>
/// Plain-file reads of a worktree's admin dir (<c>.git/worktrees/&lt;name&gt;/</c>) and safe folder deletion. The admin
/// dirs are listed directly: enumerating <c>repo.Worktrees</c> throws once one folder is gone (M2-01).
/// </summary>
internal static class WorktreeAdmin
{
    public static string Dir(GitRepository main, string name) => Path.Combine(main.GitDir, "worktrees", name);

    /// <summary>Admin dirs of the main repository, links skipped.</summary>
    public static IEnumerable<string> List(GitRepository main)
    {
        var dir = Path.Combine(main.GitDir, "worktrees");
        return Directory.Exists(dir) ? Directory.EnumerateDirectories(dir).Where(d => !WorktreeLayout.IsLink(d)) : [];
    }

    /// <summary>The worktree folder an admin dir points at (its <c>gitdir</c> file names <c>&lt;folder&gt;/.git</c>), or null.</summary>
    public static string? Folder(string adminDir)
    {
        var gitdir = ReadLine(Path.Combine(adminDir, "gitdir"));
        if (gitdir is null)
            return null;
        var dotGit = Path.GetFullPath(gitdir, adminDir);
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dotGit));
    }

    /// <summary>
    /// DLV-021: <paramref name="folder"/> is the registered worktree of <paramref name="adminDir"/> on <paramref name="branchRef"/>:
    /// the admin's <c>gitdir</c> and the folder's <c>.git</c> file point at each other and the admin HEAD is the branch.
    /// </summary>
    public static bool IsRegistered(string adminDir, string folder, string branchRef)
    {
        if (Folder(adminDir) is not { } registered || !SamePath(registered, folder))
            return false;
        var dotGit = Path.Combine(folder, ".git");
        if (!File.Exists(dotGit) || WorktreeLayout.IsLink(dotGit) || ReadLine(dotGit) is not { } link || !link.StartsWith("gitdir:", StringComparison.Ordinal))
            return false;
        return SamePath(Path.GetFullPath(link["gitdir:".Length..].Trim(), folder), adminDir)
               && ReadLine(Path.Combine(adminDir, "HEAD")) == "ref: " + branchRef;
    }

    /// <summary>True when the admin dir's HEAD is the symbolic ref <paramref name="branchRef"/>.</summary>
    public static bool HeadIs(string adminDir, string branchRef) => ReadLine(Path.Combine(adminDir, "HEAD")) == "ref: " + branchRef;

    /// <summary>True when <paramref name="branchRef"/> is checked out in the main checkout or any registered worktree.</summary>
    public static bool IsCheckedOut(GitRepository main, string branchRef) =>
        ReadLine(Path.Combine(main.GitDir, "HEAD")) == "ref: " + branchRef
        || List(main).Any(d => ReadLine(Path.Combine(d, "HEAD")) == "ref: " + branchRef);

    public static bool SamePath(string a, string b) =>
        string.Equals(WorktreeLayout.Canonical(a), WorktreeLayout.Canonical(b), GitNames.PathComparison);

    /// <summary>
    /// Deletes a folder without following links (a link inside is removed as a link), clearing read-only attributes first
    /// (Git objects are read-only on Windows). Throws on failure; callers retry and map the error.
    /// </summary>
    public static void DeleteFolder(string path)
    {
        if (WorktreeLayout.IsLink(path))
            throw new IOException($"refusing to delete through a link: {path}");
        if (!Directory.Exists(path))
            return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var file in Directory.EnumerateFiles(path, "*", options))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }

    /// <summary>DLV-027: a held file (Windows) blocks deletion for a while; retry a few times, then report false.</summary>
    public static bool TryDeleteFolder(string path, Action<string> delete, int attempts = 4)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                delete(path);
                return !Directory.Exists(path);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && i < attempts)
            {
                Thread.Sleep(100 * i);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Deletes the spec folder only when it is empty and not a link (DLV-028).</summary>
    public static void DeleteIfEmpty(string dir)
    {
        if (Directory.Exists(dir) && !WorktreeLayout.IsLink(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            Directory.Delete(dir);
    }

    private static string? ReadLine(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
