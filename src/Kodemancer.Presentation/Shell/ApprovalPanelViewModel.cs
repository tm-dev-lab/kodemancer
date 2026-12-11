using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Presentation.Shell;

/// <summary>Answers a command waiting in the hosted run's broker (the app's is <see cref="ProjectRuns.ResolveAsync"/>).</summary>
public delegate Task<ResolveResult> ResolveApproval(PendingApproval request, ApprovalDecision decision);

/// <summary>One part of a composite command line, behind Show details (gap1/ApprovalComposite's inset).</summary>
/// <param name="Number">"1", "2"… as drawn.</param>
/// <param name="Note">What the part does to the request: why it asks, and whether Always can be saved for it.</param>
public sealed record ApprovalPartRow(string Number, string Command, string Note, bool IsFragment);

/// <summary>
/// M3-10: the command approval panel (gap1/ApprovalComposite, main/Board): what waits in one plain sentence, the command itself
/// with Copy, one primary "Allow" (this time only), "Don't allow", and "More choices" holding the run grant ("for the rest of this
/// try": the broker's run grant lives as long as the executor session that asked, LTP-078) and Always (disabled with the broker's
/// reason as an inline note when not offered, LTP-072). A protected-file change offers only "Allow once" and "Don't allow"
/// (M1-20, market audit Q7). The parts of a composite line, the reason the gate gave and who asked are behind Show details. The
/// wait shows as "waiting 0:42" and never counts down (owner Q1). What the broker applied is said after the answer, never the
/// button that was pressed (an Always that cannot be saved is a run grant, LTP-079).
/// </summary>
public sealed partial class ApprovalPanelViewModel : ObservableObject
{
    private readonly ResolveApproval _resolve;
    private readonly IClipboard _clipboard;

