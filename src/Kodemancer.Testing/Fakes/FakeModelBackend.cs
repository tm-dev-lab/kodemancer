using System.Runtime.CompilerServices;
using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Fakes;

/// <summary>
/// Scripted <see cref="IModelBackend"/> for tests and offline runs. Plays a fixed list of turns or
/// asks a responder for each turn, and records every request it receives. Never calls a real model.
/// When a fixed script runs out it returns <see cref="Exhausted"/>. Tool calls without an id get
/// <c>fake-call-&lt;n&gt;</c> when played: <c>n</c> only grows per backend and skips ids already used by
/// explicit calls or the request history, so ids never repeat (LTP-009).
/// </summary>
public sealed class FakeModelBackend : IModelBackend
{
    /// <summary>Error returned when a fixed script has no turn left.</summary>
    public static ProviderError Exhausted { get; } = new ProviderError.InvalidConfig("fake_script_exhausted");

    private readonly ScriptedTurn[]? _turns;
    private readonly Func<ModelRequest, int, ScriptedTurn>? _responder;
    private readonly List<ModelRequest> _requests = [];
    private readonly HashSet<string> _usedIds = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private long _idCounter;

    public FakeModelBackend(IEnumerable<ScriptedTurn> turns)
    {
        ArgumentNullException.ThrowIfNull(turns);
        _turns = turns.ToArray();
    }

    /// <summary>The responder gets the request and the zero-based turn index, e.g. to react to tool results.</summary>
    public FakeModelBackend(Func<ModelRequest, int, ScriptedTurn> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        _responder = responder;
    }

    /// <summary>Snapshot of every request received, in order.</summary>
    public IReadOnlyList<ModelRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    public int TurnsPlayed => Requests.Count;

    public Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Result<ModelResponse, ProviderError> result = Next(request) switch
        {
            ScriptedTurn.Respond r => r.Response,
            ScriptedTurn.Streamed s => s.Response,
            ScriptedTurn.Fail f => Result.Fail<ModelResponse, ProviderError>(f.Error),
            _ => Result.Fail<ModelResponse, ProviderError>(Exhausted),
        };
        return Task.FromResult(result);
    }

    public async IAsyncEnumerable<StreamEvent> StreamAsync(
        ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (Next(request))
        {
            case ScriptedTurn.Streamed s:
                foreach (var delta in s.Deltas)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Yield();
                    yield return delta;
                }
                yield return new StreamEvent.Completed(s.Response);
                break;
            case ScriptedTurn.Respond r:
                yield return new StreamEvent.Completed(r.Response);
                break;
            case ScriptedTurn.Fail f:
                yield return new StreamEvent.Failed(f.Error);
                break;
            default:
                yield return new StreamEvent.Failed(Exhausted);
                break;
        }
    }

    private ScriptedTurn? Next(ModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        int index;
        lock (_gate)
        {
            index = _requests.Count;
            _requests.Add(request);
        }
        var turn = _responder is not null ? _responder(request, index)
            : index < _turns!.Length ? _turns[index] : null;
        return turn switch
        {
            ScriptedTurn.Respond r => r with { Response = AssignMissingIds(r.Response, request) },
            ScriptedTurn.Streamed s => s with { Response = AssignMissingIds(s.Response, request) },
            _ => turn,
        };
    }

    /// <summary>Fills empty tool-call ids with fresh, never-repeated synthetic ids (LTP-009).</summary>
    private ModelResponse AssignMissingIds(ModelResponse response, ModelRequest request)
    {
        var calls = response.Message.ToolCalls;
        if (calls.Count == 0)
        {
            return response;
        }
        lock (_gate)
        {
            _usedIds.UnionWith(request.Messages.SelectMany(m => m.ToolCalls).Concat(calls)
                .Select(c => c.Id).Where(id => !ToolCallIds.IsMissing(id)));
            if (!calls.Any(c => ToolCallIds.IsMissing(c.Id)))
            {
                return response;
            }
            var parts = response.Message.Parts
                .Select(p => p is ToolCallPart c && ToolCallIds.IsMissing(c.Id) ? c with { Id = NextId() } : p)
                .ToList();
            return response with { Message = response.Message with { Parts = parts } };
        }
    }

    private string NextId()
    {
        while (true)
        {
            _idCounter++;
            var id = FormattableString.Invariant($"fake-call-{_idCounter}");
            if (_usedIds.Add(id))
            {
                return id;
            }
        }
    }
}
