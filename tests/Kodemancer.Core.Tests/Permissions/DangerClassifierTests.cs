using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Permissions;

public sealed class DangerClassifierTests
{
    private static DangerKind Classify(string command, bool shellWrapper = false) =>
        DangerClassifier.Classify(CommandTokenizer.Tokenize(command).Value, shellWrapper).Kind;

    [Theory]
    [InlineData("git push origin main")]
    [InlineData("git remote add x y")]
    [InlineData("git config user.name x")]
    [InlineData("git clean -fdx")]
    [InlineData("git filter-branch")]
    [InlineData("git reset --hard HEAD")]
    [InlineData("git --work-tree=x status")]
    [InlineData("npm install -g typescript")]
    [InlineData("pip install --user x")]
    [InlineData("npm publish")]
    [InlineData("dotnet nuget push x.nupkg")]
    [InlineData("cargo install ripgrep")]
    [InlineData("go install x")]
    [InlineData("go env -w GOFLAGS=x")]
    [InlineData("npm config set x y")]
    [InlineData("cargo build -Z x")]
    [InlineData("cargo build --config x")]
    [InlineData("yarn login")]
    [InlineData("gradle app:publishToMaven")]
    [InlineData("dotnet tool install -g x")]
    [InlineData("winget install x")]
    [InlineData("reg add HKCU\\x")]
    [InlineData("setx PATH x")]
    [InlineData("netsh advfirewall reset")]
    [InlineData("echo sudo")] // privilege words anywhere.
    [InlineData("cat .git/config")] // LTP-082 protected folders.
    [InlineData("ls --dir=.kodemancer")]
    public void Classify_Exclusions_GoToHuman_LTP081(string command) =>
        Assert.Equal(DangerKind.Excluded, Classify(command));

    [Theory]
    [InlineData("sh -c ls")]
    [InlineData("python3 x.py")]
    [InlineData("cmd /c dir")]
    [InlineData("powershell -c Get-Date")]
    [InlineData("echo $HOME")]
    [InlineData("echo %USERPROFILE%")]
    [InlineData("echo `id`")]
    [InlineData("rm -rf .")] // LTP-082 root cover.
    [InlineData("rm -rf src/..")]
    [InlineData("rm -rf ./")]
    public void Classify_Doubts_GoToJudgeSeam_LTP083(string command) =>
        Assert.Equal(DangerKind.Doubt, Classify(command));

    [Fact]
    public void Classify_ShellWrapperPrepared_IsDoubt_LTP083() =>
        Assert.Equal(DangerKind.Doubt, Classify("npm test", shellWrapper: true));

    [Theory]
    [InlineData("dotnet build")]
    [InlineData("npm test")]
    [InlineData("git reset --soft HEAD~1")] // plain words are not exclusions.
    [InlineData("grep login src")]
    [InlineData("git log --oneline")]
    [InlineData("rm -rf build/out")]
    public void Classify_OrdinaryCommands_AreSafe_LTP081(string command) =>
        Assert.Equal(DangerKind.None, Classify(command));

    private static DangerKind ClassifyAt(string command, string? root, string cwd, bool windows = false) =>
        DangerClassifier.Classify(CommandTokenizer.Tokenize(command).Value, false, new CommandLocation(root, cwd, windows)).Kind;

