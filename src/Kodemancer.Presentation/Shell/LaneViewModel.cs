using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>A card that changed column between two reads, for the view's motion (S10: "Card changes column", "Card reaches Delivered").</summary>
public sealed record CardMove(string Key, int From, int To)
{
    public bool ToDelivered => To == (int)BoardColumn.Delivered;
}

/// <summary>Which of the lane's figure groups a read really changed (F-01): the view fades and announces only those.</summary>
[Flags]
public enum LaneFigures
{
    None = 0,

    /// <summary>The progress row: "2 of 5 delivered" and the running line (its words or its tone).</summary>
    Progress = 1,

    /// <summary>
    /// The spend's limit changed, or a Guided feature crossed 80% of it: faded and announced. M3-09 review: crossing 80% is said
    /// once, by one region: an Autonomous feature's lane notice says it (M3-24, announced when it appears), so there the lane
    /// only fades; a Guided feature has no notice, so its spend text says it. The chip never announces the spend.
    /// </summary>
    Spend = 2,

    /// <summary>M3-09: only the amount or the bar moved (a model call): faded, never announced (not every cent is read out).</summary>
    SpendAmount = 4,
}

/// <summary>
/// One task's card. The instance lives as long as the task is on the lane: a reload replaces <see cref="Display"/>, never
/// the card, so the view keeps one element per task and a column change is a move it can animate (premium bar 2).
/// </summary>
public sealed partial class CardViewModel(CardDisplay display) : ObservableObject
{
    public string Key { get; } = display.Key;

    [ObservableProperty]
    public partial CardDisplay Display { get; set; } = display;

    /// <summary>
    /// M3-22j (gap5/BoardWhoIsWorking): who is working on the card now (the live block and its flyout); null when no one is. Kept
    /// apart from <see cref="Display"/>, so a step or a tick redraws the block only, never the card.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWorking))]
    public partial WorkingBlock? Working { get; private set; }

    public bool HasWorking => Working is not null;

    /// <summary>M3-22j: the "Building now" flyout is open (the Board's clock ticks once a second only then).</summary>
    [ObservableProperty]
    public partial bool WorkingOpen { get; set; }

    /// <summary>M3-22j: "Open the log" found no log folder yet; the flyout says so.</summary>
    [ObservableProperty]
    public partial bool LogMissing { get; set; }

    /// <summary>Told when <see cref="WorkingOpen"/> changes (the lane forwards it to the Board).</summary>
    internal Action? OpenChanged { get; init; }

    /// <summary>Shows <paramref name="block"/> when its words differ from what is drawn (a tick that changed nothing redraws nothing).</summary>
    public void ShowWorking(WorkingBlock? block)
    {
        if (block?.Signature == Working?.Signature)
            return;
        Working = block;
        if (block is null)
            LogMissing = false;
    }

    partial void OnWorkingOpenChanged(bool value) => OpenChanged?.Invoke();
}

/// <summary>
/// M3-06: the active feature's lane, updated in place from each read (the live feed, M3-04). Header words are replaced;
/// cards are matched by task id, so a card keeps its identity across reloads and <see cref="Moved"/> reports the ones that
/// changed column. Another feature (a new spec id) starts a fresh lane with no moves.
/// </summary>
public sealed partial class LaneViewModel : ObservableObject
{
    private static readonly LaneDisplay Empty = new(string.Empty, string.Empty, string.Empty, 0, null, RunningTone.None, string.Empty, null, null, false, []);

    /// <summary>The cards in spec order; the view places each by its <see cref="CardDisplay.Column"/>.</summary>
    public ObservableCollection<CardViewModel> Cards { get; } = [];

    [ObservableProperty]
    public partial LaneDisplay Display { get; private set; } = Empty;

    [ObservableProperty]
    public partial bool HasLane { get; private set; }

