using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Evals;
using Kodemancer.Testing.Fakes;
using LibGit2Sharp;
using EvalHostProgram = Kodemancer.EvalHost.Program;

namespace Kodemancer.Cli.Tests.Eval;

/// <summary>
/// M2-14: one exit-eval sandbox under TMPDIR. A seeded repository gets the 5-task fixture spec (<c>evals/delivery/exit-5</c>)
/// with its <c>{tool:&lt;id&gt;}</c> proofs resolved on this machine (principle 8); worktrees go to a local data folder in the
/// sandbox. <c>deliver</c> runs in-process (crash points) or as the test host process (real kills); the end state is checked
/// against Git and reduced to a <see cref="Snapshot"/> that two runs can compare.
/// </summary>
internal sealed partial class ExitEval : IDisposable
{
    public const string Spec = "EXIT5";
    public static readonly string[] TaskIds = ["T1", "T2", "T3", "T4", "T5"];
    public static string HostDll => Path.Combine(AppContext.BaseDirectory, "Kodemancer.EvalHost.dll");

    /// <summary>
    /// The proof tool, declared as data: the test host's <c>check</c> mode, found by its version line. Its native launcher,
    /// since a proof's arguments must stay inside the worktree (a <c>dotnet &lt;dll&gt;</c> entry is refused, outside_workspace).
    /// </summary>
    public static ToolSpec CheckTool => new("check", "^" + Regex.Escape(EvalHostProgram.VersionLine),
    [
        new ToolProbe([Path.Combine(AppContext.BaseDirectory, "Kodemancer.EvalHost.exe")], ["--version"], "windows"),
        new ToolProbe([Path.Combine(AppContext.BaseDirectory, "Kodemancer.EvalHost")], ["--version"], "linux"),
        new ToolProbe([Path.Combine(AppContext.BaseDirectory, "Kodemancer.EvalHost")], ["--version"], "macos"),
    ]);

    private readonly CliSandbox _box = new();

    /// <summary>The branch of the seed commit (Git's default branch name on this machine).</summary>
    public string SeedBranch { get; }

    public ExitEval()
    {
        Repository.Init(Repo);
        using (var repo = new Repository(Repo))
        {
            File.WriteAllText(Path.Combine(Repo, "README.md"), "fixture\n");
            Commands.Stage(repo, "README.md");
            var sig = new Signature("T", "t@example.invalid", DateTimeOffset.UnixEpoch);
            repo.Commit("seed", sig, sig);
            SeedBranch = repo.Head.FriendlyName;
        }
        var tool = ToolResolver.System.Resolve(CheckTool);
        Assert.True(tool.Found, "the eval proof tool did not resolve: " + tool.TriedText);
        var source = Path.Combine(AppContext.BaseDirectory, "evals", "delivery", "exit-5");
        foreach (var file in Directory.EnumerateFiles(source, "*.md", SearchOption.AllDirectories))
        {
            var target = Path.Combine(Paths.SpecDir(Spec), Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, ToolPlaceholder().Replace(File.ReadAllText(file).ReplaceLineEndings("\n"),
                m => m.Groups[1].Value == CheckTool.Id ? Escaped(tool.Display!) : throw new InvalidOperationException("undeclared tool " + m.Value)));
        }
        _box.WriteConfig(Config, ConfigPath);
    }

