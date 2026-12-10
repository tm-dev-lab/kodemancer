using Kodemancer.Core.Models;

namespace Kodemancer.Cli;

/// <summary>Process exit codes, one per stop reason (README and <c>--help</c> carry the same table).</summary>
public static class ExitCodes
{
    public const int Done = 0;
    public const int Internal = 1;
    public const int Usage = 2;
    public const int StepsExhausted = 3;
    public const int Budget = 4;
    public const int ProviderFailed = 5;
    public const int Cancelled = 6;
    public const int PermissionNeeded = 7;
    public const int Stalled = 8;
    public const int EvalFailed = 9;
    public const int HostSetupNeeded = 10;

    public const string Table =
        """
        Exit codes:
          0  done (final answer; eval: at least one scenario passed and none failed)
          1  unexpected internal error
          2  usage or config error (arguments, config file, missing or env: key, pricing_unknown, lab_unknown)
          3  step ceiling reached (steps_exhausted)
          4  budget cap reached (budget)
          5  provider failed or broke the protocol (provider_error, port_error)
          6  cancelled (Ctrl+C)
          7  stopped by repeated permission denials (denials): a human decision is needed
          8  repeated or stalled (the loop guard stopped the agent)
          9  eval: a scenario failed, or none passed (all skipped for a missing capability)
         10  host setup needed (host_setup_needed): the agent asks you to run setup commands it cannot run
             (printed on stdout: what, why, commands, scope, verify command); run them, then run again
        """;

    public static int For(LoopOutcome outcome) => outcome switch
    {
        LoopOutcome.Final => Done,
        LoopOutcome.Exhausted { Reason: ExhaustionReason.Steps } => StepsExhausted,
        LoopOutcome.Exhausted { Reason: ExhaustionReason.Denials } => PermissionNeeded,
        LoopOutcome.Exhausted => Stalled,
        LoopOutcome.BudgetExceeded => Budget,
        LoopOutcome.ProviderFailed or LoopOutcome.ProtocolViolation => ProviderFailed,
        LoopOutcome.Cancelled => Cancelled,
        LoopOutcome.HostSetupNeeded => HostSetupNeeded,
        _ => Internal,
    };
}
