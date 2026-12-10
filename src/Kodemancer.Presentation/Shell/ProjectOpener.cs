using Kodemancer.Core.Git;

namespace Kodemancer.Presentation.Shell;

public enum FolderCheck
{
    /// <summary>A Git repository's root: it opens (with or without <c>.kodemancer</c>; owner, M3-00a).</summary>
    Repository,

    /// <summary>No such folder (S2's "Folder not found").</summary>
    NotFound,

    /// <summary>A folder that is not a repository (S3): "Create Git repository here…" is offered.</summary>
    NotGit,

    /// <summary>
    /// A subfolder of another repository. Not a project (repositories are opened at their root, DLV-087), and a nested
    /// <c>git init</c> is not offered: it would hide the folder from the outer repository. No frame draws this case;
    /// the S3 card shows it without the offer.
    /// </summary>
    InsideRepository,
}

/// <summary>M3-05: what a folder picked or given on the command line is, before anything reads or writes it.</summary>
public static class ProjectOpener
{
    public static FolderCheck Check(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return FolderCheck.NotFound;
        }
        if (!Directory.Exists(full))
            return FolderCheck.NotFound;
        if (HasGitEntry(full))
        {
            var opened = GitRepository.Open(full);
            if (opened.TryGetValue(out var repo))
            {
                repo.Dispose();
                return FolderCheck.Repository;
            }
            return FolderCheck.NotGit;
        }
        for (var dir = Directory.GetParent(full); dir is not null; dir = dir.Parent)
        {
            if (HasGitEntry(dir.FullName))
                return FolderCheck.InsideRepository;
        }
        return FolderCheck.NotGit;
    }

    /// <summary>A <c>.git</c> folder, or a <c>.git</c> file (a linked worktree or a submodule).</summary>
    private static bool HasGitEntry(string dir)
    {
        var git = Path.Combine(dir, ".git");
        return Directory.Exists(git) || File.Exists(git);
    }

    /// <summary>The folder's display name ("notes" for <c>C:\dev\notes</c>).</summary>
    public static string FolderName(string path)
    {
        var full = Path.GetFullPath(path);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
        return name.Length > 0 ? name : full; // a drive root has no name of its own
    }
}
