namespace Kodemancer.Core.Models;

/// <summary>Why the agent loop gave up (LTP-002). Each reason has a distinct stop code.</summary>
public abstract record ExhaustionReason
{
    private protected ExhaustionReason()
    {
    }

    public abstract string StopCode { get; }

    public sealed record Steps(int Count) : ExhaustionReason
    {
        public override string StopCode => "steps_exhausted";
    }

    public sealed record Repeated : ExhaustionReason
    {
        public override string StopCode => "repeated";
    }

    public sealed record Stalled : ExhaustionReason
    {
        public override string StopCode => "stalled";
    }

    public sealed record Denials : ExhaustionReason
    {
        public override string StopCode => "denials";
    }
}

/// <summary>The loop ends in exactly one of two ways (LTP-002).</summary>
public abstract record LoopOutcome
{
    private protected LoopOutcome()
    {
    }

    public abstract string StopCode { get; }

    /// <summary>A model response with no tool calls.</summary>
    public sealed record Final(string Text) : LoopOutcome
    {
        public override string StopCode => "final";
    }

    public sealed record Exhausted(ExhaustionReason Reason) : LoopOutcome
    {
        public override string StopCode => Reason.StopCode;
    }
}