    /// <summary>
    /// The launcher as it goes inside a double-quoted YAML proof: escaped like M2-04's JSON substitution (a subset of YAML's
    /// escapes), so a Windows path's backslashes (<c>C:\Users</c> reads as a bad <c>\U</c> escape) stay literal.
    /// </summary>
    private static string Escaped(string launcher) => JsonEncodedText.Encode(launcher, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();

    public string Repo => _box.Repo;

    public string LocalData => Path.Combine(_box.Root, "localdata");

    public string ConfigPath => Path.Combine(_box.Root, "config.json");

    public DeliveryPaths Paths => new(Repo);

    public string Output => _box.Out + "\n" + _box.Err;

    /// <summary>Every model request the in-process runs sent, by backend.</summary>
    public List<FakeModelBackend> Backends { get; } = [];

    /// <summary>Approves the fixture spec; any other end fails with the CLI's stdout and stderr.</summary>
    public async Task Approve()
    {
        var code = await CliApp.RunAsync(["approve", Spec, "--repo", Repo], Host(null), CancellationToken.None);
        Assert.True(code == 0, $"approve exited {code}:\n{Output}");
    }

    public Task<int> DeliverInProcess(Action<string>? crashPoint = null) =>
        CliApp.RunAsync(["deliver", Spec, "--repo", Repo, "--config", ConfigPath], Host(crashPoint), CancellationToken.None);

    private CliHost Host(Action<string>? crashPoint) => EvalHostProgram.Host(_box.Out, _box.Err, LocalData, crashPoint, () =>
    {
        var backend = EvalHostProgram.Script.Backend();
        lock (Backends)
            Backends.Add(backend);
        return backend;
    });

    /// <summary>Starts the test host's <c>deliver</c> as its own process (output kept in <see cref="Output"/> when it ends).</summary>
    public Process StartHost()
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { HostDll, "deliver", Repo, Spec, ConfigPath, LocalData })
            info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new InvalidOperationException("the eval host did not start");
        process.OutputDataReceived += (_, e) => Log(e.Data);
        process.ErrorDataReceived += (_, e) => Log(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private void Log(string? line)
    {
        if (line is not null)
            lock (_box.Out)
                _box.Out.WriteLine(line);
    }

    /// <summary>Leaves the run lock of a process that is gone, so the next <c>deliver</c> takes it over (M2-12).</summary>
    public void LeaveDeadRunLock() => _ = RunLock.Acquire(Paths.LockFile(Spec), new DeadProbe()).Value;

    public SpecState State() => new StateStore(Paths).Load(Spec).Value.State!;

    /// <summary>The integration tip's files outside the receipts, and each receipt minus what differs between equal runs.</summary>
    public SortedDictionary<string, string> Snapshot()
    {
        using var repo = new Repository(Repo);
        var tip = repo.Branches["kodemancer/" + Spec].Tip;
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, blob) in Files(tip.Tree, ""))
            result[path] = path.Contains("/receipts/", StringComparison.Ordinal) ? Normalized(blob.GetContentText()) : blob.GetContentText();
        return result;
    }

    /// <summary>
    /// Excluded, as they differ between two correct runs: timestamps (receipt and attempt start, proof durations), the
    /// tested/reviewed SHAs (task-branch commits carry their time; a resumed session adds a WIP commit), and whether the
    /// integration reused the in-memory evidence (a resumed integration proves the candidate again, Q15).
    /// </summary>
    internal static string Normalized(string receiptJson)
    {
        var r = Receipt.FromJson(System.Text.Encoding.UTF8.GetBytes(receiptJson)).Value;
        return JsonSerializer.Serialize(new
        {
            r.SpecId, r.TaskId, r.Title, r.Criteria, r.Proof, r.FindingsResolved, r.Spend, r.Pending, Review = new { r.Review.ReviewerModel, r.Review.Verdict },
            Runs = r.ProofRuns.Select(p => new { p.Command, p.ExitCode, p.TimedOut, p.OutputTail }),
            Attempts = r.Attempts.Select(a => new { a.Number, a.Tier, a.Model }),
        });
    }

    internal static IEnumerable<(string Path, Blob Blob)> Files(Tree tree, string prefix)
    {
        foreach (var entry in tree)
        {
            var path = prefix + entry.Name;
            if (entry.Target is Tree sub)
                foreach (var f in Files(sub, path + "/"))
                    yield return f;
            else if (entry.Target is Blob blob)
                yield return (path, blob);
        }
    }

    private const string Config = """
        {
          "connections": [
            { "id": "claude", "protocol": "anthropic", "lab": "anthropic" },
            { "id": "openai", "protocol": "responses", "baseUrl": "https://api.openai.com/v1", "lab": "openai" }
          ],
          "tiers": {
            "deep": { "connection": "claude", "model": "claude-opus-4-1" },
            "standard": { "connection": "claude", "model": "claude-sonnet-4-5" },
            "fast": { "connection": "openai", "model": "gpt-5-mini" }
          },
          "review": { "tier": "fast", "requireDifferentLab": true }
        }
        """;

    [GeneratedRegex(@"\{tool:([^{}""\s]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex ToolPlaceholder();

    private sealed class DeadProbe : IProcessProbe
    {
        public int CurrentPid => int.MaxValue - 1;

        public DateTimeOffset? StartTimeOf(int pid) => DateTimeOffset.UnixEpoch;
    }

    public void Dispose() => _box.Dispose();
}
