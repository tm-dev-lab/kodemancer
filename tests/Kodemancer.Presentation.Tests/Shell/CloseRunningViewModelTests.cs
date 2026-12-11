using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-28 (gap1/CloseRunning): Keep working keeps the run; Close when safe stops at a safe point and cannot be repeated.</summary>
public sealed class CloseRunningViewModelTests
{
    private int _kept;
    private int _confirmed;

    private CloseRunningViewModel Dialog() => new(() => _kept++, () => _confirmed++);

    [Fact]
    public void Open_NamesTheFeatureAndSaysAWaitingCommandIsRefused()
    {
        var dialog = Dialog();

        dialog.Open("Export invoices as CSV", refusesApproval: true);

        Assert.True(dialog.IsOpen);
        Assert.Equal("close-running", dialog.Word);
        Assert.StartsWith("Export invoices as CSV is being built", dialog.Body, StringComparison.Ordinal);
        Assert.True(dialog.RefusesApproval);
        Assert.False(dialog.ShowDetails);
    }

    [Fact]
    public void KeepWorking_ClosesTheDialogAndKeepsTheRun()
    {
        var dialog = Dialog();
        dialog.Open(null, refusesApproval: false);

        dialog.KeepWorkingCommand.Execute(null);

        Assert.False(dialog.IsOpen);
        Assert.Null(dialog.Word);
        Assert.Equal((1, 0), (_kept, _confirmed));
    }

    [Fact]
    public void CloseWhenSafe_ShowsFinishing_OnceOnly_ThenDoneCloses()
    {
        var dialog = Dialog();
        dialog.Open(null, refusesApproval: false);

        dialog.CloseWhenSafeCommand.Execute(null);
        dialog.CloseWhenSafeCommand.Execute(null);
        dialog.KeepWorkingCommand.Execute(null); // too late: the run is already finishing its step

        Assert.Equal("close-finishing", dialog.Word);
        Assert.Equal((0, 1), (_kept, _confirmed));

        dialog.Done();
        Assert.False(dialog.IsOpen);
    }

    [Fact]
    public void ToggleDetails_ShowsAndHides()
    {
        var dialog = Dialog();
        dialog.Open(null, refusesApproval: false);

        Assert.Equal(RunText.CloseShowDetails, dialog.DetailsToggleText);
        dialog.ToggleDetailsCommand.Execute(null);
        Assert.True(dialog.ShowDetails);
        Assert.Equal(RunText.CloseHideDetails, dialog.DetailsToggleText);
        dialog.ToggleDetailsCommand.Execute(null);
        Assert.False(dialog.ShowDetails);
    }

    /// <summary>The project was already closed while its run was live: the dialog opens on "Finishing the current step…".</summary>
    [Fact]
    public void Open_AlreadyStopping_OpensFinishingWithNothingToChoose()
    {
        var dialog = Dialog();

        dialog.Open(null, refusesApproval: false, finishing: true);
        dialog.KeepWorkingCommand.Execute(null);
        dialog.CloseWhenSafeCommand.Execute(null);

        Assert.Equal("close-finishing", dialog.Word);
        Assert.Equal((0, 0), (_kept, _confirmed));
    }
}
