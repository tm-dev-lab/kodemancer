using System.ComponentModel;
using System.Diagnostics;
using Kodemancer.Hosting.Processes;

namespace Kodemancer.Hosting.Tests.Processes;

/// <summary>
/// M3-38: the name and email are written only by <see cref="GitIdentityWriter.SaveAsync"/> (the app's Save), each value one
/// argument. The real-git test uses a private HOME and GIT_CONFIG_GLOBAL in a temp folder: never the machine's global config.
/// </summary>
public sealed class GitIdentityWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("km-identity-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Recording(Func<IReadOnlyList<string>, ProcessOutcome?>? answer = null) : IProcessRunner
    {
        public List<(string Program, IReadOnlyList<string> Args)> Calls { get; } = [];

        public Task<ProcessOutcome?> RunAsync(string program, IReadOnlyList<string> args, string workingDirectory, CancellationToken ct)
        {
            Calls.Add((program, args));
            return Task.FromResult(answer is null ? new ProcessOutcome(0, string.Empty) : answer(args));
        }
    }

    [Fact]
    public async Task SaveAsync_Valid_WritesNameThenEmail_EachValueItsOwnArgument()
    {
        var runner = new Recording();

        var saved = await GitIdentityWriter.SaveAsync(runner, "  Ana \"Souza\"; rm -rf ", " ana@invoicer.app ", _dir);

        Assert.Equal("Ana \"Souza\"; rm -rf", saved.Value);
        Assert.Equal(3, runner.Calls.Count);
        Assert.All(runner.Calls, c => Assert.Equal("git", c.Program));
        Assert.Equal(["config", "--global", "--get", "user.name"], runner.Calls[0].Args);
        Assert.Equal(["config", "--global", "--", "user.name", "Ana \"Souza\"; rm -rf"], runner.Calls[1].Args);
        Assert.Equal(["config", "--global", "--", "user.email", "ana@invoicer.app"], runner.Calls[2].Args);
    }

    [Theory]
    [InlineData("", "ana@invoicer.app", GitIdentityWriter.NameInvalidCode)]
    [InlineData("Ana\nSouza", "ana@invoicer.app", GitIdentityWriter.NameInvalidCode)]
    [InlineData("Ana", "ana.invoicer.app", GitIdentityWriter.EmailInvalidCode)]
    [InlineData("Ana", "ana@invoicer", GitIdentityWriter.EmailInvalidCode)]
    [InlineData("Ana", "ana @invoicer.app", GitIdentityWriter.EmailInvalidCode)]
    public async Task SaveAsync_Invalid_RefusedBeforeGitRuns(string name, string email, string code)
    {
        var runner = new Recording();

        var saved = await GitIdentityWriter.SaveAsync(runner, name, email, _dir);

        Assert.Equal(code, saved.Error.Code);
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("ana.invoicer.app", IdentityProblem.EmailNoAt)]
    [InlineData("", IdentityProblem.EmailEmpty)]
    [InlineData("@invoicer.app", IdentityProblem.EmailInvalid)]
    [InlineData("ana@@invoicer.app", IdentityProblem.EmailInvalid)]
    [InlineData("ana@invoicer.app", IdentityProblem.None)]
    public void CheckEmail_Cases(string email, IdentityProblem expected) => Assert.Equal(expected, GitIdentityWriter.CheckEmail(email));

    [Fact]
    public async Task SaveAsync_GitFails_CodedAndStopsBeforeTheEmail()
    {
        var runner = new Recording(_ => new ProcessOutcome(255, "error: could not lock config file"));

        var saved = await GitIdentityWriter.SaveAsync(runner, "Ana", "ana@invoicer.app", _dir);

        Assert.Equal(GitIdentityWriter.SaveFailedCode, saved.Error.Code);
        Assert.Contains("could not lock", saved.Error.Message, StringComparison.Ordinal);
        Assert.Single(runner.Calls); // the read of the old name failed: nothing written
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveAsync_EmailFails_PutsTheOldNameBack(bool hadName)
    {
        var runner = new Recording(a => a switch
        {
            [_, _, "--get", _] => hadName ? new ProcessOutcome(0, "Old Name\n") : new ProcessOutcome(1, string.Empty),
            [.., "user.email", _] => new ProcessOutcome(255, "error: could not lock config file"),
            _ => new ProcessOutcome(0, string.Empty),
        });

        var saved = await GitIdentityWriter.SaveAsync(runner, "Ana", "ana@invoicer.app", _dir);

        Assert.Equal(GitIdentityWriter.SaveFailedCode, saved.Error.Code);
        Assert.Equal(hadName ? ["config", "--global", "--", "user.name", "Old Name"] : ["config", "--global", "--unset", "user.name"],
            runner.Calls[^1].Args);
    }

    [Fact]
    public async Task SaveAsync_EmailAndRestoreFail_PartlySaved()
    {
        var runner = new Recording(a => a switch
        {
            [_, _, "--get", _] => new ProcessOutcome(0, "Old Name\n"),
            [.., "user.name", "Ana"] => new ProcessOutcome(0, string.Empty),
            _ => new ProcessOutcome(255, "error: could not lock config file"),
        });

        var saved = await GitIdentityWriter.SaveAsync(runner, "Ana", "ana@invoicer.app", _dir);

        Assert.Equal(GitIdentityWriter.PartlySavedCode, saved.Error.Code);
        Assert.Equal(4, runner.Calls.Count);
    }

    [Fact]
    public void Check_TooLong_Refused()
    {
        var longText = new string('a', GitIdentityWriter.MaxLength + 1);
        Assert.Equal(IdentityProblem.NameTooLong, GitIdentityWriter.Check(longText, "ana@invoicer.app"));
        Assert.Equal(IdentityProblem.EmailTooLong, GitIdentityWriter.Check("Ana", longText + "@invoicer.app"));
        Assert.Equal(IdentityProblem.None, GitIdentityWriter.Check(new string('a', GitIdentityWriter.MaxLength), "ana@invoicer.app"));
    }

    /// <summary>Review F-03: values that look like Git options, quotes, comments and Unicode are stored exactly; outer spaces trimmed.</summary>
    [Theory]
    [InlineData("--unset", "ana@invoicer.app", "--unset", "ana@invoicer.app")]
    [InlineData("-n", "ana@invoicer.app", "-n", "ana@invoicer.app")]
    [InlineData("Ana \"Q\" ; # x", "ana@invoicer.app", "Ana \"Q\" ; # x", "ana@invoicer.app")]
    [InlineData("Zoë Ñúñez 李雷", "ana@invoicer.app", "Zoë Ñúñez 李雷", "ana@invoicer.app")]
    [InlineData("  Ana   Maria  Souza ", "-a@b.co", "Ana   Maria  Souza", "-a@b.co")]
    public async Task SaveAsync_RealGit_StoresValuesExactly(string name, string email, string storedName, string storedEmail)
    {
        if (!GitAvailable())
            return;
        var runner = PrivateGit(out var config);

        var saved = await GitIdentityWriter.SaveAsync(runner, name, email, _dir);

        Assert.True(saved.IsSuccess, saved.IsSuccess ? null : saved.Error.Message);
        var readName = await runner.RunAsync("git", ["config", "--global", "--get", "user.name"], _dir, CancellationToken.None);
        var readEmail = await runner.RunAsync("git", ["config", "--global", "--get", "user.email"], _dir, CancellationToken.None);
        Assert.Equal(storedName + "\n", readName!.Output);
        Assert.Equal(storedEmail + "\n", readEmail!.Output);
        // The bytes on disk are UTF-8 (Git's own format), not the decoded text alone.
        var bytes = File.ReadAllBytes(config);
        Assert.True(bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(storedName.Replace("\"", "\\\"", StringComparison.Ordinal))) >= 0,
            System.Text.Encoding.UTF8.GetString(bytes));
    }

    private SystemProcessRunner PrivateGit(out string config)
    {
        var home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;
        config = Path.Combine(home, "gitconfig");
        File.WriteAllText(config, string.Empty);
        var env = SystemProcessRunner.CurrentEnvironment();
        foreach (var key in env.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) || k == "EMAIL").ToList())
            env.Remove(key);
        env["GIT_CONFIG_GLOBAL"] = config;
        env["GIT_CONFIG_NOSYSTEM"] = "1";
        env["HOME"] = home;
        env["USERPROFILE"] = home;
        return new SystemProcessRunner(environment: env);
    }

    [Fact]
    public async Task SaveAsync_GitMissing_Coded()
    {
        var saved = await GitIdentityWriter.SaveAsync(new Recording(_ => null), "Ana", "ana@invoicer.app", _dir);

        Assert.Equal(GitIdentityWriter.GitNotFoundCode, saved.Error.Code);
    }

    [Fact]
    public async Task IsMissingAsync_ReadsOnly_EmptyEmailIsMissing_GitAbsentIsNot()
    {
        var empty = new Recording(a => new ProcessOutcome(a[^1] == "user.email" ? 1 : 0, a[^1] == "user.email" ? "" : "Ana\n"));
        Assert.True(await GitIdentityWriter.IsMissingAsync(empty, _dir));
        Assert.All(empty.Calls, c => Assert.Equal("--get", c.Args[1]));
        Assert.False(await GitIdentityWriter.IsMissingAsync(new Recording(_ => new ProcessOutcome(0, "x\n")), _dir));
        Assert.False(await GitIdentityWriter.IsMissingAsync(new Recording(_ => null), _dir));
    }

    [Fact]
    public async Task SaveAsync_RealGit_WritesThePrivateGlobalConfigOnly()
    {
        if (!GitAvailable())
            return;
        var home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;
        var config = Path.Combine(home, "gitconfig");
        File.WriteAllText(config, string.Empty);
        var env = SystemProcessRunner.CurrentEnvironment();
        foreach (var key in env.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) || k == "EMAIL").ToList())
            env.Remove(key);
        env["GIT_CONFIG_GLOBAL"] = config;
        env["GIT_CONFIG_NOSYSTEM"] = "1";
        env["HOME"] = home;
        env["USERPROFILE"] = home;
        var runner = new SystemProcessRunner(environment: env);

        var saved = await GitIdentityWriter.SaveAsync(runner, "Ana Souza", "ana@invoicer.app", _dir);

        Assert.True(saved.IsSuccess, saved.IsSuccess ? null : saved.Error.Message);
        var name = await runner.RunAsync("git", ["config", "--global", "--get", "user.name"], _dir, CancellationToken.None);
        var email = await runner.RunAsync("git", ["config", "--global", "--get", "user.email"], _dir, CancellationToken.None);
        Assert.Equal("Ana Souza", name!.Output.Trim());
        Assert.Equal("ana@invoicer.app", email!.Output.Trim());
        Assert.Contains("ana@invoicer.app", File.ReadAllText(config), StringComparison.Ordinal);
    }

    private static bool GitAvailable()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, UseShellExecute = false });
            p!.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
