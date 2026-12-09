using System.Runtime.CompilerServices;

namespace Kodemancer.Core.Models;

/// <summary>
/// The single backend interface every agent calls models through (PRV-001). Test fakes and
/// decorators implement it unchanged. Expected failures are returned, not thrown.
/// </summary>
public interface IModelBackend
{
    Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Streams deltas and ends with exactly one <see cref="StreamEvent.Completed"/> or
    /// <see cref="StreamEvent.Failed"/>. The final response MUST equal what
    /// <see cref="CompleteAsync"/> would return (PRV-001). The default emits no deltas.
    /// </summary>
    IAsyncEnumerable<StreamEvent> StreamAsync(ModelRequest request, CancellationToken cancellationToken) =>
        DefaultStream(this, request, cancellationToken);

    private static async IAsyncEnumerable<StreamEvent> DefaultStream(
        IModelBackend backend, ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var result = await backend.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        yield return result.IsSuccess ? new StreamEvent.Completed(result.Value) : new StreamEvent.Failed(result.Error);
    }
}

/// <summary>Events of a streamed model turn.</summary>
public abstract record StreamEvent
{
    private protected StreamEvent()
    {
    }

    public sealed record TextDelta(string Text) : StreamEvent;

    public sealed record ReasoningDelta(string Text) : StreamEvent;

    /// <summary>A fragment of the tool call at <paramref name="Index"/>; id and name may arrive late or never.</summary>
    public sealed record ToolCallDelta(int Index, string? Id, string? Name, string ArgumentsFragment) : StreamEvent;

    /// <summary>Usage reported mid-stream; recorded even if the stream is later cut (PRV-066).</summary>
    public sealed record UsageReported(Usage Usage) : StreamEvent;

    /// <summary>
    /// PRV-016, PRV-055: attempt <paramref name="Attempt"/> (2 or more) starts after an earlier attempt
    /// already emitted deltas; discard everything shown so far. Never counts as delivered output.
    /// </summary>
    public sealed record Retrying(int Attempt) : StreamEvent;

    public sealed record Completed(ModelResponse Response) : StreamEvent;

    public sealed record Failed(ProviderError Error) : StreamEvent;
}
