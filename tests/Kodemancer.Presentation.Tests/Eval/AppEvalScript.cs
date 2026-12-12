using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Eval;

/// <summary>
/// M3-18: every model of the app exit eval, keyed only on the request and on the world the eval keeps (so it answers the same
/// after a kill, M2-14). The planner asks two questions once, then writes the 5-task plan of the CLI exit eval
/// (<c>evals/delivery/exit-5</c>, its proofs one gate-safe program). The executor and the reviewer are the CLI exit eval's
/// <see cref="DeliveryScript"/> (T4 rejected once), except that T2's first session asks to run a command the allowlist does not
/// hold, and T3 asks for a host setup until the eval has "installed" the tool (<see cref="Installed"/>). Every turn reports a
/// sizeable usage, so the spend shown is cents, not a rounded $0.00.
/// </summary>
internal sealed partial class AppEvalScript(string specId, Func<bool> installed)
{
    public const string Command = "make seed-database";
    public const string RejectedTask = "T4";
    public const string CommandTask = "T2";
    public const string SetupTask = "T3";
    public const string Request = "Five notes, one file each.\nT4 is reviewed twice.";
    public const string AnswerNote = "Keep the notes short.";

    /// <summary>A usage the bundled catalog prices at a few cents per call on every model of the sandbox's config.</summary>
    public static readonly Usage Usage = new(20_000, 1_000, 0, 0, null);

    private static readonly DeliveryScript Delivery = new("", RejectedTask);

    /// <summary>The spec id the New feature flyout gives the planned feature.</summary>
    public string SpecId { get; } = specId;

    /// <summary>Whether the person has done the host setup T3 asks for (the tool it needs is there).</summary>
    public bool Installed => installed();

    /// <summary>The planner's second call (after the answers) saw the chosen option and the note.</summary>
    public bool AnswersReachedThePlanner { get; private set; }

    public ScriptedTurn Answer(ModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var turn = IsPlanner(request) ? Plan(request) : Deliver(request);
        return turn is ScriptedTurn.Respond r ? r with { Response = r.Response with { Usage = Usage } } : turn;
    }

    private static bool IsPlanner(ModelRequest request) =>
        request.Messages.FirstOrDefault(m => m.Role == MessageRole.System)?.Text == PlannerPrompt.Full;

    private ScriptedTurn Plan(ModelRequest request)
    {
        var calls = request.Messages.Where(m => m.Role == MessageRole.Assistant).SelectMany(m => m.ToolCalls).Select(c => c.Name).ToList();
        if (request.Tools.Any(t => t.Name == AskQuestionsTool.ToolName))
            return calls.Contains(AskQuestionsTool.ToolName) ? ScriptedTurn.FromText("Two questions first.") : Call(AskQuestionsTool.ToolName, new { questions = Questions });
        if (calls.Contains(WritePlanTool.ToolName))
            return ScriptedTurn.FromText("The plan is written.");
        var opening = FakeKey.Brief(request);
        AnswersReachedThePlanner = opening.Contains(AnswerNote, StringComparison.Ordinal);
        return Call(WritePlanTool.ToolName, Planned(SpecId));
    }

    private ScriptedTurn Deliver(ModelRequest request)
    {
        var key = FakeKey.From(request);
        if (key.Role == FakeRole.Executor && key.TaskId == CommandTask && !key.Calls.Contains("run_command"))
            return Call("run_command", new { command = Command });
        if (key.Role == FakeRole.Executor && key.TaskId == SetupTask && !Installed)
        {
            return Call("request_host_setup", new
            {
                what = "the notes tool",
                why = "t3.txt is checked with it",
                origin = "the task's proof",
                commands = SetupCommands,
                scope = "user",
                verify_command = "git --version", // the proof runner looks the program up first: one every machine with Git has
            });
        }
        return Delivery.Answer(request);
    }

    private static readonly string[] SetupCommands = ["winget install notes-tool"];

    private static readonly object[] Questions =
    [
        new
        {
            id = "Q1", text = "Where do the notes go?", recommended = "a", why = "The repository root is simplest.",
            options = new[] { new { id = "a", text = "The repository root" }, new { id = "b", text = "A notes folder" } },
        },
        new
        {
            id = "Q2", text = "How long is a note?", recommended = "a", why = "One line is enough for the eval.",
            options = new[] { new { id = "a", text = "One line" }, new { id = "b", text = "A paragraph" } },
        },
    ];

    /// <summary>The CLI exit eval's plan under <paramref name="specId"/>, each proof a program every machine with Git has.</summary>
    public static object Planned(string specId)
    {
        var source = FixtureRepo.SourcePath("evals/delivery/exit-5");
        string Text(string file) => ProofLine().Replace(File.ReadAllText(Path.Combine(source, file)).ReplaceLineEndings("\n"), "  - \"git --version\"");
        var spec = Text("spec.md").Replace("id: EXIT5", $"id: \"{specId}\"", StringComparison.Ordinal)
            .Replace("title: Exit eval, five tasks", "title: Five notes", StringComparison.Ordinal);
        return new { spec, tasks = Enumerable.Range(1, 5).Select(i => Text($"tasks/T{i}.md")).ToArray(), try_it = TryIt };
    }

    /// <summary>M3-22i: the plan's "How to try it" (nothing to run: five notes files).</summary>
    public static readonly object TryIt = new { kind = "none", summary = "Nothing to run: five notes files.", area = "the notes", why_nothing = "The notes are files to read." };

    private static ScriptedTurn Call(string tool, object args) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, tool, JsonSerializer.Serialize(args))]);

    [GeneratedRegex(@"^  - ""\{tool:check\}[^\n]*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ProofLine();
}
