using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Events;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-22j (gap5/BoardWhoIsWorking): who is working on the task right now. Each builder and reviewer session raises
/// <see cref="SessionStarted"/> (role, try, model, effort, skill names) just before it runs, and <see cref="SessionStep"/> as each
/// of its tool calls starts (a code, the proof line's index for the task's own proof). Nothing here is written to the state.
/// </summary>
internal sealed partial class TaskRun
{
    private void BuilderStarted(AttemptRecord attempt) =>
        parts.Events.Publish(new SessionStarted(state.SpecId, Doc.Id, SessionRole.Builder, attempt.Number, _o.Clock())
        {
            Tier = TierPolicy.ModelTier(attempt.Tier),
            Model = attempt.Model,
            ModelName = attempt.ModelName,
            Effort = attempt.Effort,
            Skills = [.. BuilderSkills.Select(s => s.Name)],
        });

    private void ReviewerStarted(Tier executorTier, int attempt) =>
        parts.Events.Publish(new SessionStarted(state.SpecId, Doc.Id, SessionRole.Reviewer, attempt, _o.Clock())
        {
            Model = parts.Reviewer.ModelFor(executorTier),
            ModelName = parts.Reviewer.ModelNameFor(executorTier),
            Effort = parts.Reviewer.EffortFor(executorTier),
            Skills = [.. ReviewerSkills.Select(s => s.Name)],
        });

    /// <summary>The session's tool calls as steps; the publisher is guarded, so a listener never breaks the session.</summary>
    private Action<LoopEvent> StepsOf(SessionRole role) => e =>
    {
        if (e is not LoopEvent.ToolStarted started)
            return;
        var (kind, proof) = SessionSteps.Classify(started.Tool, started.Command, Doc.Proof);
        parts.Events.Publish(new SessionStep(state.SpecId, Doc.Id, role, kind, _o.Clock()) { ProofIndex = proof });
    };
}
