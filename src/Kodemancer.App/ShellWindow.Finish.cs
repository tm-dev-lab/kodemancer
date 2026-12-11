using Kodemancer.App.Views;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.App;

/// <summary>
/// M3-13: the three finish pages (Final check, Delivery to main, Final report) in the shell. They share one view model. No
/// navigation item is selected on them: a selected Review or Board item would not raise a selection change when clicked, so
/// the user could not go back through it (the page's own buttons and Back lead on).
/// </summary>
public sealed partial class ShellWindow
{
    private FinalCheckView? _finalCheck;
    private DeliveryView? _delivery;
    private ReportView? _report;

    private void AddFinishPages()
    {
        _finalCheck = new FinalCheckView(ViewModel.Finish, _motion);
        _delivery = new DeliveryView(ViewModel.Finish, _motion);
        _report = new ReportView(ViewModel.Finish, _motion);
        _pages[ShellPage.FinalCheck] = _finalCheck;
        _pages[ShellPage.Delivery] = _delivery;
        _pages[ShellPage.Report] = _report;
    }

    private void FocusFinish(ShellPage page)
    {
        if (page == ShellPage.FinalCheck)
            _finalCheck?.FocusPrimary();
        else if (page == ShellPage.Delivery)
            _delivery?.FocusPrimary();
        else if (page == ShellPage.Report)
            _report?.FocusPrimary();
    }
}
