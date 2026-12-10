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

/// <summary>Which per-run budget cap stopped the loop (BLUEPRINT 4.1 escalation).</summary>
public enum BudgetLimitKind
{
    Tokens,
    Cost,
}

/// <summary>
/// How the loop ended. LTP-002: a session that runs to its end is <see cref="Final"/> or
/// <see cref="Exhausted"/>. The other outcomes are interruptions, each with its own stop code:
/// a user Stop (LTP-006), a budget escalation (BLUEPRINT 4.1), a provider failure the loop could not
/// recover from, and a protocol violation such as a duplicate tool-call id (LTP-009).
/// </summary>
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

    /// <summary>The user stopped the session (LTP-006). Never counted as a denial or an exhaustion.</summary>
    public sealed record Cancelled : LoopOutcome
    {
        public override string StopCode => "cancelled";
    }

    /// <summary>The per-run budget cap was reached or the next call would pass it: an escalation to the human.</summary>
    public sealed record BudgetExceeded(BudgetLimitKind Kind) : LoopOutcome
    {
        public override string StopCode => "budget";
    }

    /// <summary>A provider failure the loop could not recover from (after the LTP-011/LTP-038 retries).</summary>
    public sealed record ProviderFailed(ProviderError Error) : LoopOutcome
    {
        public override string StopCode => "provider_error";
    }

    /// <summary>
    /// The agent called <c>request_host_setup</c> (Decision Log Q2): the run ends so the user can perform the
    /// request. Not a denial and not an exhaustion; the flow (M2) verifies and resumes.
    /// </summary>
    public sealed record HostSetupNeeded(HostSetupRequest Request) : LoopOutcome
    {
        public override string StopCode => "host_setup_needed";
    }

    /// <summary>The provider broke the protocol, e.g. a duplicate tool-call id (LTP-009), before any tool ran.</summary>
    public sealed record ProtocolViolation(string Code) : LoopOutcome
    {
        public override string StopCode => "port_error";
    }
}
