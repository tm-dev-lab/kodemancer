using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Permissions;

public sealed class CommandEvaluatorTests
{
    private static readonly CommandPolicy Policy = new(
        allowed: ["dotnet test*", "dotnet  build", "git status", "git log*", "ls*", "sh *", "python*", "npm test", "cargo test*", "grep *", "env *", "xargs *"],
        denied: ["rm -rf *", "curl *"]);

    internal static Verdict Eval(string command, AgentRole role = AgentRole.Developer, bool windows = false, CommandPolicy? policy = null, bool shellWrapper = false)
    {
        var tokens = CommandTokenizer.Tokenize(command);
        Assert.True(tokens.IsSuccess);
        return CommandEvaluator.Evaluate(tokens.Value, policy ?? Policy, role, windows, shellWrapper).Verdict;
    }

    [Theory]
    [InlineData("dotnet test")]
    [InlineData("dotnet test --filter X")]
    [InlineData("dotnet build")] // LTP-071 F04: the pattern's double space is normalized.
    [InlineData("git status")]
    [InlineData("ls -la src")]
    public void Evaluate_AllowlistedPlainCommand_Allows_LTP067(string command) =>
        Assert.Equal(Verdict.Allow, Eval(command));

    [Theory]
    // LTP-071: the allow match uses the raw program token, so a path never inherits a bare-name pattern.
    [InlineData("/usr/bin/git status")]
    [InlineData("/abs/workspace/bin/Debug/net10.0/git status")]
    public void Evaluate_PathQualifiedProgramWithBareNamePattern_NeedsApproval_LTP071(string command) =>
        Assert.Equal(Verdict.NeedsApproval, Eval(command));

    [Fact]
    public void Evaluate_PathQualifiedProgramInTrustedDirWithItsOwnPattern_Allows_LTP054() =>
        Assert.Equal(Verdict.Allow, Eval("/usr/bin/git status", policy: new(allowed: ["/usr/bin/git status"])));

    [Theory]
    // LTP-054: a program outside the trusted system directories is never Allow, even with its exact pattern.
    [InlineData("/abs/workspace/bin/git status", false)]
    [InlineData("C:\\ws\\bin\\Debug\\git.exe status", true)]
    [InlineData("/usr/bin/../../ws/git status", false)]
    public void Evaluate_UntrustedProgramPathWithExactPattern_NeedsApproval_LTP054(string command, bool windows) =>
        Assert.Equal(Verdict.NeedsApproval, Eval(command, windows: windows, policy: new(allowed: [command, "git status"])));

    [Theory]
    [InlineData("dotnet run")] // LTP-070: dotnet run executes code.
    [InlineData("make all")]
    [InlineData("unknown-tool x")]
    [InlineData("npm install")]
    [InlineData("Dotnet test")] // LTP-071: case-sensitive off Windows.
    [InlineData("git status \"a b\"")] // LTP-071 F08: a token with spaces never matches.
    [InlineData("grep $HOME README")] // shell characters are literal but never allowed.
    [InlineData("grep \"a;b\" README")]
    public void Evaluate_NotAllowlistedOrUnsafe_NeedsApproval_LTP067(string command) =>
        Assert.Equal(Verdict.NeedsApproval, Eval(command));

    [Theory]
    [InlineData("sh -c ls")] // LTP-070: `sh *` allowlisted, still never Allow.
    [InlineData("bash -c \"ls\"")]
    [InlineData("python3 script.py")]
    [InlineData("env FOO=1 ls")]
    [InlineData("FOO=1 ls")]
    [InlineData("xargs ls")]
    [InlineData("find . -name x -delete")]
    [InlineData("cmd /c dir")]
    [InlineData("powershell -c Get-ChildItem")]
    [InlineData("node build.js")]
    [InlineData("npx jest")]
    public void Evaluate_WrapperOrInterpreter_NeverAllows_LTP070(string command) =>
        Assert.NotEqual(Verdict.Allow, Eval(command));

    [Fact]
    public void Evaluate_ShellWrapperPreparedCommand_NeedsApproval_LTP070() =>
        Assert.Equal(Verdict.NeedsApproval, Eval("npm test", windows: true, shellWrapper: true));

