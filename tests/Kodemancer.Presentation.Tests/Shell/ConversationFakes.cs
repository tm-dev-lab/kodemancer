using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14: a planner that records its calls and answers as told; <see cref="Effect"/> stands in for what the real planner
/// writes to disk. <see cref="Hold"/> keeps a call running until it is released or stopped (the thinking state).
/// </summary>
internal sealed class FakePlanner : IPlanner
{
    public List<PlanCall> Calls { get; } = [];

    public List<string> Approved { get; } = [];

    public Func<PlanCall, PlanCallResult> Answer { get; set; } = _ => new PlanCallResult(PlannerEnd.Planned, "planned", null);

    public Action<PlanCall>? Effect { get; set; }

    public TaskCompletionSource? Hold { get; set; }

    public ApproveOutcome Approval { get; set; } = new(null);

    /// <summary>Thrown by the next calls (a bug in the planner's path): the page must recover.</summary>
    public Exception? Throw { get; set; }

    /// <summary>Keeps an approval running until it is released (the approving state).</summary>
    public TaskCompletionSource? ApproveHold { get; set; }

    /// <summary>Thrown by approvals.</summary>
    public Exception? ApproveThrow { get; set; }

    public async Task<PlanCallResult> RunAsync(PlanCall request, CancellationToken ct)
    {
        Calls.Add(request);
        if (Hold is { } hold)
            await hold.Task.WaitAsync(ct);
        if (Throw is { } thrown)
            throw thrown;
        Effect?.Invoke(request);
        return Answer(request);
    }

    public async Task<ApproveOutcome> ApproveAsync(string root, string specId)
    {
        Approved.Add(specId);
        if (ApproveHold is { } hold)
            await hold.Task;
        if (ApproveThrow is { } thrown)
            throw thrown;
        return Approval;
    }
}

/// <summary>The Conversation view model on the fakes, with the page actions counted.</summary>
internal sealed class ConversationRig
{
    public ConversationRig(int connections = 1, Func<string, decimal?>? settingsCap = null)
    {
        Connections = new FakeConnections(connections);
        ViewModel = new ConversationViewModel(Planner, Connections, Launcher, new InlineDispatcher(),
            new ConversationActions(() => BoardOpened++, () => SettingsOpened++, () => NewFeatureOpened++),
            new AutonomyConsentViewModel(Runner, Time))
        {
            SettingsCapFor = settingsCap ?? (_ => null),
        };
    }

    public FakePlanner Planner { get; } = new();

    public FakeConnections Connections { get; }

    public FakeLauncher Launcher { get; } = new();

    public RecordingRunner Runner { get; } = new();

    public Kodemancer.Testing.Fakes.ManualTimeProvider Time { get; } = new(ShellHarness.Now);

    public ConversationViewModel ViewModel { get; }

    public int BoardOpened { get; private set; }

    public int SettingsOpened { get; private set; }

    public int NewFeatureOpened { get; private set; }
}
