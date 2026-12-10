using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Cli.Tests;

/// <summary>End-to-end <c>run</c> with the fake provider injected: no network, no real key.</summary>
public class RunCommandTests
{
    private static FakeToolCall Call(string name, object args) => new(null, name, JsonSerializer.Serialize(args));

    private static CliSandbox Box()
    {
        var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);
        return box;
    }

    private static string[] Run(CliSandbox box, string task, params string[] extra) => ["run", task, "--repo", box.Repo, .. extra];

    [Fact]
    public async Task Run_FakeModelWritesAFile_ExitsZeroPrintsTheAnswerAndLogsEveryStep()
    {
        using var box = Box();
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("write_file", new { path = "hello.txt", content = "hi " + CliSandbox.FakeKey })], new Usage(100, 20, 0, 0, null)),
            ScriptedTurn.FromText("Wrote hello.txt.", new Usage(150, 10, 0, 0, null)),
        ]);

        var code = await CliApp.RunAsync(Run(box, "write hello; key " + CliSandbox.FakeKey), box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal("Wrote hello.txt.", box.Out.ToString().Trim());
        Assert.True(File.Exists(Path.Combine(box.Repo, "hello.txt")));
        Assert.Equal("claude-sonnet-4-5", fake.Requests[0].Model);
        var err = box.Err.ToString();
        Assert.Contains("[step 1] write_file", err, StringComparison.Ordinal);
        var logPath = err.Split('\n').Single(l => l.StartsWith("session log: ", StringComparison.Ordinal))["session log: ".Length..].Trim();
        Assert.StartsWith(Path.Combine(box.Home, ".local", "share", "kodemancer", "sessions"), logPath, StringComparison.Ordinal);
        var lines = File.ReadAllLines(logPath);
        var types = lines.Select(l => JsonDocument.Parse(l).RootElement.GetProperty("type").GetString()).ToList();
        Assert.Equal("run_start", types[0]);
        Assert.Equal("outcome", types[^1]);
        Assert.Contains("tool_call", types);
        Assert.Contains("tool_result", types);
        Assert.Contains("usage", types);
        Assert.Contains("model_response", types);
        var outcome = JsonDocument.Parse(lines[^1]).RootElement;
        Assert.Equal("final", outcome.GetProperty("stop").GetString());
        Assert.Equal(0, outcome.GetProperty("exit_code").GetInt32());
        // Secrets are redacted everywhere: log, stderr, stdout.
        Assert.DoesNotContain(CliSandbox.FakeKey, File.ReadAllText(logPath), StringComparison.Ordinal);
        Assert.DoesNotContain(CliSandbox.FakeKey, err, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, File.ReadAllText(logPath), StringComparison.Ordinal);
    }

    private static FakeModelBackend CommandThenDone() => new([
        ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
        ScriptedTurn.FromText("done"),
    ]);

    [Fact]
    public async Task Run_CommandNeedsApprovalWithoutATerminal_IsDeniedWithAClearMessage()
    {
        using var box = Box();
        var fake = CommandThenDone();

        var code = await CliApp.RunAsync(Run(box, "check dotnet"), box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("stdin is not interactive: denied", box.Err.ToString(), StringComparison.Ordinal);
        Assert.Contains(fake.Requests[1].Messages, m => m.Parts.OfType<ToolResultPart>().Any(p => p.IsError && p.Content.Contains("denied", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Run_InteractiveAllowOnce_RunsTheCommand()
    {
        using var box = Box();
        var fake = CommandThenDone();
        var input = new ScriptedInput(true, "o");

        var code = await CliApp.RunAsync(Run(box, "check dotnet"), box.Host(input, () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(1, input.Reads);
        Assert.Contains("? approve command: dotnet --version", box.Err.ToString(), StringComparison.Ordinal);
        Assert.Contains(fake.Requests[1].Messages, m => m.Parts.OfType<ToolResultPart>().Any(p => !p.IsError));
    }

    [Fact]
    public async Task Run_ProofCommands_RunWithoutAPromptAndAreNamedInThePrompt_LTP074()
    {
        // BLUEPRINT principle 9: --proof is repeatable; each exact command runs without approval.
        using var box = Box();
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --version" })]),
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --list-sdks" })]),
            ScriptedTurn.FromToolCalls([Call("run_command", new { command = "dotnet --info" })]),
            ScriptedTurn.FromText("done"),
        ]);
        var input = new ScriptedInput(true);

        var code = await CliApp.RunAsync(Run(box, "check dotnet", "--proof", "dotnet --version", "--proof", "dotnet --list-sdks"),
            box.Host(input, () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(1, input.Reads); // only the third command asked (and got no answer: deny)
        Assert.Contains("Prove the change with: `dotnet --version`, `dotnet --list-sdks`", fake.Requests[0].Messages[0].Parts.OfType<TextPart>().Single().Text, StringComparison.Ordinal);
        string Result(int r) => fake.Requests[r].Messages[^1].Parts.OfType<ToolResultPart>().Single().Content;
        Assert.DoesNotContain("denied", Result(1), StringComparison.Ordinal);
        Assert.DoesNotContain("denied", Result(2), StringComparison.Ordinal);
        Assert.Contains("denied", Result(3), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_InteractiveNoAnswer_IsDeny()
    {
        using var box = Box();
        var fake = CommandThenDone();

        var code = await CliApp.RunAsync(Run(box, "check dotnet"), box.Host(new ScriptedInput(true), () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains(fake.Requests[1].Messages, m => m.Parts.OfType<ToolResultPart>().Any(p => p.IsError));
    }

    [Theory]
    [InlineData("o", ApprovalDecision.Once)]
    [InlineData("R", ApprovalDecision.Run)]
    [InlineData("always", ApprovalDecision.Always)]
    [InlineData("d", ApprovalDecision.Deny)]
    [InlineData("", ApprovalDecision.Deny)]
    [InlineData(null, ApprovalDecision.Deny)]
    [InlineData("maybe", ApprovalDecision.Deny)]
    public void Decide_MapsAnswers(string? line, ApprovalDecision expected) => Assert.Equal(expected, ConsoleApprover.Decide(line, alwaysAllowed: true));

    [Fact]
    public void Decide_AlwaysWhenNotOffered_IsDeny() => Assert.Equal(ApprovalDecision.Deny, ConsoleApprover.Decide("a", alwaysAllowed: false));

    [Fact]
    public async Task Run_CancelledToken_ExitsSix()
    {
        using var box = Box();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var code = await CliApp.RunAsync(Run(box, "t"), box.Host(backend: () => CommandThenDone()), cts.Token);

        Assert.Equal(ExitCodes.Cancelled, code);
    }

    [Fact]
    public async Task Run_ProviderFailure_ExitsFive()
    {
        using var box = Box();
        var fake = new FakeModelBackend([ScriptedTurn.FromError(new ProviderError.HttpStatus(401))]);

        Assert.Equal(ExitCodes.ProviderFailed, await CliApp.RunAsync(Run(box, "t"), box.Host(backend: () => fake), CancellationToken.None));
    }

    [Fact]
    public async Task Run_MissingKey_ExitsTwoNamingTheConnectionAndKeySet_M119()
    {
        using var box = Box();
        box.Keys.Delete("Kodemancer/claude");

        var code = await CliApp.RunAsync(Run(box, "t"), box.Host(backend: () => CommandThenDone()), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("missing key: no key stored for connection claude; run `kodemancer key set claude`", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_CostCapWithoutPrices_IsPricingUnknown()
    {
        using var box = new CliSandbox();
        box.WriteConfig("""
            {"connections":[{"id":"local","protocol":"chat","baseUrl":"http://localhost:11434/v1","lab":"qwen","keyRef":"none"}],
             "tiers":{"standard":{"connection":"local","model":"not-in-catalog"}}}
            """);

        var code = await CliApp.RunAsync(Run(box, "t", "--max-usd", "1"), box.Host(backend: () => CommandThenDone()), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("pricing_unknown", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_CostCapOnUnverifiedPrices_Warns()
    {
        using var box = Box();

        var code = await CliApp.RunAsync(Run(box, "t", "--max-usd", "5"), box.Host(backend: () => new FakeModelBackend([ScriptedTurn.FromText("ok")])), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("--max-usd uses catalog prices that are unverified", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_ConfigInsideTheRepo_ExitsTwo()
    {
        using var box = Box();
        var inRepo = box.WriteConfig(CliSandbox.AnthropicConfig, Path.Combine(box.Repo, "km.json"));

        var code = await CliApp.RunAsync(Run(box, "t", "--config", inRepo), box.Host(backend: () => CommandThenDone()), CancellationToken.None);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("inside the target repository", box.Err.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Format_RedactsStringsAndKeepsTheShape()
    {
        var line = SessionLog.Format("tool_call", [("args", "token=" + CliSandbox.FakeKey), ("step", 2), ("names", new[] { CliSandbox.FakeKey })], DateTimeOffset.UnixEpoch);

        var root = JsonDocument.Parse(line).RootElement;
        Assert.Equal("tool_call", root.GetProperty("type").GetString());
        Assert.Equal(2, root.GetProperty("step").GetInt32());
        Assert.DoesNotContain(CliSandbox.FakeKey, line, StringComparison.Ordinal);
        Assert.StartsWith("1970-01-01", root.GetProperty("ts").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_KeyWithoutAKnownShape_IsRedactedByExactMatch_LTP077()
    {
        using var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        var key = "plain" + Guid.NewGuid().ToString("N"); // no provider prefix: only the exact-match registry catches it
        box.SetKey("claude", key);
        var fake = new FakeModelBackend([
            ScriptedTurn.FromToolCalls([Call("write_file", new { path = "k.txt", content = key })]),
            ScriptedTurn.FromText("done"),
        ]);

        var code = await CliApp.RunAsync(Run(box, "echo " + key), box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        var err = box.Err.ToString();
        var logPath = err.Split('\n').Single(l => l.StartsWith("session log: ", StringComparison.Ordinal))["session log: ".Length..].Trim();
        Assert.DoesNotContain(key, File.ReadAllText(logPath), StringComparison.Ordinal);
        Assert.DoesNotContain(key, err, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Mask, File.ReadAllText(logPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Register_ShortValues_AreIgnored()
    {
        SecretRedactor.Register("abc");

        Assert.Equal("abc def", SecretRedactor.Redact("abc def"));
    }

    [Fact]
    public void SessionLogCreate_OnUnix_FileIsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows keeps the per-user folder's default ACL
        }
        using var box = new CliSandbox();
        using var log = SessionLog.Create(Path.Combine(box.Root, "sessions"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(log.Path!));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.Combine(box.Root, "sessions")));
    }
}