    [Theory]
    [InlineData("GIT.EXE status")] // LTP-071 Windows: case-insensitive program, PATHEXT stripped.
    [InlineData("DOTNET test")]
    public void Evaluate_WindowsProgramForms_Allow_LTP071(string command) =>
        Assert.Equal(Verdict.Allow, Eval(command, windows: true));

    [Theory]
    // LTP-054 Windows note: an absolute program is Allow only in a trusted directory and with its own pattern.
    [InlineData("C:\\Git\\cmd\\git.exe status", "git status", Verdict.NeedsApproval)]
    [InlineData("C:\\Windows\\System32\\WHOAMI.EXE /all", "whoami /all", Verdict.NeedsApproval)]
    [InlineData("C:\\Windows\\System32\\WHOAMI.EXE /all", "C:\\Windows\\System32\\whoami /all", Verdict.Allow)]
    public void Evaluate_WindowsAbsoluteProgram_TrustedDirAndOwnPatternOnly_LTP054(string command, string pattern, Verdict expected) =>
        Assert.Equal(expected, Eval(command, windows: true, policy: new(allowed: [pattern])));

    [Theory]
    [InlineData("rm -rf build")]
    [InlineData("RM -rf build")] // LTP-068: case.
    [InlineData("/bin/rm -rf build")] // absolute path.
    [InlineData("rm.exe -rf build")] // PATHEXT.
    [InlineData("del -rf build")] // delete aliases fold together.
    [InlineData("Remove-Item -rf build")]
    [InlineData("env rm -rf build")] // wrapper suffix.
    [InlineData("nohup timeout 5 rm -rf build")]
    [InlineData("FOO=1 rm -rf build")]
    [InlineData("sh -c \"echo hi; rm -rf build\"")] // inline shell code.
    [InlineData("bash -lc \"ls && rm -rf build\"")]
    [InlineData("cmd /c rm -rf build")]
    [InlineData("powershell -Command \"rm -rf build\"")]
    [InlineData("python3 -c \"import os; os.system('rm -rf build')\"")] // embedded code.
    [InlineData("awk \"BEGIN { system(\\\"rm -rf x\\\") }\"")]
    [InlineData("curl http://example.invalid")]
    public void Evaluate_DeniedInAnyForm_Denies_LTP068(string command) =>
        Assert.Equal(Verdict.Deny, Eval(command));

    [Theory]
    [InlineData("grep rm README")] // a mere argument is not a match.
    [InlineData("python -m black --format x")] // `format *` built-in deny needs a word start.
    public void Evaluate_DeniedWordAsPlainArgument_DoesNotDeny_LTP068(string command) =>
        Assert.NotEqual(Verdict.Deny, Eval(command));

    [Theory]
    [InlineData("rm -rf /")]
    [InlineData("shutdown -h now")]
    [InlineData("mkfs.ext4 /dev/sda")]
    [InlineData("git push --force origin main")]
    [InlineData("rd /s /q C:\\")]
    [InlineData("format C:")]
    public void Evaluate_BuiltInDenies_DenyWithEmptyPolicy_LTP067(string command) =>
        Assert.Equal(Verdict.Deny, Eval(command, policy: CommandPolicy.Empty));

    [Theory]
    [InlineData("sudo ls")]
    [InlineData("/usr/bin/sudo ls")]
    [InlineData("\\sudo ls")]
    [InlineData("env sudo ls")]
    [InlineData("FOO=1 sudo ls")]
    [InlineData("timeout 5 doas ls")]
    [InlineData("xargs sudo ls")]
    [InlineData("sh -c \"ls; sudo ls\"")]
    [InlineData("bash -c \"bash -c 'sudo ls'\"")]
    [InlineData("runas /user:admin cmd")]
    [InlineData("gsudo dir")]
    [InlineData("cmd /c runas /user:x y")]
    [InlineData("powershell -c \"Start-Process x -Verb RunAs\"")]
    [InlineData("powershell -c \"Start-Process x -Verb:RunAs\"")]
    [InlineData("powershell -c \"Start-Process x -RunAs y\"")]
    [InlineData("schtasks /create /tn x")]
    [InlineData("PSEXEC.EXE -s cmd")]
    public void Evaluate_PrivilegeEscalation_DeniesEvenWhenAllowlisted_LTP058(string command)
    {
        var policy = new CommandPolicy(allowed: ["*"]);
        Assert.Equal(Verdict.Deny, Eval(command, policy: policy));
    }

