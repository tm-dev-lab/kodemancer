using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using HoldGoalList = System.Collections.Generic.IReadOnlyList<Kodemancer.Presentation.Finish.HoldGoalRow>;
using HoldStepList = System.Collections.Generic.IReadOnlyList<Kodemancer.App.Views.HoldStep>;

namespace Kodemancer.App.Views;

/// <summary>M3-33: the x:Bind functions of the held panels (gap3/HeldPlanFix). Visibility and plain reads only; no rule lives here.</summary>
public static partial class Ui
{
    public static string HoldTitle(HoldPanel? hold) => hold?.Title ?? string.Empty;

    public static string HoldBody(HoldPanel? hold) => hold?.Body ?? string.Empty;

    public static string HoldGoalsHeading(HoldPanel? hold) => hold?.GoalsHeading ?? string.Empty;

    public static HoldGoalList HoldGoals(HoldPanel? hold) => hold?.Goals ?? [];

    public static string HoldInfo(HoldPanel? hold) => hold?.Info ?? string.Empty;

    public static HoldStepList HoldSteps(HoldPanel? hold) =>
        hold?.Steps.Select((s, i) => new HoldStep((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), s)).ToList() ?? [];

    public static Visibility HoldHasGoals(HoldPanel? hold) => Show(hold is { HasGoals: true });

    public static Visibility HoldHasInfo(HoldPanel? hold) => Show(hold is { HasInfo: true });

    public static Visibility HoldHasSteps(HoldPanel? hold) => Show(hold is { HasSteps: true });

    /// <summary>The heading's glyph: amber where a goal was not met or the check did not run (frames 1, 5), red on the Final check (frame 2).</summary>
    public static Visibility HoldWarns(HoldPanel? hold) => Show(hold is not null && !hold.OnFinalCheck);

    public static Visibility HoldErrs(HoldPanel? hold) => Show(hold is { OnFinalCheck: true });

    /// <summary>The page shows its held panel (Delivery, Final check).</summary>
    public static Visibility Held(HoldPanel? hold) => Show(hold is not null);

    public static Visibility NotHeld(HoldPanel? hold) => Show(hold is null);

    /// <summary>Plan the fix (the primary) where something was found missing.</summary>
    public static Visibility HoldPlans(HoldPanel? hold) => Show(hold is { CanPlanFix: true });

    /// <summary>Check again and "Use another AI service" where the final check could not run.</summary>
    public static Visibility HoldChecks(HoldPanel? hold) => Show(hold is { NotChecked: true });

    /// <summary>The Delivery page's feature card is not on hold: its success glyph and its Open the report.</summary>
    public static Visibility DeliveryNotHeld(DeliveryPage? page) => Show(page is { IsHeld: false });

    public static Visibility DeliveryHeld(DeliveryPage? page) => Show(page is { IsHeld: true });

    public static HoldPanel? DeliveryHold(DeliveryPage? page) => page?.Hold;

    public static HoldPanel? CheckHold(FinalCheckPage? page) => page?.Hold;

    public static Visibility CheckHeld(FinalCheckPage? page) => Show(page is { IsHeld: true });

    /// <summary>The outcome card when the feature is not on hold (a held feature has its panel instead).</summary>
    public static Visibility CheckOutcomeNotHeld(FinalCheckPage? page) => Show(page is { OutcomeTitle.Length: > 0, IsHeld: false } && page.Stage is not (FinalCheckStage.NotYet or FinalCheckStage.None));

    /// <summary>Needs you: the secondary as a button, except the held feature's quiet link.</summary>
    public static Visibility OfferedButton(WaitChoice? choice, bool link) => Show(choice is not null && !link);

    public static Visibility OfferedLink(WaitChoice? choice, bool link) => Show(choice is not null && link);
}