    [Theory]
    // LTP-082/LTP-041: a protected folder reached through the working directory goes to the human.
    [InlineData("cp /abs/root/src/evil.json settings.json", "/abs/root", ".kodemancer", false)]
    [InlineData("cp /abs/root/src/evil.json settings.json", "/abs/root", ".git", false)]
    [InlineData("cp src/hook pre-commit", "/abs/root", ".GIT/hooks", false)]
    [InlineData("cat config", "/abs/root", "sub/.git", false)]
    [InlineData("cat config", "C:\\ws\\root", "KODEMA~1", true)] // 8.3 alias of .kodemancer.
    // Absolute paths are placed against the root.
    [InlineData("cat /abs/root/.git/config", "/abs/root", ".", false)]
    [InlineData("cp x /abs/root/sub/../.kodemancer/settings.json", "/abs/root", ".", false)]
    [InlineData("cat C:\\ws\\root\\GIT~1\\config", "C:\\ws\\root", ".", true)]
    [InlineData("cat GI4F2A~1\\config", "C:\\ws\\root", ".", true)] // hashed 8.3 form.
    [InlineData("tar -f.git x", "/abs/root", ".", false)] // a short option's attached value.
    [InlineData("cat ../.git/config", "/abs/root", "src", false)]
    // Market audit: editor tasks, git hooks, submodule URLs and CI workflows run code outside the agent.
    [InlineData("cp x .vscode/tasks.json", "/abs/root", ".", false)]
    [InlineData("cp x .HUSKY/pre-commit", "/abs/root", ".", false)]
    [InlineData("cp x .gitmodules", "/abs/root", ".", false)]
    [InlineData("cp x .github/workflows/ci.yml", "/abs/root", ".", false)]
    [InlineData("cp x ci.yml", "/abs/root", ".github/Workflows", false)]
    [InlineData("rm -rf .github", "/abs/root", ".", false)] // covers .github/workflows.
    [InlineData("cp x /abs/root/.github/workflows/ci.yml", "/abs/root", ".", false)]
    [InlineData("cp x VSCODE~1\\tasks.json", "C:\\ws\\root", ".", true)] // 8.3 alias of .vscode.
    [InlineData("cp x HUSKY~1\\pre-commit", "C:\\ws\\root", ".", true)]
    [InlineData("cp x GITHUB~1\\WORKFL~1\\ci.yml", "C:\\ws\\root", ".", true)]
    public void Classify_ProtectedPathViaCwdOrAbsolute_GoesToHuman_LTP082(string command, string root, string cwd, bool windows) =>
        Assert.Equal(DangerKind.Excluded, ClassifyAt(command, root, cwd, windows));

    [Theory]
    // LTP-082: the root or an ancestor, written relative or absolute, goes to the judge.
    [InlineData("rm -rf /abs/workspace/root", "/abs/workspace/root", ".", false)]
    [InlineData("rm -rf /abs/workspace/root/", "/abs/workspace/root", "src", false)]
    [InlineData("rm -rf /abs/workspace", "/abs/workspace/root", ".", false)]
    [InlineData("rm -rf /abs/workspace/root/src/..", "/abs/workspace/root", ".", false)]
    [InlineData("rm -rf C:\\ws\\root", "C:\\ws\\root", ".", true)]
    [InlineData("rm -rf c:/WS/Root", "C:\\ws\\root", ".", true)]
    [InlineData("rm -rf ..", "/abs/root", "src", false)]
    [InlineData("rm -rf ../..", "/abs/root", "src", false)]
    [InlineData("rm -rf /abs/elsewhere", "/abs/root", ".", false)] // cannot be placed inside the root.
    [InlineData("rm -rf /abs/root/src", null, ".", false)] // root unknown: any absolute path is a doubt.
    [InlineData("rm -rf \\ws\\root", "C:\\ws\\root", ".", true)]
    public void Classify_RootCoverOrUnplacedAbsolute_GoesToJudge_LTP082(string command, string? root, string cwd, bool windows) =>
        Assert.Equal(DangerKind.Doubt, ClassifyAt(command, root, cwd, windows));

    [Theory]
    [InlineData("rm -rf /abs/root/build/out", "/abs/root", ".", false)]
    [InlineData("rm -rf .", "/abs/root", "build", false)] // `.` here is build/, not the root.
    [InlineData("git log HEAD~1", "C:\\ws\\root", ".", true)] // not an 8.3 alias of a protected folder.
    [InlineData("cp x .github/ISSUE_TEMPLATE/bug.md", "/abs/root", ".", false)] // only workflows under .github.
    [InlineData("dotnet build /p:Configuration=Release", "C:\\ws\\root", ".", true)] // Windows option syntax.
    [InlineData("cat C:\\ws\\root\\src\\a.cs", "C:\\ws\\root", "src", true)]
    public void Classify_PlacedInsideRoot_IsSafe_LTP082(string command, string root, string cwd, bool windows) =>
        Assert.Equal(DangerKind.None, ClassifyAt(command, root, cwd, windows));
}