    /// <summary>M3-09: the lane's spend details are open (tokens per model, unreadable lines); closed for each new feature.</summary>
    [ObservableProperty]
    public partial bool SpendDetailsOpen { get; private set; }

    [RelayCommand]
    private void ToggleSpendDetails() => SpendDetailsOpen = !SpendDetailsOpen;

    /// <summary>M3-22j: a card's "Building now" flyout opened or closed.</summary>
    public event Action? WorkingOpenChanged;

    /// <summary>Raised after <see cref="Apply"/> when cards changed column (the same feature, read again).</summary>
    public event Action<IReadOnlyList<CardMove>>? Moved;

    /// <summary>
    /// Raised after <see cref="Apply"/> when the same feature, read again, shows other progress or spend figures; once per
    /// read, after <see cref="Display"/> holds the new words. Never for an unchanged read (a reload replaces
    /// <see cref="Display"/> every time), a first read, another feature or a cleared lane.
    /// </summary>
    public event Action<LaneFigures>? FiguresChanged;

    /// <summary>The figure groups that differ between two reads of a lane, by their shown words and bars only.</summary>
    public static LaneFigures Compare(LaneDisplay before, LaneDisplay after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var changed = LaneFigures.None;
        if (before.Progress != after.Progress || before.Running != after.Running || before.RunningTone != after.RunningTone)
            changed |= LaneFigures.Progress;
        if (before.Limit != after.Limit || (before.Warn != after.Warn && !after.Autonomous))
            changed |= LaneFigures.Spend;
        else if (before.Spent != after.Spent || before.SpendFraction != after.SpendFraction)
            changed |= LaneFigures.SpendAmount;
        return changed;
    }

    /// <summary>Shows a lane, or clears it (null: no active feature). Returns the moves it raised.</summary>
    public IReadOnlyList<CardMove> Apply(LaneDisplay? lane)
    {
        if (lane is null)
        {
            Cards.Clear();
            Display = Empty;
            HasLane = false;
            return [];
        }
        var sameFeature = HasLane && Display.SpecId == lane.SpecId;
        var figures = sameFeature ? Compare(Display, lane) : LaneFigures.None;
        if (!sameFeature)
        {
            Cards.Clear();
            SpendDetailsOpen = false;
        }
        // A task id twice in one read (a damaged state file) must not throw in this UI callback: the first one wins.
        var incoming = lane.Cards.DistinctBy(c => c.Key, StringComparer.Ordinal).ToList();
        var moves = new List<CardMove>();
        var existing = new Dictionary<string, CardViewModel>(StringComparer.Ordinal);
        foreach (var card in Cards)
            existing.TryAdd(card.Key, card);
        var keep = incoming.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        for (var i = Cards.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Cards[i].Key))
                Cards.RemoveAt(i);
        }
        for (var i = 0; i < incoming.Count; i++)
        {
            var next = incoming[i];
            if (existing.TryGetValue(next.Key, out var card))
            {
                if (card.Display.Column != next.Column)
                    moves.Add(new CardMove(next.Key, card.Display.Column, next.Column));
                card.Display = next;
                var at = Cards.IndexOf(card);
                if (at != i)
                    Cards.Move(at, i);
            }
            else
            {
                Cards.Insert(i, new CardViewModel(next) { OpenChanged = () => WorkingOpenChanged?.Invoke() });
            }
        }
        Display = lane;
        HasLane = true;
        if (moves.Count > 0)
            Moved?.Invoke(moves);
        if (figures != LaneFigures.None)
            FiguresChanged?.Invoke(figures);
        return moves;
    }

    /// <summary>
    /// The lane as one line for the UI-test harness's report (<c>T03:Testing,...</c>): it tells a reload apart from the read
    /// before it while the scene word stays <c>board:content</c>. Not shown and not read by Narrator.
    /// </summary>
    public string Digest => HasLane
        ? string.Join(',', Cards.Select(c => c.Key + ":" + ShellText.Columns[c.Display.Column]))
        : string.Empty;
}