    public ApprovalPanelViewModel(LiveApproval approval, string? taskTitle, ResolveApproval resolve, IClipboard clipboard, DateTimeOffset now)
    {
        Approval = approval ?? throw new ArgumentNullException(nameof(approval));
        _resolve = resolve ?? throw new ArgumentNullException(nameof(resolve));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        var request = approval.Request;
        IsFile = request.IsFileWrite;
        Title = IsFile ? NeedsYouText.ChangeProtectedFile : NeedsYouText.RunCommand;
        Parts = request.Parts.Select((p, i) => new ApprovalPartRow((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".",
            p.Command, NeedsYouText.PartNote(p.Reason, p.AlwaysAllowed, p.AlwaysDeniedReason), p.IsFragment)).ToList();
        Body = IsFile ? NeedsYouText.ProtectedAsksEveryTime : Parts.Count > 1 ? NeedsYouText.Composite(Parts.Count) : NeedsYouText.PausedUntilYouChoose;
        Command = request.Command;
        // Market audit Q7: a once-only request gets neither a run grant nor Always; the broker would apply them as once anyway.
        OffersMore = !IsFile && !request.OnceOnly;
        AlwaysEnabled = OffersMore && request.AlwaysAllowed;
        // M1-18b: Always on a composite line saves only its eligible parts; the note says so before the answer (review F-02).
        AlwaysNote = !AlwaysEnabled ? NeedsYouText.NotAlways(request.AlwaysDeniedReason)
            : request.Parts.Any(p => !p.AlwaysAllowed) ? NeedsYouText.AlwaysSomeParts : NeedsYouText.AlwaysBody;
        AllowText = IsFile || request.OnceOnly ? NeedsYouText.AllowOnce : NeedsYouText.Allow;
        Reason = request.Reason ?? string.Empty;
        AskedBy = taskTitle is { Length: > 0 } t ? NeedsYouText.AskedBy + " " + t : string.Empty;
        Tick(now);
    }

    public LiveApproval Approval { get; }

    public string Key => "cmd:" + Approval.Request.RequestId;

    public bool IsFile { get; }

    /// <summary>A command or a protected file (the icon).</summary>
    public WaitKind Kind => IsFile ? WaitKind.ProtectedFile : WaitKind.Command;

    public string Title { get; }

    public string Body { get; }

    /// <summary>The command as the AI wrote it, redacted by the broker (LTP-077); for a file, the tool and the path.</summary>
    public string Command { get; }

    public IReadOnlyList<ApprovalPartRow> Parts { get; }

    public bool HasParts => Parts.Count > 0;

    /// <summary>"More choices" is offered (no protected file, nothing once-only).</summary>
    public bool OffersMore { get; }

    public bool AlwaysEnabled { get; }

    /// <summary>
    /// "Saved to this project's allowed commands", "Only the parts that can be saved…" (a composite line with parts that cannot),
    /// or "Not offered: it runs scripts, which can change into anything".
    /// </summary>
    public string AlwaysNote { get; }

    /// <summary>"Allow", or "Allow once" where nothing more is offered.</summary>
    public string AllowText { get; }

    /// <summary>The gate's reason (redacted), behind Show details.</summary>
    public string Reason { get; }

    public bool HasReason => Reason.Length > 0;

    /// <summary>"Asked by the AI working on Stream large exports in pages of 1,000" (Show details).</summary>
    public string AskedBy { get; }

    /// <summary>"waiting 0:42".</summary>
    [ObservableProperty]
    public partial string Waited { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AllowCommand), nameof(DontAllowCommand), nameof(AllowForTryCommand), nameof(AlwaysAllowCommand))]
    public partial bool IsBusy { get; private set; }

    /// <summary>What the broker applied, once answered (Confirm); null while it waits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolved))]
    [NotifyCanExecuteChangedFor(nameof(AllowCommand), nameof(DontAllowCommand), nameof(AllowForTryCommand), nameof(AlwaysAllowCommand))]
    public partial string? Outcome { get; private set; }

    /// <summary>The answer allowed the command (the Confirm resolves to success; a denial stays neutral).</summary>
    [ObservableProperty]
    public partial bool Allowed { get; private set; }

    public bool IsResolved => Outcome is not null;

    [ObservableProperty]
    public partial bool DetailsOpen { get; set; }

    [ObservableProperty]
    public partial bool Copied { get; private set; }

    /// <summary>The answer could not be given (the seam threw); plain words in <see cref="ProblemText"/>, the code behind Show details.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemCode))]
    public partial PresentationError? Problem { get; private set; }

    [ObservableProperty]
    public partial string ProblemText { get; private set; } = string.Empty;

    /// <summary>"Code: resolve_failed" behind Show details; empty without a problem.</summary>
    public string ProblemCode => Problem is { } problem ? NeedsYouText.CodeLine(problem.Code) : string.Empty;

    /// <summary>An answer started: the list keeps this panel where it is until the answer settles (review F-01).</summary>
    public event Action<ApprovalPanelViewModel>? AnswerStarted;

    /// <summary>Raised once the broker answered (or the request was already gone).</summary>
    public event Action<ApprovalPanelViewModel>? Resolved;

    /// <summary>The answer failed before the broker answered; the panel stays answerable.</summary>
    public event Action<ApprovalPanelViewModel>? AnswerFailed;

    /// <summary>The wait time from <paramref name="now"/>; set only when its words change (no notification each second otherwise).</summary>
    public void Tick(DateTimeOffset now) => Waited = NeedsYouText.WaitedClock(now - Approval.Since);

    private bool CanAnswer() => !IsBusy && Outcome is null;

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private Task Allow() => AnswerAsync(ApprovalDecision.Once);

    [RelayCommand(CanExecute = nameof(CanAnswer))]
    private Task DontAllow() => AnswerAsync(ApprovalDecision.Deny);

    /// <summary>Offered only where the broker would apply it (never for a protected file or anything once-only).</summary>
    [RelayCommand(CanExecute = nameof(CanAllowForTry))]
    private Task AllowForTry() => AnswerAsync(ApprovalDecision.Run);

    private bool CanAllowForTry() => CanAnswer() && OffersMore;

    /// <summary>Disabled, with the broker's reason beside it, when Always is not offered.</summary>
    [RelayCommand(CanExecute = nameof(CanAlwaysAllow))]
    private Task AlwaysAllow() => AnswerAsync(ApprovalDecision.Always);

    private bool CanAlwaysAllow() => CanAnswer() && AlwaysEnabled;

    [RelayCommand]
    private void Copy()
    {
        _clipboard.SetText(Command);
        Copied = true;
    }

    [RelayCommand]
    private void ToggleDetails() => DetailsOpen = !DetailsOpen;

    private async Task AnswerAsync(ApprovalDecision decision)
    {
        if (!CanAnswer() || (decision == ApprovalDecision.Run && !OffersMore) || (decision == ApprovalDecision.Always && !AlwaysEnabled))
            return;
        IsBusy = true;
        Problem = null;
        ProblemText = string.Empty;
        AnswerStarted?.Invoke(this);
        ResolveResult result;
        try
        {
            result = await _resolve(Approval.Request, decision).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Review round 1: never swallowed: the words say it did not go through, the code and detail are behind Show details.
            IsBusy = false;
            Problem = new PresentationError(ResolveFailed, ex.GetType().Name + ": " + ex.Message);
            ProblemText = NeedsYouText.ApprovalFailed;
            AnswerFailed?.Invoke(this);
            return;
        }
        IsBusy = false;
        Allowed = result.Status == ResolveStatus.Resolved && result.Applied is not ApprovalDecision.Deny;
        Outcome = OutcomeText(result, decision);
        Resolved?.Invoke(this);
    }

    /// <summary>The code of an answer that threw before the broker answered.</summary>
    public const string ResolveFailed = "resolve_failed";

    /// <summary>
    /// The words for what the broker applied and saved (LTP-078/079, M1-18b), never the button pressed: an Always it could not
    /// save reads as the run grant or the once it became; an Always that saved some parts of a composite line says so.
    /// </summary>
    public static string OutcomeText(ResolveResult result, ApprovalDecision asked)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Status == ResolveStatus.NotPending)
            return NeedsYouText.NoLongerWaiting;
        var always = asked == ApprovalDecision.Always;
        return (result.Applied, result.Persisted) switch
        {
            (ApprovalDecision.Deny, _) => NeedsYouText.NotAllowed,
            (ApprovalDecision.Always, _) => NeedsYouText.AllowedAlways,
            (ApprovalDecision.Run, true) => NeedsYouText.PartsSavedForTry,
            (ApprovalDecision.Run, false) => always ? NeedsYouText.AlwaysNotSaved : NeedsYouText.AllowedForTry,
            (_, true) => NeedsYouText.PartsSavedOnce,
            _ => always ? NeedsYouText.AlwaysNotSavedOnce : NeedsYouText.AllowedOnce,
        };
    }
}
