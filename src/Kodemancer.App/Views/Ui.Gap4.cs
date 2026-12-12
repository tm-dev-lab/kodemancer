using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-22d (gap4): the Board card's number, proof and "Decided alone" rows, and the stopped lane.</summary>
public static partial class Ui
{
    /// <summary>A card of a stopped lane that waits for the stuck task is drawn at 62% (gap4/BoardStopped).</summary>
    public static double CardOpacity(bool dimmed) => dimmed ? 0.62 : 1.0;

    /// <summary>The icon of one "Decided alone" row (Segoe Fluent Icons).</summary>
    public static string DecisionGlyph(DecisionIcon icon) => icon switch
    {
        DecisionIcon.Setup => "",
        DecisionIcon.Refused => "",
        DecisionIcon.Question => "",
        DecisionIcon.Files => "",
        DecisionIcon.Rewrite => "",
        _ => "",
    };

    /// <summary>The lane's error outline: a stuck feature (frame 5) or one that stopped on its own (gap4/BoardStopped).</summary>
    public static Visibility LaneOutlined(bool stuck, bool stopped) => Show(stuck || stopped);

    /// <summary>The plan's "Prepare the project" row (gap4/SetupInPlan): shown when the plan has a setup.</summary>
    public static Visibility PaneSetup(PlanPane? pane) => Show(pane is { HasSetup: true });

    public static string PaneSetupCommands(PlanPane? pane) => pane?.Setup ?? string.Empty;

    public static string PaneSetupName(PlanPane? pane) => pane?.SetupName ?? string.Empty;

    /// <summary>"Worth knowing before you approve", or "Worth knowing" once the plan is approved.</summary>
    public static string PaneWarningsTitle(PlanPane? pane) => pane?.WarningsTitle ?? ConversationText.WorthKnowing;
}
