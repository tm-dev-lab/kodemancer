
namespace Kodemancer.Presentation.Shell;

/// <summary>M3-14: planning from the shell: New feature, Start planning, opening a feature or an idea in Conversation, one plan at a time.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>
    /// M3-14: one plan at a time. While a planner call or an approval runs, Start planning and "Plan this" are off with the
    /// reason, so a request is never dropped; without an AI service "Plan this" says so, as Start planning does.
    /// </summary>
    private void SyncPlanning()
    {
        var busy = Conversation.IsBusy || FixPlan.IsBusy; // M3-33: a fix being planned is a plan too
        NewFeature.PlannerBusy = busy;
        Board.SetPlanning(_services.Connections.Count() == 0, busy);
    }

    /// <summary>New feature (the Board's button, Ctrl+N, Conversation's empty state): the Board's flyout opens (gap2/NewFeature).</summary>
    private void OpenNewFeature()
    {
        if (Project is not { } project)
            return;
        LeaveFix();
        Navigate(ShellPage.Board);
        NewFeature.Open(project.Root, project.Snapshot?.Active is not null);
        SyncPlanning();
    }

    /// <summary>"Start planning": Conversation opens on the new feature and the planner starts on the request.</summary>
    private Task StartPlanningAsync(string root, string specId, string request)
    {
        // Start planning is off while a plan is worked on; a request that slips in still lands on its feature, kept with
        // "Planning stopped" and Continue planning (never dropped: the flyout has already handed it on).
        LeaveFix();
        Navigate(ShellPage.Conversation);
        return Conversation.StartNewAsync(root, specId, request);
    }

    /// <summary>In line's "Open": the feature's plan in Conversation.</summary>
    private void OpenFeature(string specId)
    {
        if (Project is not { } project)
            return;
        LeaveFix();
        Navigate(ShellPage.Conversation);
        _ = Conversation.OpenAsync(project.Root, specId);
    }

    /// <summary>An idea's "Plan this": Conversation opens on it and the planner starts with its title as the request.</summary>
    private void PlanIdea(string specId)
    {
        if (Project is not { } project || Conversation.IsBusy)
            return; // busy: not reached, "Plan this" is off with the reason
        LeaveFix();
        Navigate(ShellPage.Conversation);
        _ = Conversation.PlanIdeaAsync(project.Root, specId);
    }
}
