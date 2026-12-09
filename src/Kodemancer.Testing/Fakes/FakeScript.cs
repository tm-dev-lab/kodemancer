using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Fakes;

/// <summary>
/// Fluent builder of a turn script. <see cref="Build"/> returns a fresh backend each time, so one
/// script can drive many runs. Tool calls without an id get <c>fake-call-&lt;n&gt;</c> from the
/// backend when it plays them, so ids never repeat (LTP-009).
/// </summary>
public sealed class FakeScript
{
    /// <summary>Usage reported by turns that do not set their own.</summary>
    public static Usage DefaultUsage { get; } = new(100, 20, 0, 0, null);

    private readonly List<ScriptedTurn> _turns = [];

    public static FakeScript Create() => new();

    public IReadOnlyList<ScriptedTurn> Turns => _turns;

    public FakeScript Text(string text, Usage? usage = null) => Add(ScriptedTurn.FromText(text, usage));

    /// <summary>One tool call whose arguments object is serialized to JSON.</summary>
    public FakeScript ToolCall(string name, object arguments, Usage? usage = null) =>
        ToolCalls(usage, new FakeToolCall(null, name, JsonSerializer.Serialize(arguments)));

    public FakeScript ToolCalls(params FakeToolCall[] calls) => ToolCalls(null, calls);

    public FakeScript ToolCalls(Usage? usage, params FakeToolCall[] calls) => TextAndToolCalls(null, usage, calls);

    public FakeScript TextAndToolCalls(string text, params FakeToolCall[] calls) => TextAndToolCalls(text, null, calls);

    public FakeScript TextAndToolCalls(string? text, Usage? usage, params FakeToolCall[] calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        return Add(new ScriptedTurn.Respond(ScriptedTurn.BuildResponse(text, calls, usage)));
    }

    public FakeScript Error(ProviderError error) => Add(ScriptedTurn.FromError(error));

    public FakeScript StreamText(params string[] chunks) => Add(ScriptedTurn.FromTextChunks(chunks));

    public FakeScript Add(ScriptedTurn turn)
    {
        ArgumentNullException.ThrowIfNull(turn);
        _turns.Add(turn);
        return this;
    }

    public FakeModelBackend Build() => new(_turns);
}
