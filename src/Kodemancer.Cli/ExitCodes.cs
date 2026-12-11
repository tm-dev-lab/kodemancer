using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Delivery.Runner;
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
    public const int NeedsYou = 11;

    /// <summary>
    /// M2-13: a delivery run's end. A host-setup wait keeps its own 10 and a budget wait its own 4 (as for <c>run</c>),
    /// decided by the wait's kind, not the last record's code (review F-01: a failed verify still waits for host setup);
    /// every other block or wait is 11. Completed is 0 even when the final verification failed or could not run (reported,
    /// nothing to answer; M3-13: the work is then held on its own branch and the base branch is not moved).
    /// </summary>
    public static int For(RunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.End switch
        {
            RunEnd.Completed => Done,
            RunEnd.NeedsYou when report.Wait == NeedsYouKind.HostSetup => HostSetupNeeded,
            RunEnd.NeedsYou when report.Wait == NeedsYouKind.Budget => Budget,
            RunEnd.NeedsYou when report.Code == "host_setup_needed" => HostSetupNeeded,
            RunEnd.NeedsYou when report.Code is RunnerCodes.TaskBudget or RunnerCodes.SpecBudget or ReviewCodes.ReviewBudget => Budget,
            RunEnd.NeedsYou or RunEnd.Blocked => NeedsYou,
            RunEnd.Stalled => Stalled,
            RunEnd.Cancelled => Cancelled,
            // M3-24 F-05: a pause stops the run at a safe point; running again does nothing until the project is resumed.
            RunEnd.Stopped when report.Code is RunnerCodes.PlanInvalid or RunnerCodes.NoRepository or RunnerCodes.AnotherFeatureActive or IntegrationCodes.BaseMissing
                or AutonomyCodes.Paused or AutonomyCodes.Withdrawn => Usage,
            _ => Internal,
        };
    }

    public const string Table =
        """
        Exit codes:
          0  done (final answer; eval: at least one scenario passed and none failed)
          1  unexpected internal error
          2  usage or config error (arguments, config file, missing or env: key, pricing_unknown, lab_unknown)
          3  step ceiling reached (steps_exhausted)
          4  budget cap reached (budget)
          5  provider failed or broke the protocol (provider_error, port_error); `catalog refresh` could not fetch
          6  cancelled (Ctrl+C)
          7  stopped by repeated permission denials (denials): a human decision is needed
          8  repeated or stalled (the loop guard stopped the agent)
          9  eval: a scenario failed, or none passed (all skipped for a missing capability)
         10  host setup needed (host_setup_needed): the agent asks you to run setup commands it cannot run
             (printed on stdout: what, why, commands, scope, verify command); run them, then run again
         11  needs you: a delivery task is blocked or waits for a human (`status` shows the options;
             answer with `unblock`, `accept` or `approve`, then `deliver` again)
        Delivery (`deliver`): 0 completed (a feature whose final check failed or could not run is completed
        but held: your branch is not moved and the command to bring the work in by hand is printed), 4 a budget cap parked a task, 8 stalled on a dependency, 10 host
        setup, 11 needs you, 2 not approved, invalid plan, another feature active (one at a time) or the project paused
        (project_paused), 1 a retryable stop (I/O, Git, lock): run again.
        Planning (`plan`): 0 planned and approved, 11 questions or approval needed, 4 budget, 6 cancelled, 2 refused
        before any model call (approved spec, restart_needs_request, restart_with_answer, repo_no_commits), 1 an I/O
        error (run again), 5 the planner stopped or could not be bound (planner_stopped,
        planner_unavailable).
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
