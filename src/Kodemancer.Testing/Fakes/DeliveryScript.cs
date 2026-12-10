using System.Text.Json;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Fakes;

/// <summary>
/// M2-14: the scripted executor and reviewer of the exit eval, answering from <see cref="FakeKey"/> only (correct after a
/// restart). Each task writes <c>&lt;task id lowercased&gt;.txt</c>: the executor reads it, writes it, submits and ends with one
/// line. <see cref="ProofFailsOnce"/> writes <see cref="Broken"/> content until the brief shows a proof failure;
/// <see cref="RejectedOnce"/> gets one HIGH finding at its first review. Everything else is approved with evidence on line 1.
/// </summary>
public sealed record DeliveryScript(string ProofFailsOnce, string RejectedOnce)
{
    /// <summary>The content the fixture's proof tool rejects.</summary>
    public const string Broken = "broken";

    public static string FileOf(string taskId) => (taskId ?? "").ToLowerInvariant() + ".txt";

    /// <summary>A fresh backend; nothing it answers depends on what it answered before.</summary>
    public FakeModelBackend Backend() => new((request, _) => Answer(request));

    public ScriptedTurn Answer(ModelRequest request)
    {
        var key = FakeKey.From(request);
        var brief = FakeKey.Brief(request);
        return key.Role switch
        {
            FakeRole.Executor => Execute(key, brief),
            FakeRole.Reviewer => Review(key, brief),
            _ => ScriptedTurn.FromError(new ProviderError.InvalidConfig("fake_unknown_role")),
        };
    }

    private ScriptedTurn Execute(FakeKey key, string brief)
    {
        var file = FileOf(key.TaskId);
        // Read first: after a kill the file is already on the branch, and write_file refuses an unread existing file.
        if (!key.Calls.Contains("read_file"))
            return Call("read_file", new { path = file });
        if (!key.Calls.Contains("write_file"))
        {
            var content = key.TaskId == ProofFailsOnce && key.Cycle == 1 ? Broken
                : key.Attempt > 1 ? $"{key.TaskId} done, findings fixed" : $"{key.TaskId} done";
            return Call("write_file", new { path = file, content = content + "\n" });
        }
        if (!key.Calls.Contains(SubmitResultTool.ToolName))
        {
            return Call(SubmitResultTool.ToolName, new
            {
                criteria = Enumerable.Range(1, FakeKey.CriteriaCount(brief)).Select(i => new { id = i, status = "met", evidence = new[] { file + ":1" } }),
                finding_responses = FakeKey.OpenFindings(brief).Select(id => new { id, response = "fixed", evidence = file + ":1" }),
                warnings = Array.Empty<string>(),
                summary = "Wrote " + file + ".",
            });
        }
        return ScriptedTurn.FromText("Done.");
    }

    private ScriptedTurn Review(FakeKey key, string brief)
    {
        var file = FileOf(key.TaskId);
        var reject = key.TaskId == RejectedOnce && key.Attempt == 1;
        var refs = new[] { new { path = file, start_line = 1, end_line = 1 } };
        object verdict = new
        {
            verdict = reject ? "CHANGES_REQUESTED" : "APPROVED",
            summary = reject ? "The first line is not final." : "Meets every criterion.",
            criteria = Enumerable.Range(1, FakeKey.CriteriaCount(brief)).Select(i => reject && i == 1
                ? (object)new { id = i, status = "not_met", evidence = new { text = "The first line is not final." } }
                : new { id = i, status = "met", evidence = new { text = "Written.", refs } }),
            findings = reject
                ? new object[]
                {
                    new
                    {
                        id = "F-01", severity = "HIGH", location = new { path = file, line = 1 }, description = "The first line is not final.",
                        failure_scenario = "read line 1 -> draft text", expected = "Final text.", recommendation = "Rewrite line 1.", confidence = "high",
                    },
                }
                : [],
            previous_findings = FakeKey.OpenFindings(brief).Select(id => new { id, status = "closed", note = "Fixed in " + file + "." }),
            weakens_checks = false,
            flaky_acknowledged = false,
        };
        return ScriptedTurn.FromText(JsonSerializer.Serialize(verdict));
    }

    private static ScriptedTurn Call(string tool, object args) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, tool, JsonSerializer.Serialize(args))]);
}
