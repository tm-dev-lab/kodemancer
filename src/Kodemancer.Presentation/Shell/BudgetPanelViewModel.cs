using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-10: the budget escalation (gap1/Escalations A; owner: only a higher limit or "Not now"). The money spent against the
/// limit with its bar, then the raise of M3-24 (<see cref="RaiseLimitViewModel"/>, one raise path in the app): a new-limit field
/// with +$5 and +$10 and the primary "Raise to $20.00 and continue", which saves the feature's yes again with the new limit and
/// continues the wait. Where a raise cannot take effect here (<see cref="AutonomyDisplay.RaiseFor"/>: the limit was set at open,
/// in Settings, or is the project's), the panel says where it is changed, in one sentence, and offers only "Not now". "Not now"
/// changes nothing: the feature stays stopped, nothing more is spent, the item stays in Needs you.
/// </summary>
public sealed partial class BudgetPanelViewModel : ObservableObject
{
    public BudgetPanelViewModel(WaitItem item, string root, RaiseLimitViewModel raise)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        ArgumentException.ThrowIfNullOrEmpty(root);
        Raise = raise ?? throw new ArgumentNullException(nameof(raise));
        var lane = item.Lane;
        var limit = NeedsYouList.Limit(lane);
        Title = NeedsYouText.StoppedByLimit(limit, list: false);
        Spent = ShellText.Usd(lane?.Spend.Usd ?? 0m);
        OfLimit = limit is null ? string.Empty : NeedsYouText.SpentOf + " " + limit;
        Fraction = lane?.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : null;
        NoPrice = NoPriceOf(lane);
        if (lane is not null && AutonomyDisplay.RaiseFor(lane) is { } figures)
        {
            CanRaise = true;
            Raise.Open(root, lane.SpecId, lane.Title, lane.Spend.Usd, figures, stopped: true, waitingTask: item.TaskId);
        }
        else
        {
            NoRaise = (lane is null ? null : AutonomyDisplay.NoRaiseReason(lane)) ?? AutonomyText.LimitSetInSettings;
        }
        Raise.Raised += () =>
        {
            Outcome = NeedsYouText.Answered;
            Answered?.Invoke(this);
        };
    }

    public WaitItem Item { get; }

    public string Key => Item.Key;

    /// <summary>"This feature was stopped by its $15.00 spending limit".</summary>
    public string Title { get; }

    public string Body { get; } = NeedsYouText.StoppedAtLimit;

    /// <summary>"$14.62" (tabular figures); M3-09: follows the live spend (<see cref="Follow"/>).</summary>
    [ObservableProperty]
    public partial string Spent { get; private set; }

    /// <summary>"spent of $15.00"; empty without a known limit.</summary>
    public string OfLimit { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFraction))]
    public partial double? Fraction { get; private set; }

    /// <summary>
    /// M3-09 (M3-27): one plain sentence per model with no price ("No price found for qwen3-coder on local; spend shows as
    /// $0"), under the amount: the spend shown here is never a silent $0. Empty when every model is priced.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoPrice))]
    public partial IReadOnlyList<string> NoPrice { get; private set; }

    public bool HasNoPrice => NoPrice.Count > 0;

    /// <summary>A limit is known, so the bar is drawn.</summary>
    public bool HasFraction => Fraction is not null;

    /// <summary>The shared raise (M3-24): the field, +$5, +$10, "Raise to $20.00 and continue", its errors.</summary>
    public RaiseLimitViewModel Raise { get; }

    public bool CanRaise { get; }

    /// <summary>Where the limit is changed when it cannot be raised here; empty when it can.</summary>
    public string NoRaise { get; } = string.Empty;

    public string NotNowNote { get; } = NeedsYouText.NotNowStays;

    [ObservableProperty]
    public partial bool DetailsOpen { get; set; }

    /// <summary>"Not now" was chosen: the panel says the feature stays stopped (nothing is written).</summary>
    [ObservableProperty]
    public partial bool Deferred { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResolved))]
    public partial string? Outcome { get; private set; }

    public bool IsResolved => Outcome is not null;

    /// <summary>Show details: the task, the engine's words and (M3-35 review F2) each model with no price, named.</summary>
    public IReadOnlyList<string> Details => Item.Item?.Facts is { } facts
        ? [NeedsYouText.TaskLine(facts.TaskTitle), .. facts.Detail is { Length: > 0 } d ? new[] { d } : [], Item.Item.Code,
            .. Item.Lane?.Unpriced.Select(SpendText.NoPrice) ?? []]
        : [];

    public event Action<BudgetPanelViewModel>? Answered;

    /// <summary>M3-09: the lane read again (a live spend read): the figures and the models with no price follow; the limit and the raise stay as opened.</summary>
    public void Follow(LaneView? lane)
    {
        if (lane is null)
            return;
        Spent = ShellText.Usd(lane.Spend.Usd);
        Fraction = lane.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : null;
        var noPrice = NoPriceOf(lane);
        if (!noPrice.SequenceEqual(NoPrice, StringComparer.Ordinal))
            NoPrice = noPrice;
    }

    private static List<string> NoPriceOf(LaneView? lane) => lane is null ? [] : SpendText.NoPricePlain(lane.Unpriced).ToList();

    [RelayCommand]
    private void NotNow() => Deferred = true;

    [RelayCommand]
    private void ToggleDetails() => DetailsOpen = !DetailsOpen;
}
