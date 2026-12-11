using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-11: runs <c>setup-done</c> for one task (Hosting's <c>SetupDoneService</c>: the verify command, non-elevated, through the
/// proof path, under the feature's run lock); null when the check passed and the same attempt resumes, else the coded failure
/// (<c>host_setup_verify_failed</c>, <c>host_setup_verify_withheld</c>, <c>not_waiting_host_setup</c>, <c>cancelled</c>…).
/// A seam: tests answer with a fake and never run a command.
/// </summary>
public delegate Task<DeliveryError?> CheckSetup(string root, string specId, string taskId, CancellationToken ct);

/// <summary>M3-11: the app's <see cref="CheckSetup"/>: Hosting's <c>setup-done</c>, as the CLI runs it.</summary>
public static class HostSetupChecks
{
    public static async Task<DeliveryError?> SetupDone(string root, string specId, string taskId, CancellationToken ct)
    {
        var done = await SetupDoneService.ResumeAsync(Hosting.HostContext.System(), root, specId, taskId, ct).ConfigureAwait(false);
        return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
    }
}

/// <summary>M3-11: where the page's check stands.</summary>
public enum SetupCheckState
{
    /// <summary>Not checked since the page opened, and no failed check recorded.</summary>
    Waiting,

    Checking,

    /// <summary>The last check did not pass (recorded in the state, so it survives a reopen).</summary>
    StillFailing,

    /// <summary>The check passed: the same attempt resumes, nothing counted.</summary>
    Done,

    /// <summary>The stored check held a secret and was withheld (M2-15 F-03): only the two ways out remain.</summary>
    CannotCheck,

    /// <summary>The task no longer waits for this setup (resumed or reopened elsewhere, the CLI's <c>setup-done</c>).</summary>
    Gone,
}

/// <summary>
/// M3-11: one command of the request (gap1/HostSetupCopy): its number, its exact text and its own Copy. Copy puts the stored text
/// on the clipboard unchanged (quotes, line breaks, <c>;</c>, <c>$()</c>, backticks, non-ASCII); the text is the stored request's,
/// which was redacted before it was saved (M2-15 F-03). One Copy per command, no "Copy all" (owner, M3-00b; M3-01b's multi-line
/// paste risk).
/// </summary>
public sealed partial class SetupCommandRow : ObservableObject
{
    private readonly IClipboard _clipboard;
    private readonly Action<SetupCommandRow> _copied;

    internal SetupCommandRow(int number, int count, string text, IClipboard clipboard, Action<SetupCommandRow> copied)
    {
        Number = number;
        Text = text ?? throw new ArgumentNullException(nameof(text));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _copied = copied ?? throw new ArgumentNullException(nameof(copied));
        Name = HostSetupText.CommandName(number, count);
        CopyName = HostSetupText.CopyName(number);
    }

    public int Number { get; }

    /// <summary>The command exactly as stored.</summary>
    public string Text { get; }

    /// <summary>"Command 2 of 4" for Narrator.</summary>
    public string Name { get; }

    /// <summary>"Copy command 2".</summary>
    public string CopyName { get; }

    /// <summary>This command was the last one copied ("Copied" beside it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyText))]
    public partial bool Copied { get; internal set; }

    /// <summary>The check passed: every command shows Done (one check proves the whole setup).</summary>
    [ObservableProperty]
    public partial bool IsDone { get; internal set; }

    public string CopyText => Copied ? HostSetupText.Copied : HostSetupText.Copy;

    [RelayCommand]
    private void Copy()
    {
        _clipboard.SetText(Text);
        _copied(this);
    }
}
