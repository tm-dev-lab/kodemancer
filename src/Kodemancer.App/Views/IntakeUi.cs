using Kodemancer.Presentation.Intake;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-23: x:Bind functions of the intake panel, the result page and the Board around them. Mapping only.</summary>
public static class IntakeUi
{
    /// <summary>S4 unless the intake panel stands in its place.</summary>
    public static Visibility NewProject(Presentation.Shell.BoardHostState state, bool intake) =>
        Ui.Show(state == Presentation.Shell.BoardHostState.NewProject && !intake);

    /// <summary>The lane, or "No feature is running" unless the intake panel stands in its place.</summary>
    public static Visibility LaneArea(bool hasLane, bool noFeature, bool intake) => Ui.Show(hasLane || (noFeature && !intake));

    public static Visibility Unless(bool show, bool intake) => Ui.Show(show && !intake);

    public static Visibility Done(StepState state) => Ui.Show(state == StepState.Done);

    public static Visibility Now(StepState state) => Ui.Show(state == StepState.Now);

    public static Visibility Todo(StepState state) => Ui.Show(state == StepState.Todo);

    /// <summary>A checklist row's number shows until the row is done (then a check mark).</summary>
    public static Visibility Number(StepState state) => Ui.Show(state != StepState.Done);

    /// <summary>The progress bar's value (0 to 100).</summary>
    public static double Percent(double share) => Math.Round(share * 100, 1);

    public static string Details(bool open) => open ? IntakeText.HideDetails : IntakeText.ShowDetails;

    /// <summary>The disclosure chevron: right when closed, down when open.</summary>
    public static string Chevron(bool open) => open ? "" : "";
}
