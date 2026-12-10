using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-14, gap2/NewFeature: the Board's New feature flyout. One question ("What should it do, and why?"), one primary, "Start
/// planning" (Ctrl+Enter), which opens Conversation on the new feature; "Save as idea" is the quiet way out. An idea has a
/// one-line title (M3-08), so the text is saved on one line. Without an AI service planning waits and the idea is offered.
/// While another plan is being worked on, Start planning is off with the reason, and the text stays: a request is cleared only
/// once it has its new spec id and is handed on (<c>startPlanning(root, specId, request)</c>).
/// </summary>
public sealed partial class NewFeatureViewModel(IModelConnections connections, TimeProvider time, Func<string, string, string, Task> startPlanning,
    Action ideaSaved) : ObservableObject
{
    private readonly IModelConnections _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));
    private readonly Func<string, string, string, Task> _startPlanning = startPlanning ?? throw new ArgumentNullException(nameof(startPlanning));
    private readonly Action _ideaSaved = ideaSaved ?? throw new ArgumentNullException(nameof(ideaSaved));
    private string? _root;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartPlanningCommand), nameof(SaveAsIdeaCommand))]
    public partial string Text { get; set; } = string.Empty;

    /// <summary>A feature is being built: "It waits in line. The feature being built now keeps going." shows.</summary>
    [ObservableProperty]
    public partial bool SomethingRuns { get; private set; }

    /// <summary>No AI service yet: Start planning is off with the reason beside it; Save as idea still works.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartPlanningCommand))]
    [NotifyPropertyChangedFor(nameof(ShowBusy))]
    public partial bool NeedsService { get; private set; }

    /// <summary>
    /// Another plan is being worked on (a planner call or an approval; set by the shell): Start planning is off with
    /// <see cref="ConversationText.NewFeatureBusy"/> beside it, and the text is kept.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartPlanningCommand))]
    [NotifyPropertyChangedFor(nameof(ShowBusy))]
    public partial bool PlannerBusy { get; set; }

    /// <summary>The busy line shows only when it is the reason (no AI service is the reason that wins).</summary>
    public bool ShowBusy => PlannerBusy && !NeedsService;

    /// <summary>The coded error of a failed save or start (no frame: one plain line and the code).</summary>
    [ObservableProperty]
    public partial PresentationError? Problem { get; private set; }

    /// <summary>The plain line above <see cref="Problem"/>'s code: "It could not be saved." or "Planning could not start."</summary>
    [ObservableProperty]
    public partial string ProblemText { get; private set; } = string.Empty;

    public void Open(string root, bool somethingRuns)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        _root = root;
        SomethingRuns = somethingRuns;
        NeedsService = _connections.Count() == 0;
        Problem = null;
        IsOpen = true;
    }

    /// <summary>Esc, a click outside, or the project closed: the flyout closes; the text stays for the next open.</summary>
    public void Close() => IsOpen = false;

    private bool HasText() => Text.Trim().Length > 0;

    private bool CanStart() => HasText() && !NeedsService && !PlannerBusy;

    /// <summary>The new feature's id is taken first: if the folder cannot be read the flyout stays open with the text and the code.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartPlanning()
    {
        if (!CanStart() || _root is not { } root)
            return Task.CompletedTask;
        string specId;
        try
        {
            specId = IdeaService.NextId(new DeliveryPaths(root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(ConversationText.NotStarted, new PresentationError(Core.Delivery.DeliveryCodes.IoError, ex.Message));
            return Task.CompletedTask;
        }
        var request = Text.Trim();
        Text = string.Empty;
        Problem = null;
        IsOpen = false;
        return _startPlanning(root, specId, request);
    }

    private void Fail(string text, PresentationError problem) => (ProblemText, Problem) = (text, problem);

    [RelayCommand(CanExecute = nameof(HasText))]
    private void SaveAsIdea()
    {
        if (!HasText() || _root is not { } root)
            return;
        var title = string.Join(' ', Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var created = IdeaService.Create(new DeliveryPaths(root), title, _time);
        if (!created.IsSuccess)
        {
            Fail(ConversationText.NotSaved, new PresentationError(created.Error.Code, created.Error.Detail));
            return;
        }
        Text = string.Empty;
        IsOpen = false;
        _ideaSaved();
    }
}
