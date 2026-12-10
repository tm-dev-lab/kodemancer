using System.Text;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

/// <summary>Real temporary repositories built with LibGit2Sharp itself (never the git CLI), removed on dispose.</summary>
public sealed class GitFixture : IDisposable
{
    public static readonly Signature Sig = new("Fixture", "fixture@example.invalid", new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));

    public GitFixture()
    {
        Root = Directory.CreateTempSubdirectory("km-git-").FullName;
    }

    public string Root { get; }

    /// <summary>A repository at <c>Root/name</c> with HEAD on <c>refs/heads/main</c> and no commits.</summary>
    public Repository Init(string name = "repo")
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        Repository.Init(path);
        var repo = new Repository(path);
        repo.Refs.UpdateTarget("HEAD", "refs/heads/main");
        return repo;
    }

    /// <summary>A commit whose tree is exactly <paramref name="files"/>; moves <paramref name="refName"/> to it when given.</summary>
    public static Commit Commit(Repository repo, IReadOnlyDictionary<string, string> files, string message, IEnumerable<Commit> parents,
        string? refName = "refs/heads/main")
    {
        var td = new TreeDefinition();
        foreach (var (path, text) in files)
            td.Add(path, repo.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(text))), Mode.NonExecutableFile);
        var tree = repo.ObjectDatabase.CreateTree(td);
        var commit = repo.ObjectDatabase.CreateCommit(Sig, Sig, message, tree, parents, prettifyMessage: false);
        if (refName != null)
            repo.Refs.Add(refName, commit.Id, "fixture", allowOverwrite: true);
        return commit;
    }

    /// <summary>One file commit on main plus a forced checkout, so the working tree matches it.</summary>
    public static Commit Seed(Repository repo, IReadOnlyDictionary<string, string>? files = null)
    {
        var commit = Commit(repo, files ?? new Dictionary<string, string> { ["a.txt"] = "a\n" }, "init", []);
        Commands.Checkout(repo, repo.Branches["main"], new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        return commit;
    }

    public static void Write(Repository repo, string relative, string text)
    {
        var full = Path.Combine(repo.Info.WorkingDirectory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    public void Dispose()
    {
        // Git objects are read-only on Windows.
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            if (new FileInfo(f).LinkTarget is null)
                File.SetAttributes(f, FileAttributes.Normal);
        }

        Directory.Delete(Root, recursive: true);
    }
}
