using CommunityToolkit.Mvvm.Input;

namespace Kodemancer.Presentation.Shell;

/// <summary>Which page is shown: the scene word the UI-test harness reads, the navigation, Alt+Left and leaving a page.</summary>
public sealed partial class ShellViewModel
{
    /// <summary>
    /// A stable word for what is on screen, read by the UI-test harness to know a scene has settled (e.g.
    /// <c>board:new-project</c>, <c>start:not-git</c>). Not shown and not read by Narrator.
    /// </summary>
    public string SceneState => CloseRunning.Word is { } closing ? "close:" + closing
        : IsRunIdentityOpen ? "identity:" + (RunIdentityForm.HasEmailError || RunIdentityForm.HasNameError ? "start-error" : "start") : Page switch
    {
        ShellPage.Start when Start.IsCreateGitOpen => Start.IdentityMissing ? "start:identity-missing"
            : Start.CommitPending ? "start:commit-pending" : "start:create-git",
        ShellPage.Start when Start.Failure is { } f => f.Code switch
        {
            ShellCodes.NotAGitRepository => "start:not-git",
            ShellCodes.InsideGitRepository => "start:inside-git",
            _ => "start:folder-not-found",
        },
        ShellPage.Start => Start.RecentLoaded ? "start" : "start:reading",
        ShellPage.Board when Board.ConsentScene is { } consent => "board:" + consent,
        ShellPage.Board when NewFeature.IsOpen => "board:new-feature",
        ShellPage.Board when Board.State is BoardHostState.NewProject or BoardHostState.Content && Intake.Word is { } intake => "board:" + intake,
        ShellPage.Board => Board.State switch
        {
            BoardHostState.Opening => Board.ShowSkeleton ? "board:loading" : "board:opening",
            BoardHostState.NewProject => "board:new-project",
            BoardHostState.Failed => "board:failed",
            _ when Board.ErrorCard is not null => "board:error",
            _ => Board.ShowNoFeature ? "board:no-feature" : "board:content",
        },
        ShellPage.Conversation when FixPlan.IsOpen => "conversation:fix-" + FixPlan.Scene, // M3-33
        ShellPage.Conversation => "conversation:" + Conversation.Scene,
        ShellPage.Settings => SettingsScene,
        ShellPage.NeedsYou => "needs-you:" + Waits.Word,
        ShellPage.HostSetup => "host-setup:" + (HostSetup?.Word ?? "none"), // M3-11
        ShellPage.Review => Review.SceneWord, // M3-12
        ShellPage.FinalCheck or ShellPage.Delivery or ShellPage.Report => FinishScene, // M3-13
        ShellPage.Profile => "profile:" + Profile.Word, // M3-23
        _ => Page.ToString().ToLowerInvariant(),
    };

    /// <summary>Whether a navigation item can be chosen: the project pages need an open project (S1 draws them disabled).</summary>
    public bool CanNavigate(ShellPage page) => page is ShellPage.Settings or ShellPage.Start || (HasProject && (page != ShellPage.HostSetup || HostSetup is not null));

    [RelayCommand]
    public void Navigate(ShellPage page)
    {
        if (!CanNavigate(page) || page == Page)
            return;
        SetPage(page, remember: true);
        if (page == ShellPage.Start)
            _ = Start.RefreshAsync();
    }

    /// <summary>Alt+Left (S11): the previous page.</summary>
    [RelayCommand]
    private void GoBack()
    {
        while (_history.Count > 0)
        {
            var previous = _history.Pop();
            if (CanNavigate(previous))
            {
                SetPage(previous, remember: false);
                return;
            }
        }
    }

    private void SetPage(ShellPage page, bool remember)
    {
        if (page != ShellPage.Board)
        {
            Board.CloseDialogs(); // the consent dialog belongs to the Board; leaving the page closes it unanswered
            NewFeature.Close();
        }
        if (page != ShellPage.Conversation)
            Conversation.Consent.Cancel();
        if (remember && page != Page)
            _history.Push(Page);
        Page = page;
        if (page == ShellPage.Board)
        {
            SyncPlanning(); // an AI service may have been set up in Settings
            _intake?.Refresh(); // M3-23: and the analysis offer follows it
        }
    }
}
