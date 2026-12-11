using Kodemancer.Presentation.Fix;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-33: the x:Bind functions of the fix conversation (gap3/HeldPlanFix 3). Visibility and plain reads only.</summary>
public static partial class Ui
{
    public static Visibility FixLoading(FixState state) => Show(state == FixState.Loading);

    public static Visibility FixPlanShown(FixState state) => Show(state is not (FixState.Closed or FixState.Loading));

    /// <summary>The fix's place before there is a proposal.</summary>
    public static Visibility FixNoPane(FixPage? page) => Show(page is not { HasPane: true });

    public static Visibility FixPane(FixPage? page) => Show(page is { HasPane: true });

    /// <summary>Approve fix and Ask for changes: while a proposal waits.</summary>
    public static Visibility FixApproveArea(FixPage? page, FixState state) => Show(page is { HasPane: true } && state == FixState.Proposed);

    public static Visibility FixRetry(FixState state) => Show(state == FixState.Problem);

    public static string FixPlanDetailsLabel(bool open) => open ? FixText.HideDetails : FixText.Details;

    /// <summary>The message's code toggle: "Show details" or "Hide details".</summary>
    public static string FixPlanCodeLabel(bool open) => open ? FixText.HideDetails : FixText.ShowDetails;

    public static string FixModeNote(bool autonomous) => autonomous ? ModeNote(true) : FixText.ApproveThenRuns;
}
