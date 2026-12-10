using LibGit2Sharp;

namespace Kodemancer.Core.Git.Worktrees;

/// <summary>
/// DLV-089 pins for app worktrees (M2-01 decision (4)/(5), ch03 q11): <c>core.autocrlf=false</c> (so tree hashes and the
/// staged-tree checks see stable bytes; <c>.gitattributes</c> still applies) and <c>core.longpaths=true</c>.
/// <list type="bullet">
/// <item>The only shared-config write is <c>extensions.worktreeConfig=true</c>, made through a <see cref="Configuration"/>
/// built on the main repository's own config file (never the <c>Config</c> property of any <c>Repository</c>); the user's checkout and
/// global config keep their autocrlf. libgit2 and git 2.43 accept it with <c>repositoryformatversion=0</c> (M2-01).</item>
/// <item>The pins themselves are written as plain files the app owns: <c>&lt;admin&gt;/config.worktree</c>, and
/// <c>&lt;admin&gt;/config</c> as the guard LibGit2Sharp's own worktree config view reads (M2-01 trap).</item>
/// </list>
/// </summary>
internal static class WorktreePins
{
    public const string Content = "[core]\n\tautocrlf = false\n\tlongpaths = true\n";

    /// <summary>
    /// Sets <c>extensions.worktreeConfig</c> in the shared config once. A repository with <c>core.worktree</c> or
    /// <c>core.bare</c> set locally is refused: with the extension, Git expects those in <c>config.worktree</c>.
    /// </summary>
    public static GitError? EnableWorktreeConfig(GitRepository main)
    {
        using var shared = Configuration.BuildFrom(Path.Combine(main.GitDir, "config"));
        if (shared.Get<string>("core.worktree", ConfigurationLevel.Local) is not null || shared.Get<bool>("core.bare", ConfigurationLevel.Local)?.Value == true)
            return new GitError(WorktreeCodes.UnsupportedRepoConfig, "the repository sets core.worktree or core.bare in its config; worktree pins would move them");
        if (shared.Get<bool>("extensions.worktreeConfig", ConfigurationLevel.Local)?.Value != true)
            shared.Set("extensions.worktreeConfig", true, ConfigurationLevel.Local);
        return null;
    }

    /// <summary>Writes the pin files in the admin dir when they differ (idempotent, also on attach).</summary>
    public static void Write(string adminDir)
    {
        foreach (var name in new[] { "config.worktree", "config" })
        {
            var file = Path.Combine(adminDir, name);
            if (!File.Exists(file) || File.ReadAllText(file) != Content)
                File.WriteAllText(file, Content);
        }
    }

    /// <summary>
    /// The second checkout: <c>Worktrees.Add</c> checked out before the admin dir (and so the pins) existed. Everything but
    /// <c>.git</c> is deleted first (a fresh folder of ours), since a forced checkout skips files the stat cache calls unchanged.
    /// </summary>
    public static void RefreshCheckout(string folder)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            if (Path.GetFileName(entry) == ".git")
                continue;
            if (Directory.Exists(entry) && !WorktreeLayout.IsLink(entry))
                WorktreeAdmin.DeleteFolder(entry);
            else
                File.Delete(entry);
        }

        // A Repository on the worktree is safe here: no Config property access (the M2-01 trap needs it).
        using var w = new Repository(folder);
        w.CheckoutPaths("HEAD", ["*"], new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
    }
}
