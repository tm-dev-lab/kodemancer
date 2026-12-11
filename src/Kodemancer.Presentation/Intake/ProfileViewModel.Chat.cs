using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.Intake;

namespace Kodemancer.Presentation.Intake;

/// <summary>
/// M3-23, owner Q4: the profile changes only through the conversation. Ask for changes opens a panel beside the profile; the
/// person says what is wrong in their own words, and the analysis runs again with the current profile and that request
/// (the same read-only tools and limit). The page then shows the new profile to check again.
/// </summary>
public sealed partial class ProfileViewModel
{
    private CancellationTokenSource? _changeCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    public partial bool IsChatOpen { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string ChangeText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Word))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(LooksRightCommand), nameof(OpenChatCommand))]
    public partial bool IsChanging { get; private set; }

    /// <summary>The last request sent, shown above the answer line.</summary>
    [ObservableProperty]
    public partial string Asked { get; private set; } = string.Empty;

    /// <summary>"Changing the summary…", "The summary was updated…" or "The summary was not changed."; empty before a request.</summary>
    [ObservableProperty]
    public partial string ChangeStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ChangeCode { get; private set; } = string.Empty;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenChat() => IsChatOpen = true;

    [RelayCommand]
    private void CloseChat()
    {
        _changeCts?.Cancel();
        IsChatOpen = false;
    }

    /// <summary>
    /// Review F-04: another project opened. The request in flight is stopped and forgotten (its result no longer lands here:
    /// the callback checks it is still the current one), and the page's actions are on again.
    /// </summary>
    private void ResetChat()
    {
        _changeCts?.Cancel();
        _changeCts = null;
        IsChatOpen = false;
        IsChanging = false;
        (Asked, ChangeText, ChangeStatus, ChangeCode) = (string.Empty, string.Empty, string.Empty, string.Empty);
    }

    private bool CanSend() => !IsChanging && ChangeText.Trim().Length > 0;

    // Review F-04: concurrent executions allowed, so a request stopped by a project switch never holds Send off while it winds
    // down; CanSend (not changing, some text) is the only gate.
    [RelayCommand(CanExecute = nameof(CanSend), AllowConcurrentExecutions = true)]
    private async Task Send()
    {
        if (!CanSend())
            return;
        var root = Root;
        var change = ChangeText.Trim();
        var cts = new CancellationTokenSource();
        _changeCts = cts;
        (Asked, ChangeText, ChangeStatus, ChangeCode) = (change, string.Empty, ProfileText.Changing, string.Empty);
        IsChanging = true;
        var result = await _intake.RunAsync(new IntakeRun(root) { Change = change, Focus = Profile?.Focus }, _ => { }, cts.Token)
            .ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            var current = _changeCts == cts;
            if (current)
                _changeCts = null;
            cts.Dispose();
            if (!current || root != Root)
                return; // review F-04: a request of another project, or one replaced since, changes nothing here
            IsChanging = false;
            if (result.End == IntakeEnd.Written)
            {
                Reload();
                ChangeStatus = ProfileText.Changed;
                return;
            }
            ChangeStatus = ProfileText.NotChanged;
            ChangeCode = IntakeText.CodeLine(result.Code, result.Detail);
        });
    }

    [RelayCommand]
    private void StopChange() => _changeCts?.Cancel();
}