    [Fact]
    public void Evaluate_PrivilegeWordAsArgument_IsNotEscalation_LTP058() =>
        Assert.NotEqual(Verdict.Deny, Eval("grep sudo README"));

    [Fact]
    public void Evaluate_PrivilegeRefusal_GivesHostSetupGuidanceNotDenial_LTP058_LTP018()
    {
        var r = CommandEvaluator.Evaluate(["sudo", "x"], CommandPolicy.Empty, AgentRole.Developer, windows: false);
        Assert.Equal(Verdict.Deny, r.Verdict);
        Assert.False(r.IsDenial);
        Assert.Contains("per-user install", r.Reason, StringComparison.Ordinal);
        Assert.Contains("request_host_setup", r.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("git -c core.pager=x log")]
    [InlineData("git log -c core.pager=x")]
    [InlineData("git -C /tmp status")]
    [InlineData("git diff --ext-diff")]
    [InlineData("git diff --output=x")]
    [InlineData("git log --exec=x")]
    [InlineData("git push")]
    [InlineData("git config user.name x")]
    [InlineData("git branch -D main")]
    [InlineData("git --git-dir=x status")]
    [InlineData("GIT.EXE -c alias.x=!sh status")]
    [InlineData("env git -c core.pager=x log")]
    [InlineData("sh -c \"git -c alias.st=!rm status\"")]
    public void Evaluate_GitOutsideWhitelist_AsksHumanOnly_LTP056_MarketAuditQ7(string command)
    {
        var r = CommandEvaluator.Evaluate(CommandTokenizer.Tokenize(command).Value, CommandPolicy.Empty, AgentRole.Developer, windows: true);
        Assert.Equal(Verdict.NeedsApproval, r.Verdict);
        Assert.True(r.OnceOnly);
        Assert.Contains("LTP-056", r.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("git --no-pager log", AgentRole.Developer)]
    [InlineData("git branch --list", AgentRole.Developer)]
    [InlineData("git add src", AgentRole.Developer)]
    [InlineData("git status", AgentRole.Architect)]
    public void Evaluate_GitWhitelisted_IsNotDenied_LTP056(string command, AgentRole role) =>
        Assert.NotEqual(Verdict.Deny, Eval(command, role));

    [Fact]
    public void Evaluate_GitCommitAsArchitect_AsksHumanOnly_LTP056_MarketAuditQ7() =>
        Assert.True(CommandEvaluator.Evaluate(["git", "commit", "-m", "x"], CommandPolicy.Empty, AgentRole.Architect, windows: false).OnceOnly);

    [Theory]
    [InlineData("grep -r foo .")]
    [InlineData("grep -R foo .")]
    [InlineData("grep --dereference-recursive foo .")]
    [InlineData("grep -inz foo x")]
    [InlineData("rg --follow foo")]
    [InlineData("rg -L foo")]
    [InlineData("find -L . -name x")]
    [InlineData("find . -exec rm {} ;")]
    [InlineData("find . -fprint x")]
    [InlineData("findstr /s foo *")]
    public void Evaluate_SearchFlagOutsideWhitelist_AsksHumanOnly_LTP057_MarketAuditQ7(string command)
    {
        var r = CommandEvaluator.Evaluate(CommandTokenizer.Tokenize(command).Value, new CommandPolicy([command]), AgentRole.Developer, windows: false);
        Assert.Equal(Verdict.NeedsApproval, r.Verdict); // even with its own allow pattern
        Assert.True(r.OnceOnly);
    }

    [Theory]
    [InlineData("grep -in foo README")]
    [InlineData("grep --fixed-strings -- -r README")] // `--` ends option checking.
    [InlineData("rg -iS foo src")]
    [InlineData("find src -name *.cs -type f")]
    public void Evaluate_SearchFlagsInWhitelist_AreNotDenied_LTP057(string command) =>
        Assert.NotEqual(Verdict.Deny, Eval(command));

    [Theory]
    [InlineData("rm x")]
    [InlineData("grep foo README")] // the Architect has search_code.
    [InlineData("cat a;b")]
    [InlineData("python x.py")]
    public void Evaluate_ArchitectOutsideReadOnlySet_Denies_LTP055(string command) =>
        Assert.Equal(Verdict.Deny, Eval(command, AgentRole.Architect));

    [Theory]
    // LTP-054: the Architect names a program by path only for a read-only program in a system directory.
    [InlineData("/ws/ls")]
    [InlineData("/abs/workspace/bin/Debug/net10.0/git status")]
    [InlineData("/home/u/tools/cat README")]
    public void Evaluate_ArchitectProgramPathOutsideSystemDir_Denies_LTP054(string command) =>
        Assert.Equal(Verdict.Deny, Eval(command, AgentRole.Architect));

    [Theory]
    [InlineData("/bin/ls src")]
    [InlineData("/usr/bin/git status")]
    public void Evaluate_ArchitectProgramPathInSystemDir_IsNotDenied_LTP054(string command) =>
        Assert.NotEqual(Verdict.Deny, Eval(command, AgentRole.Architect));

    [Fact]
    public void Evaluate_Reviewer_DeniesEverything_LTP039() =>
        Assert.Equal(Verdict.Deny, Eval("git status", AgentRole.Reviewer));

    [Fact]
    public void Evaluate_Oversized_Denies_LTP067() =>
        Assert.Equal(Verdict.Deny, Eval("ls " + new string('a', CommandEvaluator.MaxCommandBytes)));

    [Theory]
    [InlineData("ls \"a\nb\"")]
    [InlineData("ls \"a\tb\"")]
    [InlineData("ls ~/x")]
    public void Evaluate_StructuralFailClosed_Denies_LTP069(string command) =>
        Assert.Equal(Verdict.Deny, Eval(command));

    [Theory]
    [InlineData("powershell -EncodedCommand ZQBjAGgAbwA=")]
    [InlineData("pwsh -enc ZQBjAGgAbwA=")]
    [InlineData("pwsh -enc:ZQBjAGgAbwA=")]
    [InlineData("pwsh -e ZQBjAGgAbwA=")]
    public void Evaluate_EncodedPowerShell_Denies_LTP069(string command) =>
        Assert.Equal(Verdict.Deny, Eval(command));

    [Fact]
    public void Evaluate_DenyBeatsAllow_LTP067()
    {
        var policy = new CommandPolicy(allowed: ["rm *"], denied: ["rm -rf *"]);
        Assert.Equal(Verdict.Deny, Eval("rm -rf x", policy: policy));
        Assert.Equal(Verdict.Allow, Eval("rm x", policy: policy));
    }

    [Fact]
    public void Evaluate_ShellCodeDeeperThanLimit_NeverAllows_LTP058()
    {
        var policy = new CommandPolicy(allowed: ["*"]);
        Assert.NotEqual(Verdict.Allow, Eval("sh -c \"sh -c 'sh -c ls'\"", policy: policy));
    }

    [Theory]
    [InlineData("cargo test*", "cargo test --all", true)]
    [InlineData("cargo test*", "cargo test", true)]
    [InlineData("cargo test", "cargo test --all", false)]
    [InlineData("a*c", "abbbc", true)]
    [InlineData("a*c", "abbbd", false)]
    [InlineData("Cargo*", "cargo", false)]
    public void IsMatch_Anchored_LTP071(string pattern, string text, bool expected) =>
        Assert.Equal(expected, GlobPattern.IsMatch(pattern, text));

    [Fact]
    public void NormalizeWhitespace_CollapsesRuns_LTP071() =>
        Assert.Equal("cargo test --all", GlobPattern.NormalizeWhitespace("  cargo \t test   --all "));
}
