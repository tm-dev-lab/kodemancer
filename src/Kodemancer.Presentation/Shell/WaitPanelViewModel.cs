using CommunityToolkit.Mvvm.ComponentModel;

namespace Kodemancer.Presentation.Shell;

/// <summary>One row of the Needs you list: the sentence, then the feature and the wait (gap1/NeedsYou).</summary>
public sealed partial class WaitRowViewModel(WaitItem item) : ObservableObject
{
    public WaitItem Item { get; private set; } = item ?? throw new ArgumentNullException(nameof(item));

    public string Key => Item.Key;

    public WaitKind Kind => Item.Kind;

    public string Title => Item.Title;

    public bool PausedHere => Item.PausedHere;

    /// <summary>"Export invoices as CSV · waiting 4 min" (the "work is paused here" mark is drawn before it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial string Meta { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name))]
    public partial bool IsSelected { get; set; }

    /// <summary>What Narrator reads for the row: "The AI wants to run a command, work is paused here, Export invoices as CSV, waiting 4 min".</summary>
    public string Name => string.Join(", ", new[] { Title, PausedHere ? NeedsYouText.WorkPausedHere : null, Meta.Replace(" · ", ", ", StringComparison.Ordinal) }.OfType<string>());

    /// <summary>The list item's name for Narrator (a ListViewItem reads its item's text).</summary>
    public override string ToString() => Name;

    internal void Update(WaitItem item, DateTimeOffset now)
    {
        Item = item;
        // M3-39 (frame 7): "ready, waits for you · Export invoices as CSV · waiting 6 min" (finished work, nothing paused).
        Meta = ShellText.Join(new[] { item.Kind == WaitKind.SameFile ? Finish.SameFileText.ReadyWaits : null, item.Feature.Length > 0 ? item.Feature : null, item.Since is { } since ? NeedsYouText.WaitedShort(now - since) : null }.OfType<string>());
    }
}

/// <summary>A line of the navigation's Needs-you card (gap1/NeedsYou): its icon by kind and "Run a command? · CSV export".</summary>
public sealed record NavLine(WaitKind Kind, string Text);

/// <summary>
/// M3-10: one place a waiting item's panel is drawn: under the Board's lane, or beside the Needs you list. It holds the panel of
/// one item, of the kind the item needs; the same panel object is shared by both places, so a note typed on the Board is the note
/// on the page. <see cref="Breadcrumb"/> is the page's "Export invoices as CSV › Stream large exports".
/// </summary>
public sealed partial class WaitPanelViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanel), nameof(Key), nameof(Breadcrumb))]
    public partial WaitItem? Item { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanel))]
    public partial ApprovalPanelViewModel? Approval { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanel))]
    public partial DecisionPanelViewModel? Decision { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPanel))]
    public partial BudgetPanelViewModel? Budget { get; private set; }

    public bool HasPanel => Approval is not null || Decision is not null || Budget is not null;

    /// <summary>The item's stable key; empty with nothing shown.</summary>
    public string Key => Item?.Key ?? string.Empty;

    /// <summary>"Export invoices as CSV › Stream large exports in pages of 1,000" (the page's panel).</summary>
    public string Breadcrumb => Item is not { } item ? string.Empty
        : item.Kind == WaitKind.SameFile ? item.Feature + " › " + Finish.SameFileText.DeliveryCrumb // M3-39 (frame 7)
        : item.Item?.Facts is { FixTaskId: null, TaskTitle: { } task } ? item.Feature + " › " + task : item.Feature; // a final fix has no title of its own

    /// <summary>The harness's word: the panel's kind (<c>command</c>, <c>stuck</c>, <c>budget</c>…) or empty.</summary>
    public string Word => Item is null ? string.Empty : Item.Kind.ToString().ToLowerInvariant();

    /// <summary>Shows <paramref name="panel"/> for <paramref name="item"/>; the same panel again changes nothing.</summary>
    internal void Show(WaitItem? item, object? panel)
    {
        if (ReferenceEquals(panel, (object?)Approval ?? (object?)Decision ?? Budget) && item?.Key == Item?.Key)
        {
            Item = item;
            return;
        }
        Item = item;
        Approval = panel as ApprovalPanelViewModel;
        Decision = panel as DecisionPanelViewModel;
        Budget = panel as BudgetPanelViewModel;
        OnPropertyChanged(nameof(Word));
    }
}
