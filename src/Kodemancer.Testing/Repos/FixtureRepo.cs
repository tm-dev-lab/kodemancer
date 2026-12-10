using System.Text;
using System.Text.Json;
using LibGit2Sharp;

namespace Kodemancer.Testing.Repos;

/// <summary>
/// M3-04: a real temporary Git repository built from data folders ("layers"), for the app's projections and UI scenes.
/// Generic on purpose (M1-14, principle 8): it names no tool, language or stack; everything a scene shows is in the data.
/// A layer may hold <c>git.json</c> (commits, applied in order across layers) and <c>files/</c> (copied over the working
/// folder after the commits, later layers winning, e.g. <c>.kodemancer/</c> state that Git ignores). Lives under the
/// process temp folder, so <c>scripts/test.sh</c> removes it even when a test dies before <see cref="Dispose"/>.
/// <code>
/// { "name": "folder name (default repo)", "head": "main",
///   "commits": [ { "branch": "main", "message": "...", "files": { "path": "text" } },
///                { "branch": "feature", "from": "main", "message": "...", "files": { } } ] }
/// </code>
/// A commit's tree is its parent's (the branch tip, else the tip of <c>from</c>) plus its <c>files</c>.
/// </summary>
public sealed class FixtureRepo : IDisposable
{
    private static readonly Signature Sig = new("Fixture", "fixture@example.invalid", new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private FixtureRepo(string root) => Root = root;

    /// <summary>The working folder (the repository root).</summary>
    public string Root { get; }

    /// <summary>Builds a repository from <paramref name="layers"/> (folder paths), in order. HEAD's tree is not checked out.</summary>
    public static FixtureRepo Build(params string[] layers) => Build(checkout: false, layers);

    /// <summary>
    /// M3-07: as <see cref="Build(string[])"/>, with HEAD's tree checked out (index and working folder) before the layers'
    /// <c>files/</c> are copied over, so a delivery run sees a clean working folder (worktrees, the base hand-off).
    /// </summary>
    public static FixtureRepo BuildCheckedOut(params string[] layers) => Build(checkout: true, layers);

    private static FixtureRepo Build(bool checkout, string[] layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        var data = new List<GitData>();
        foreach (var layer in layers)
        {
            if (!Directory.Exists(layer))
                throw new DirectoryNotFoundException($"fixture layer {layer} does not exist");
            var gitFile = Path.Combine(layer, "git.json");
            if (File.Exists(gitFile))
                data.Add(JsonSerializer.Deserialize<GitData>(File.ReadAllText(gitFile), Json)!);
        }
        // The folder is the project's name on screen; the last layer that names it wins.
        var name = data.Select(d => d.Name).LastOrDefault(n => n is not null) ?? "repo";
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"fixture name '{name}' is not a plain folder name", nameof(layers));
        var root = Path.Combine(Directory.CreateTempSubdirectory("km-fixture-").FullName, name);
        Directory.CreateDirectory(root);
        var fixture = new FixtureRepo(root);
        try
        {
            Repository.Init(root);
            using (var repo = new Repository(root))
            {
                var head = data.Select(d => Apply(repo, d)).LastOrDefault(h => h is not null) ?? "main";
                repo.Refs.UpdateTarget("HEAD", "refs/heads/" + head);
                if (checkout && repo.Head.Tip is { } tip)
                    repo.Reset(ResetMode.Hard, tip);
            }
            foreach (var layer in layers)
                CopyTree(Path.Combine(layer, "files"), root);
            return fixture;
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    /// <summary>A path under the source tree (the folder holding <c>Kodemancer.slnx</c>), e.g. <c>tests/fixtures/app/x</c>.</summary>
    public static string SourcePath(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kodemancer.slnx")))
            dir = dir.Parent;
        return dir is null
            ? throw new DirectoryNotFoundException("the source tree (Kodemancer.slnx) is not above the test binaries")
            : Path.Combine(dir.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>Writes (or replaces) a file under the repository, creating its folder.</summary>
    public string Write(string relative, string text)
    {
        var full = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    public string PathOf(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static string? Apply(Repository repo, GitData data)
    {
        foreach (var c in data.Commits ?? [])
        {
            var branchRef = "refs/heads/" + c.Branch;
            var parent = (repo.Refs[branchRef] ?? (c.From is null ? null : repo.Refs["refs/heads/" + c.From]))?.ResolveToDirectReference()?.Target as Commit;
            var tree = parent is null ? new TreeDefinition() : TreeDefinition.From(parent.Tree);
            foreach (var (path, text) in c.Files ?? new Dictionary<string, string>())
                tree.Add(path, repo.ObjectDatabase.CreateBlob(new MemoryStream(Encoding.UTF8.GetBytes(text))), Mode.NonExecutableFile);
            var commit = repo.ObjectDatabase.CreateCommit(Sig, Sig, c.Message, repo.ObjectDatabase.CreateTree(tree), parent is null ? [] : [parent],
                prettifyMessage: false);
            repo.Refs.Add(branchRef, commit.Id, "fixture", allowOverwrite: true);
        }
        return data.Head;
    }

    private static void CopyTree(string from, string to)
    {
        if (!Directory.Exists(from))
            return;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    public void Dispose()
    {
        var top = Path.GetDirectoryName(Root)!;
        if (!Directory.Exists(top))
            return;
        // Git objects are read-only on Windows.
        foreach (var f in Directory.EnumerateFiles(top, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(top, recursive: true);
    }

    private sealed record GitData(string? Name, string? Head, IReadOnlyList<CommitData>? Commits);

    private sealed record CommitData(string Branch, string? From, string Message, IReadOnlyDictionary<string, string>? Files);
}
