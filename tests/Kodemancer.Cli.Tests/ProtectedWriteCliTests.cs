using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Cli.Tests;

/// <summary>M1-20: protected file writes in <c>run</c> ask on the console with only [o]/[d].</summary>
public class ProtectedWriteCliTests
{
    private static FakeToolCall Call(string name, object args) => new(null, name, JsonSerializer.Serialize(args));

    private static CliSandbox Box()
    {
        var box = new CliSandbox();
        box.WriteConfig(CliSandbox.AnthropicConfig);
        box.SetKey("claude", CliSandbox.FakeKey);
        return box;
    }

    private static FakeModelBackend WriteThenDone() => new([
        ScriptedTurn.FromToolCalls([Call("write_file", new { path = ".vscode/tasks.json", content = "{}" })]),
        ScriptedTurn.FromText("done"),
    ]);

    private static string Target(CliSandbox box) => Path.Combine(box.Repo, ".vscode", "tasks.json");

    [Fact]
    public async Task Run_ProtectedWriteWithoutATerminal_IsDeniedAtOnce_M1_20()
    {
        using var box = Box();
        var fake = WriteThenDone();

        var code = await CliApp.RunAsync(["run", "edit tasks", "--repo", box.Repo, "--mode", "full-auto"], box.Host(backend: () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("stdin is not interactive: denied", box.Err.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Target(box)));
        Assert.Contains(fake.Requests[1].Messages, m => m.Parts.OfType<ToolResultPart>().Any(p => p.IsError && p.Content.Contains("File change denied", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Run_ProtectedWriteApprovedOnce_WritesAndOffersOnlyOnceOrDeny_M1_20()
    {
        using var box = Box();
        var fake = WriteThenDone();
        var input = new ScriptedInput(true, "o");

        var code = await CliApp.RunAsync(["run", "edit tasks", "--repo", box.Repo, "--mode", "full-auto"], box.Host(input, () => fake), CancellationToken.None);

        Assert.Equal(0, code);
        var err = box.Err.ToString();
        Assert.Contains("? approve file change: write_file .vscode/tasks.json", err, StringComparison.Ordinal);
        Assert.Contains("asked because protected path: .vscode", err, StringComparison.Ordinal);
        Assert.Contains("[o] allow once  [d] deny", err, StringComparison.Ordinal);
        Assert.DoesNotContain("[r] allow for this run", err, StringComparison.Ordinal);
        Assert.Equal("{}", File.ReadAllText(Target(box)));
    }
}
