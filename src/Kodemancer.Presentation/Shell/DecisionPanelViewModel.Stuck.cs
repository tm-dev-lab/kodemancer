using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22d (gap4/StuckPanel): the stuck panel's three sections (what the AI said last, the question the app answered, where it
/// failed) and their two actions, "Open the log" (the task's log folder) and "Copy details" (the panel as plain text).
/// </summary>
public sealed partial class DecisionPanelViewModel
{
    /// <summary>The stuck sections; null for every other kind of wait.</summary>
    public StuckDisplay? Stuck { get; }

    public bool IsStuck => Stuck is not null;

    public bool HasStuckSaid => Stuck?.HasSaid == true;

    public bool HasStuckAsked => Stuck?.HasAsked == true;

    public bool HasStuckFailure => Stuck?.HasFailure == true;

    /// <summary>The clipboard "Copy details" writes to; the shell sets it (the tests, a fake). Without one the action is hidden.</summary>
    public IClipboard? Clipboard { get; init; }

    public bool CanCopyDetails => Clipboard is not null;

    /// <summary>"Open the log" found no log folder (nothing was written yet); the panel says so under the actions.</summary>
    [ObservableProperty]
    public partial bool LogMissing { get; private set; }

    [ObservableProperty]
    public partial bool DetailsCopied { get; private set; }

    /// <summary>Opens <c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;</c> in File Explorer; says so when no log was written yet.</summary>
    [RelayCommand]
    private void OpenLog()
    {
        var folder = Facts?.LogFolder;
        LogMissing = folder is null || !Directory.Exists(folder);
        if (!LogMissing)
            _launcher.OpenFolder(folder!);
    }

    /// <summary>The task, the reason, the AI's last summary, the question and answer, the failure output and the tries (plain text).</summary>
    [RelayCommand]
    private void CopyDetails()
    {
        if (Clipboard is null)
            return;
        Clipboard.SetText(DetailsText());
        DetailsCopied = true;
    }

    /// <summary>What Copy details copies (gap4/StuckPanel): every section in order, then the whole failure output and the tries.</summary>
    public string DetailsText()
    {
        var lines = new List<string> { Title };
        if (Facts is { } facts)
            lines.Add(NeedsYouText.TaskLine(facts.TaskTitle));
        if (Body.Length > 0)
            lines.Add(Body);
        if (Stuck is { } s)
        {
            if (s.Said is { } said)
                lines.AddRange(["", NeedsYouText.SaidLast + ":", said]);
            if (s.Asked is { } asked)
                lines.AddRange(["", NeedsYouText.AskedAndTook + ":", asked, s.Took ?? string.Empty]);
            if (s.FailedHeading is { } heading)
                lines.AddRange(["", heading + ":", (Facts?.FailureTail ?? s.FailureLine ?? string.Empty).Trim()]);
        }
        lines.Add(string.Empty);
        lines.AddRange(Details);
        return string.Join(Environment.NewLine, lines);
    }
}
