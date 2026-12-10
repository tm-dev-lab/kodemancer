using System.Diagnostics;
using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M2-19 review F-01/F-02/G-02: the command the hand-off prints, run exactly as printed by a real shell (sh; on Windows
/// powershell.exe 5.1, else pwsh) and the git CLI, on a checkout built by the app's own pieces: the untracked spec folder the planner leaves, the
/// app's <c>.kodemancer/.gitignore</c>, a real plan approval and a task commit with its receipt. Skipped when git or the
/// shell is not installed.
/// </summary>
public sealed class BaseHandoffGitCliTests : IDisposable
{
    private const string Spec = "s1";
    private static readonly GitIdentity Who = new("Ana Dev", "ana@example.invalid");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] SpecMd = Encoding.UTF8.GetBytes("# s1\n");
    private static readonly byte[] TaskMd = Encoding.UTF8.GetBytes("---\nid: T1\n---\nDo it.\n");
    private readonly GitFixture _fx = new();
    private readonly Repository _repo;
    private string _tip = "";

    public BaseHandoffGitCliTests()
    {
        _repo = _fx.Init();
        _repo.Config.Set("core.autocrlf", false);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _fx.Dispose();
    }

    private string Root => Path.TrimEndingDirectorySeparator(_repo.Info.WorkingDirectory);

    /// <summary>The base <paramref name="branch"/> checked out with the spec folder untracked, and the integration branch one task ahead.</summary>
    private void Build(string branch, string ignore)
    {
        var start = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["b.txt"] = "b\n" }, "init", [], "refs/heads/" + branch);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/" + branch);
        Commands.Checkout(_repo, _repo.Branches[branch], new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        var paths = new DeliveryPaths(Root);
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.GitIgnore, ignore);
        Directory.CreateDirectory(paths.TasksDir(Spec));
        File.WriteAllBytes(paths.SpecFile(Spec), SpecMd);
        File.WriteAllBytes(paths.TaskFile(Spec, "T1"), TaskMd);

        using var main = GitRepository.Open(Root).Value;
        var plan = PlanApproval.Approve(main, Spec, start.Sha, PlanApproval.Files(Spec, SpecMd, [("T1.md", TaskMd)]), Who, Now).Value;
        var planCommit = _repo.Lookup<Commit>(plan.Tip);
        _tip = GitFixture.Commit(_repo, new Dictionary<string, string>
        {
            ["a.txt"] = "done\n",
            ["b.txt"] = "b\n",
            [".kodemancer/specs/s1/spec.md"] = "# s1\n",
            [".kodemancer/specs/s1/tasks/T1.md"] = "---\nid: T1\n---\nDo it.\n",
            [".kodemancer/specs/s1/receipts/T1.json"] = "{}\n",
        }, "feat(s1): T1 - Do it", [planCommit], "refs/heads/kodemancer/s1").Sha;
    }

    private HandoffState Handoff(string branch)
    {
        using var main = GitRepository.Open(Root).Value;
        var start = _repo.Refs["refs/heads/" + branch].ResolveToDirectReference().TargetIdentifier;
        return BaseHandoff.Run(main, Spec, branch, start, Who, Now);
    }

    private string Tip(string branch) => _repo.Refs["refs/heads/" + branch].ResolveToDirectReference().TargetIdentifier;

    [Fact]
    public void PrintedCommand_BaseCheckedOutWithSpecFolderUntracked_FastForwardsBase_F01()
    {
        // A tracked change the fast-forward does not touch: M2-25 leaves the checkout alone, git's own ff-only still works.
        Build("main", DeliveryPaths.GitIgnoreContent);
        File.WriteAllText(Path.Combine(Root, "b.txt"), "mine\n");
        var h = Handoff("main");
        Assert.Equal(HandoffCodes.CheckoutDirty, h.Code);
        Assert.Equal(Root, h.RunIn);

        if (Shell(h.RunIn!, Printed(h)) is not { } run)
            return; // git or the shell absent: nothing to check
        Assert.True(run.Exit == 0, run.Output);
        Assert.Equal(_tip, Tip("main"));
        Assert.Equal("done\n", File.ReadAllText(Path.Combine(Root, "a.txt")));
        Assert.Equal("mine\n", File.ReadAllText(Path.Combine(Root, "b.txt")));
        Assert.Equal(SpecMd, File.ReadAllBytes(new DeliveryPaths(Root).SpecFile(Spec)));
        Assert.True(File.Exists(Path.Combine(Root, ".kodemancer", "specs", "s1", "receipts", "T1.json")));
    }

    [Fact]
    public void Handoff_CleanBaseCheckedOutWithSpecFolderUntracked_AdvancesItLikeGit_M2_25()
    {
        // The app's real layout: the planner's spec copies sit ignored where the tip commits identical files. They are not
        // in the way (M2-19 F-01 rule), so the checked-out base advances and git sees a clean checkout at the tip.
        Build("main", DeliveryPaths.GitIgnoreContent);
        var h = Handoff("main");
        Assert.Equal(HandoffCodes.AdvancedCheckout, h.Code);
        Assert.Equal(_tip, Tip("main"));
        Assert.Equal("done\n", File.ReadAllText(Path.Combine(Root, "a.txt")));
        Assert.Equal(SpecMd, File.ReadAllBytes(new DeliveryPaths(Root).SpecFile(Spec)));
        Assert.Equal("{}\n", File.ReadAllText(Path.Combine(Root, ".kodemancer", "specs", "s1", "receipts", "T1.json")));

        if (Shell(Root, "git status --porcelain") is not { } status)
            return;
        Assert.Equal(0, status.Exit);
        // Only the app's untracked .gitignore may show; every committed path is clean.
        Assert.All(status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries), l => Assert.StartsWith("?? .kodemancer/", l, StringComparison.Ordinal));
    }

    [Fact]
    public void PrintedCommand_BaseNotCheckedOut_SwitchesToBaseBeforeMerging_F02()
    {
        // base_moved: run from a checkout on another branch, the command still brings the work into main only.
        Build("main", DeliveryPaths.GitIgnoreContent);
        var start = _repo.Lookup<Commit>(Tip("main"));
        _repo.Refs.Add("refs/heads/other", start.Id);
        _repo.Refs.UpdateTarget("HEAD", "refs/heads/other"); // same tree: the checkout stays clean
        var moved = GitFixture.Commit(_repo, new Dictionary<string, string> { ["a.txt"] = "a\n", ["b.txt"] = "b\n" }, "user", [start], "refs/heads/main");
        using (var main = GitRepository.Open(Root).Value)
        {
            var h = BaseHandoff.Run(main, Spec, "main", start.Sha, Who, Now);
            Assert.Equal(HandoffCodes.BaseMoved, h.Code);
            Assert.Equal(BaseHandoff.Command("main", "kodemancer/s1", fastForward: false), h.Command);
            if (Shell(h.RunIn!, Printed(h)) is not { } run)
                return;
            Assert.True(run.Exit == 0, run.Output);
        }
        Assert.Equal(start.Sha, Tip("other"));
        var merged = _repo.Lookup<Commit>(Tip("main"));
        Assert.Equal([moved.Sha, _tip], merged.Parents.Select(p => p.Sha));
    }

    [Fact]
    public void Handoff_LegacyIgnoreWithoutSpecs_ReportsFilesInTheWay_AndPlainMergeFails_F01()
    {
        // The root cause: with only state/ and logs/ ignored, git refuses to merge over the untracked spec folder.
        Build("main", DeliveryPaths.LegacyGitIgnoreContent);
        var h = Handoff("main");
        Assert.Equal(HandoffCodes.FilesInTheWay, h.Code);
        Assert.Contains(".kodemancer/specs/s1/spec.md", h.Detail, StringComparison.Ordinal);

        if (Shell(Root, "git merge --ff-only kodemancer/s1") is not { } run)
            return;
        Assert.NotEqual(0, run.Exit);
        Assert.Contains("untracked working tree files would be overwritten", run.Output, StringComparison.Ordinal);
        Assert.NotEqual(_tip, Tip("main"));
    }

    /// <summary>The command as the user copies it: the backticked text of the printed advice, after "run in &lt;folder&gt;: ".</summary>
    private static string Printed(HandoffState h)
    {
        var prefix = $"; run in {h.RunIn}: `";
        var at = h.Advice.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(at >= 0 && h.Advice.EndsWith('`'), h.Advice);
        var command = h.Advice[(at + prefix.Length)..^1];
        Assert.Equal(h.Command, command);
        return command;
    }

    /// <summary>Runs <paramref name="command"/> through the shell the printed commands target; null when git or the shell is missing.</summary>
    private (int Exit, string Output)? Shell(string cwd, string command)
    {
        if (Process(cwd, "git", ["--version"]) is not { Exit: 0 })
            return null;
        // G-02: on Windows the command must run in Windows PowerShell 5.1 (the default terminal); pwsh when it is absent.
        if (!OperatingSystem.IsWindows())
            return Process(cwd, "/bin/sh", ["-c", command]);
        return Process(cwd, "powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command])
            ?? Process(cwd, "pwsh", ["-NoProfile", "-NonInteractive", "-Command", command]);
    }

    private (int Exit, string Output)? Process(string cwd, string file, string[] args)
    {
        var psi = new ProcessStartInfo(file) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        psi.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(_fx.Root, "no-global-config");
        psi.Environment["GIT_CEILING_DIRECTORIES"] = _fx.Root;
        // A real merge commit needs an identity and must not open an editor; neither changes the printed command.
        psi.Environment["GIT_AUTHOR_NAME"] = psi.Environment["GIT_COMMITTER_NAME"] = "Test";
        psi.Environment["GIT_AUTHOR_EMAIL"] = psi.Environment["GIT_COMMITTER_EMAIL"] = "test@example.invalid";
        psi.Environment["GIT_MERGE_AUTOEDIT"] = "no";
        try
        {
            using var p = System.Diagnostics.Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, output + stderr.Result);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
