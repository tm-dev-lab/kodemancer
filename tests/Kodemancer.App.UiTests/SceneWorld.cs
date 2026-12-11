using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.App.UiTests;

/// <summary>
/// The world a scene starts in: project folders placed where the frames show them (<c>C:\dev\invoicer</c>, from the
/// M3-04 fixture layers), the recent list, the model connections and Git's identity. Git and the app's config read
/// private files, never the runner's.
/// </summary>
internal sealed class SceneWorld : IDisposable
{
    private readonly string _root;
    private readonly List<string> _placed = [];
    private readonly List<RunLock> _locks = [];

    private static readonly LibGit2Sharp.Signature Sig = new("Fixture", "fixture@example.invalid", new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));

    public SceneWorld(string scene)
    {
        _root = Environment.GetEnvironmentVariable("KODEMANCER_UI_PROJECTS") is { Length: > 0 } projects
            ? projects
            : Path.Combine(Path.GetTempPath(), "km-projects");
        Directory.CreateDirectory(_root);
        Scratch = Directory.CreateTempSubdirectory("km-scene-" + scene + "-").FullName;
        DataDir = Path.Combine(Scratch, "data");
        Identity(set: true);
        Connections(0);
    }

    /// <summary>Per-scene temporary folder: the app's data, the private Git and app configs.</summary>
    public string Scratch { get; }

    public string DataDir { get; }

    public static string Layer(string name) => FixtureRepo.SourcePath("tests/fixtures/app/" + name);

    /// <summary>Builds the fixture from its layers and copies it to <c>&lt;projects&gt;\&lt;name&gt;</c>.</summary>
    public string Project(string name, params string[] layers)
    {
        using var repo = FixtureRepo.Build(layers.Select(Layer).ToArray());
        return Place(name, repo.Root);
    }

    private string Place(string name, string built)
    {
        var target = Path.Combine(_root, name);
        Remove(target);
        Copy(built, target);
        _placed.Add(target);
        return target;
    }

    private string Fresh(string name)
    {
        var target = Path.Combine(_root, name);
        Remove(target);
        Directory.CreateDirectory(target);
        _placed.Add(target);
        return target;
    }

    /// <summary>M3-23: as <see cref="Project"/>, with HEAD checked out, so Git reads a clean working folder (the intake offer).</summary>
    public string CheckedOut(string name, params string[] layers)
    {
        using var repo = FixtureRepo.BuildCheckedOut(layers.Select(Layer).ToArray());
        return Place(name, repo.Root);
    }

    /// <summary>M3-23 (S4): a repository whose only commit is empty: nothing to analyze, the new-project board.</summary>
    public string EmptyProject(string name)
    {
        var target = Fresh(name);
        LibGit2Sharp.Repository.Init(target);
        using var git = new LibGit2Sharp.Repository(target);
        git.Commit("Initial commit\n", Sig, Sig, new LibGit2Sharp.CommitOptions { AllowEmptyCommit = true });
        return target;
    }

    /// <summary>
    /// M3-23 (gap2/IntakeEdges B): a monorepo too big to read at once: 14,900 files in 9 top folders, as the frame shows it. Built in
    /// place and committed as one change; the files are tiny and alike (only the count matters: it decides a large project).
    /// </summary>
    public string LargeProject(string name)
    {
        var target = Fresh(name);
        LibGit2Sharp.Repository.Init(target);
        File.WriteAllText(Path.Combine(target, "README.md"), "# " + name + "\n");
        foreach (var (folder, count) in new[]
                 {
                     ("billing-api", 2140), ("web-app", 3310), ("jobs", 2600), ("mobile", 2400), ("admin", 1800), ("docs", 1200),
                     ("shared", 900), ("infra", 350), ("scripts", 200),
                 })
        {
            var dir = Path.Combine(target, folder, "src");
            Directory.CreateDirectory(dir);
            for (var i = 0; i < count; i++)
                File.WriteAllText(Path.Combine(dir, $"part{i:D4}.txt"), $"{folder} {i}\n");
        }
        using var git = new LibGit2Sharp.Repository(target);
        LibGit2Sharp.Commands.Stage(git, "*");
        git.Commit("Initial commit\n", Sig, Sig, new LibGit2Sharp.CommitOptions());
        return target;
    }

    /// <summary>A plain folder with a file in it (S3's <c>notes</c>).</summary>
    public string Folder(string name)
    {
        var target = Path.Combine(_root, name);
        Remove(target);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "todo.md"), "- milk\n");
        _placed.Add(target);
        return target;
    }

    /// <summary>
    /// A run lock on <paramref name="specId"/> held by this test host, as a CLI run holds it. The fixture's lock names
    /// PID 4242, which the app's real probe reads as stopped (M3-06). Released when the scene ends.
    /// </summary>
    public void LiveRun(string project, string specId)
    {
        var path = Path.Combine(project, ".kodemancer", "state", specId + ".lock");
        Assert.True(RunLock.Acquire(path, new SystemProcessProbe()).TryGetValue(out var held), $"run lock not taken: {path}");
        _locks.Add(held);
    }

    /// <summary>
    /// M3-24 UI part B: the scene's run ends, as a run that stopped at its safe point: every lock this scene holds is released
    /// (a scene holds one), and <paramref name="specId"/>'s lock file is gone.
    /// </summary>
    public void EndRun(string project, string specId)
    {
        var path = Path.Combine(project, ".kodemancer", "state", specId + ".lock");
        foreach (var held in _locks.ToList())
        {
            held.Dispose();
            _locks.Remove(held);
        }
        Assert.False(File.Exists(path), $"run lock still there: {path}");
    }

    /// <summary>
    /// Replaces a project file with a fixture layer's copy the way the CLI saves state: a temporary file beside it, then
    /// a rename over the old one.
    /// </summary>
    public static void Replace(string project, string layer, string relative)
    {
        var target = Path.Combine(project, relative);
        var temp = target + ".tmp";
        File.Copy(Path.Combine(Layer(layer), "files", relative), temp, overwrite: true);
        File.Move(temp, target, overwrite: true);
    }

    public void Recent(string path, DateTimeOffset when) => Assert.True(new RecentProjectsStore(DataDir).Add(path, when).IsSuccess);

    /// <summary>Git's name and email in a private global config, or none at all (<c>git_identity_missing</c>).</summary>
    public void Identity(bool set)
    {
        var config = Path.Combine(Scratch, "gitconfig");
        File.WriteAllText(config, set
            ? "[user]\n\tname = Kodemancer Test\n\temail = test@example.invalid\n[init]\n\tdefaultBranch = main\n[commit]\n\tgpgsign = false\n"
            : string.Empty);
        Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
        Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        foreach (var name in new[] { "GIT_AUTHOR_NAME", "GIT_AUTHOR_EMAIL", "GIT_COMMITTER_NAME", "GIT_COMMITTER_EMAIL", "EMAIL" })
            Environment.SetEnvironmentVariable(name, null);
    }

    /// <summary>M3-38: the scene's private global Git config as it is now (the form writes there, never the machine's).</summary>
    public string GlobalGitConfig() => File.ReadAllText(Path.Combine(Scratch, "gitconfig"));

    /// <summary>The model connections the app counts (S1 step 1): a private APPDATA with that many in its config.</summary>
    public void Connections(int count)
    {
        var appData = Path.Combine(Scratch, "roaming");
        var dir = Path.Combine(appData, "Kodemancer");
        Directory.CreateDirectory(dir);
        var connections = string.Join(",\n", Enumerable.Range(1, count).Select(i =>
            $"    {{ \"id\": \"c{i}\", \"protocol\": \"chat\", \"baseUrl\": \"http://localhost:1{i}434/v1\", \"keyRef\": \"none\" }}"));
        var tiers = count > 0 ? "\"Standard\": { \"connection\": \"c1\", \"model\": \"m\" }" : string.Empty;
        File.WriteAllText(Path.Combine(dir, "config.json"), $"{{\n  \"connections\": [\n{connections}\n  ],\n  \"tiers\": {{ {tiers} }}\n}}\n");
        Environment.SetEnvironmentVariable("APPDATA", appData);
    }

    /// <summary>
    /// M3-15: two AI services in the private APPDATA config (Claude tested and working, OpenAI waiting for its key) and the
    /// remembered test that makes Claude's row read "Works". Keys stay in the app's memory (<c>--settings-scene</c>).
    /// </summary>
    public void AiServices()
    {
        Connections(0);
        var dir = Path.Combine(Scratch, "roaming", "Kodemancer");
        File.WriteAllText(Path.Combine(dir, "config.json"), """
            {
              "connections": [
                { "id": "claude", "protocol": "anthropic" },
                { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1" }
              ],
              "tiers": {
                "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
                "fast": { "connection": "openai", "model": "gpt-5-mini" }
              },
              "review": { "tier": "fast", "requireDifferentLab": true }
            }
            """);
        var host = new Kodemancer.Hosting.HostContext { GetEnv = Environment.GetEnvironmentVariable, Credentials = null };
        Assert.True(Kodemancer.Hosting.ConfigFile.Load(host, null, repo: null).TryGetValue(out var file), "the scene's config did not load");
        var claude = file.Config.Connections.Single(c => c.Id == "claude");
        Directory.CreateDirectory(DataDir);
        var record = new ConnectionTestRecord(claude.Id, ConnectionTestLog.Fingerprint(claude), true, "ok", DateTimeOffset.Parse(AppSession.Now, System.Globalization.CultureInfo.InvariantCulture).AddMinutes(-20));
        Assert.True(new ConnectionTestLog(DataDir).Record(record).IsSuccess);
    }

    /// <summary>
    /// M3-28: AI services bound for every role of a run (<see cref="SceneRuns.Config"/>), for the scenes that build with the held
    /// model (<c>--runs hold</c>). Keys stay in the app's memory; nothing is sent.
    /// </summary>
    public void BuildingAi()
    {
        Connections(0);
        File.WriteAllText(Path.Combine(Scratch, "roaming", "Kodemancer", "config.json"), SceneRuns.Config);
    }

    private static void Copy(string from, string to)
    {
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    private static void Remove(string path)
    {
        if (!Directory.Exists(path))
            return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal); // Git's objects are read-only
        Directory.Delete(path, recursive: true);
    }

    public void Dispose()
    {
        foreach (var held in _locks)
            held.Dispose();
        foreach (var path in _placed)
            Remove(path);
        Remove(Scratch);
    }
}
