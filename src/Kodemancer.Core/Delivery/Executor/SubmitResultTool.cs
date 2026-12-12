using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>
/// <c>submit_result</c> (RPL-004, RPL-062): the executor's structured final answer, validated and kept in a session
/// slot (the latest valid call wins). It changes nothing in the workspace. The session ends when the model then
/// replies without tool calls; the final check (RPL-020) reads the slot.
/// </summary>
public sealed class SubmitResultTool : ITool
{
    public const string ToolName = "submit_result";

    public string Name => ToolName;

    public bool IsReadOnly => true;

    /// <summary>The latest valid result of the session, or null.</summary>
    public ExecutorResult? Latest { get; private set; }

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Submit your result when the work is done, then reply with one short line and no tool calls. Calling it again replaces "
        + "the previous result. Use needs_scope when the task needs paths outside its scope that the brief does not allow, and question when only the human "
        + "can decide; both stop the task until the human answers.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["criteria","finding_responses","warnings","summary"],"properties":{
          "criteria":{"type":"array","description":"One entry per acceptance criterion.","items":{"type":"object","additionalProperties":false,
            "required":["id","status","evidence"],"properties":{
              "id":{"type":"integer","minimum":1,"description":"The criterion number."},
              "status":{"type":"string","enum":["met","partial","not_met"]},
              "evidence":{"type":"array","items":{"type":"string"},"description":"Per clause: `clause: file:line or test name`."}}}},
          "finding_responses":{"type":"array","description":"One entry per open finding.","items":{"type":"object","additionalProperties":false,
            "required":["id","response","evidence"],"properties":{
              "id":{"type":"string"},
              "response":{"type":"string","enum":["fixed","test_added","contested"]},
              "reason":{"type":"string","enum":["environment","out_of_scope","incorrect"],"description":"Only when contested."},
              "evidence":{"type":"string","description":"Where it was fixed or tested, or why it is contested."}}}},
          "warnings":{"type":"array","items":{"type":"string"},"description":"Assumptions you could not verify."},
          "summary":{"type":"string","description":"Short prose."},
          "needs_scope":{"type":"object","additionalProperties":false,"required":["paths","reason"],"properties":{
            "paths":{"type":"array","items":{"type":"string"}},"reason":{"type":"string"}}},
          "question":{"type":"object","additionalProperties":false,"required":["text"],"properties":{
            "text":{"type":"string"},"options":{"type":"array","items":{"type":"string"},"description":"The choices, the most careful first."}}}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var parsed = ExecutorResult.Parse(args);
        if (!parsed.TryGetValue(out var result))
        {
            return Task.FromResult(ToolOutput.Error("result not recorded:\n" + string.Join('\n', parsed.Error.Select(e => $"- {e.Code}: {e.Detail}"))));
        }
        Latest = result;
        return Task.FromResult(ToolOutput.Ok("result recorded. Reply with one short line and no tool calls to finish."));
    }
}
