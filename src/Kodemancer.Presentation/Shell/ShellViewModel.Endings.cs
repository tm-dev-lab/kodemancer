using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Finish;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22h: the end of a feature behind the shell (gap5): the Board's final-check panel (from the Final check pages' facts and
/// live progress), the Final report that opens by itself on an idle Board, the banner on every other page, and one Windows
/// notification when the window is not in front. A notification's click comes back through <see cref="ActivateNotice"/>.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>The ending banner and the report that opens by itself.</summary>
    public EndingsViewModel Endings { get; private set; } = null!;

    private string? _sceneEnding;

    private void SetUpEndings()
    {
        Endings = new EndingsViewModel(new EndingDeps(_services.Dispatcher, _services.Time, _services.Window, _services.Notices,
            (root, specId) => FinishReader.Read(root, specId, new RunCap(Caps.RunCapUsd(root), false)) is { IsSuccess: true } read ? read.Value : null))
        {
            Page = () => Page,
            Busy = () => IsModalOpen || NewFeature.IsOpen,
            Open = (page, specId) => OpenFinish(page, specId),
            Delivered = Board.MarkDelivered,
            Released = Board.ReleaseDelivered, // review F-03
            TitleOf = specId => Project?.Snapshot is { } s
                ? s.LastDelivered?.SpecId == specId ? s.LastDelivered.Title : NeedsYouSummary.FeatureTitle(s, specId) is var t && t != specId ? t : null
                : null,
        };
        Endings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(EndingsViewModel.Word))
                OnPropertyChanged(nameof(EndingWord));
        };
        _runs.Delivery += Endings.OnDelivery;
        Board.UseFinalPanel(Finish.BoardPanel);
        Finish.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(FinishViewModel.BoardPanel))
                Board.UseFinalPanel(Finish.BoardPanel);
        };
        _sceneEnding = _options.Ending;
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not nameof(Page))
                return;
            Endings.OnPage(Page); // review F-01: a gap's or a hold's banner kept back on the Board
            RaiseSceneEnding(onBoard: false);
        };
    }

    /// <summary>The harness's word for the banner (not shown): <c>ending:none</c>, <c>ending:delivered</c>…</summary>
    public string EndingWord => Endings.Word;

    /// <summary>A click on a Windows notification (or its button): the window is brought back by the app; this opens the page.</summary>
    public bool ActivateNotice(string? argument) => HasProject && Endings.Activate(argument);

    private void FollowEndings(ProjectView? project)
    {
        Endings.Follow(project?.Root);
        if (project is { Phase: ProjectPhase.Ready, Snapshot: not null } && Page == ShellPage.Board)
            RaiseSceneEnding(onBoard: true);
    }

    /// <summary>
    /// M3-22h scenes (<c>--ending</c>): the ending is raised once for the followed feature, on the Board (<c>@board</c>) once it
    /// shows the project, else the first time another page opens. Never without the switch (scene-only, <see cref="LaunchOptions"/>).
    /// </summary>
    private void RaiseSceneEnding(bool onBoard)
    {
        if (_sceneEnding is not { } scene || Project?.Snapshot is not { } snapshot || scene.EndsWith("@board", StringComparison.Ordinal) != onBoard
            || (!onBoard && Page == ShellPage.Board))
            return;
        var specId = snapshot.Active?.SpecId ?? snapshot.LastDelivered?.SpecId;
        if (specId is null)
            return;
        _sceneEnding = null;
        var ending = scene.Split('@')[0] switch
        {
            "delivered" => FeatureEnding.Delivered,
            "gap" => FeatureEnding.FixStarted,
            "held" => FeatureEnding.Held,
            _ => FeatureEnding.WaitsForYou,
        };
        _ = Endings.EndAsync(specId, ending);
    }
}
