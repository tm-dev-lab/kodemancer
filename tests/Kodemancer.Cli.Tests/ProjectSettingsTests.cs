using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Cli.Tests;

/// <summary>Per-project command settings: where they live (never the repo), and invalid settings vs. <c>--mode</c>.</summary>
public partial class ProjectSettingsTests
{
    private static FakeToolCall Call(string name, object args) => new(null, name, JsonSerializer.Serialize(args));

    private static CliSandbox Box()
    {
        var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.Env["KM_TEST_ANTHROPIC"] = CliSandbox.FakeKey;
        return box;
    }

    private static FakeModelBackend CommandThenDone() => new([
        ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
        ScriptedTurn.FromText("done"),
    ]);

    private static ToolResultPart CommandResult(FakeModelBackend fake) =>
        fake.Requests[1].Messages[^1].Parts.OfType<ToolResultPart>().Single();

    private static string[] Run(CliSandbox box, params string[] extra) => ["run", "t", "--repo", box.Repo, .. extra];

    [Fact]
    public async Task Run_FullAutoWithValidSettings_RunsWithoutAsking()
    {
        using var box = Box();
        var fake = CommandThenDone();

        var code = await CliApp.RunAsync(Run(box, "--mode", "full-auto"), box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.DoesNotContain("approval needed", box.Err.ToString(), StringComparison.Ordinal);
        Assert.False(CommandResult(fake).IsError, CommandResult(fake).Content);
    }

    [Fact]
    public async Task Run_InvalidProjectSettingsWithFullAuto_StillAsksAndDenies_LTP080()
    {
        using var box = Box();
        var file = RunCommand.PolicyFile(box.Host(), Path.GetFullPath(box.Repo));
        Assert.NotNull(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ not json");
        var fake = CommandThenDone();

        var code = await CliApp.RunAsync(Run(box, "--mode", "full-auto"), box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("stdin is not interactive: denied", box.Err.ToString(), StringComparison.Ordinal);
        Assert.True(CommandResult(fake).IsError, CommandResult(fake).Content);
    }

    [Fact]
    public async Task Run_InvalidProjectSettingsWithFullAuto_PromptsInATerminal_LTP080()
    {
        using var box = Box();
        var file = RunCommand.PolicyFile(box.Host(), Path.GetFullPath(box.Repo));
        Directory.CreateDirectory(Path.GetDirectoryName(file!)!);
        File.WriteAllText(file!, """{ "mode": "yolo" }""");
        var fake = CommandThenDone();
        var input = new TypedInput();

        await CliApp.RunAsync(Run(box, "--mode", "full-auto"), box.Host(input, () => fake, approvalTimeout: TimeSpan.FromMilliseconds(300)), CancellationToken.None);

        Assert.Equal(1, input.Reads);
        Assert.Contains("? approve command: dotnet --version", box.Err.ToString(), StringComparison.Ordinal);
        Assert.True(CommandResult(fake).IsError);
    }

    [Fact]
    public void ModeOverrideStore_InvalidSettings_KeepsTheAskFallback_LTP080()
    {
        var invalid = new FixedStore(new PolicyLoad(CommandPolicy.Empty with { Mode = PermissionMode.Ask }, "invalid"));
        var valid = new FixedStore(new PolicyLoad(CommandPolicy.Empty));

        Assert.Equal(PermissionMode.Ask, new ModeOverrideStore(invalid, PermissionMode.FullAuto).Load().Policy.Mode);
        Assert.Equal(PermissionMode.FullAuto, new ModeOverrideStore(valid, PermissionMode.FullAuto).Load().Policy.Mode);
    }

    [Fact]
    public async Task Run_AlwaysAnswer_IsSavedUnderTheConfigDirAndNeverInTheRepo_LTP079()
    {
        using var box = Box();
        var fake = CommandThenDone();
        var input = new TypedInput { OnPrompt = (_, type) => type("a") };

        var code = await CliApp.RunAsync(Run(box), box.Host(input, () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("(saved)", box.Err.ToString(), StringComparison.Ordinal);
        var projects = Path.Combine(box.Home, ".config", "kodemancer", "projects");
        var saved = Assert.Single(Directory.GetFiles(projects));
        Assert.Matches(SettingsName(), Path.GetFileName(saved));
        Assert.Contains("dotnet --version", File.ReadAllText(saved), StringComparison.Ordinal);
        Assert.All(Directory.EnumerateFiles(box.Repo, "*", SearchOption.AllDirectories), f =>
        {
            Assert.DoesNotContain("commands.json", Path.GetFileName(f), StringComparison.Ordinal);
            Assert.DoesNotContain("dotnet --version", File.ReadAllText(f), StringComparison.Ordinal);
        });
    }

    [GeneratedRegex("^[0-9a-f]{16}\\.commands\\.json$")]
    private static partial Regex SettingsName();

    private sealed class FixedStore(PolicyLoad load) : IPolicyStore
    {
        public PolicyLoad Load() => load;

        public bool TryAddAllowed(string pattern) => false;
    }
}
