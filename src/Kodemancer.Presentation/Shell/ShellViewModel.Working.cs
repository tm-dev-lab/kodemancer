using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22j scenes (<c>--working</c>): once the Board shows a project whose feature is running a task, the Board is told who works
/// on it, as a hosted run's events would. Scene-only (<see cref="LaunchOptions"/>): never a run, never a model.
/// </summary>
public sealed partial class ShellViewModel
{
    private bool _sceneWorkingDone;

    private void RaiseSceneWorking(ProjectView? project)
    {
        if (_sceneWorkingDone || _options.Working is not { } scene
            || project?.Snapshot?.Active is not { Running: { Kind: RunningKind.Running, TaskId: { } task } } lane)
            return;
        _sceneWorkingDone = true;
        foreach (var e in SceneWorking.Events(scene, lane.SpecId, task, lane.Running.Attempt, _services.Time.GetUtcNow()))
            Board.OnDelivery(e);
    }
}

/// <summary>M3-22j: the events of a <c>--working</c> scene (the mockups' Haiku 5.5 and Opus 5.5 are catalog examples).</summary>
public static class SceneWorking
{
    /// <param name="attempt">The card's try: the Board shows a session of that try only.</param>
    public static IReadOnlyList<DeliveryEvent> Events(string scene, string specId, string taskId, int attempt, DateTimeOffset now)
    {
        DateTimeOffset Ago(int seconds) => now.AddSeconds(-seconds);
        SessionStep Step(SessionRole role, StepKind kind, int ago, int? proof = null) => new(specId, taskId, role, kind, Ago(ago)) { ProofIndex = proof };
        return scene switch
        {
            "builder" =>
            [
                new SessionStarted(specId, taskId, SessionRole.Builder, attempt, Ago(192))
                {
                    Tier = Tier.Standard, Model = "claude-haiku-5-5", ModelName = "Haiku 5.5", Effort = Effort.High, Skills = ["TypeScript"],
                },
                Step(SessionRole.Builder, StepKind.Read, 120),
                Step(SessionRole.Builder, StepKind.Change, 60),
                Step(SessionRole.Builder, StepKind.RunProof, 6, 0),
            ],
            "reviewer" =>
            [
                new SessionStarted(specId, taskId, SessionRole.Reviewer, attempt, Ago(95))
                {
                    Model = "claude-opus-5-5", ModelName = "Opus 5.5", Effort = Effort.High,
                },
                Step(SessionRole.Reviewer, StepKind.ReadChanges, 70),
                Step(SessionRole.Reviewer, StepKind.Read, 12),
            ],
            _ => [new ProofEntryStarted(specId, taskId, 0, false)],
        };
    }
}
