using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Presentation.Review;

namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-22i: one copyable command of "Try it": its exact text, Copy's Narrator name ("Copy the command to start the shop") and
/// whether it was just copied (the label reads "Copied" for 2 s, then "Copy" again). Copy only puts the text on the clipboard;
/// nothing is ever run from the report.
/// </summary>
public sealed partial class CopyLine : ObservableObject
{
    private readonly Action<CopyLine> _copy;

    internal CopyLine(string text, string copyName, Action<CopyLine> copy)
    {
        Text = text;
        CopyName = copyName;
        _copy = copy;
    }

    public string Text { get; }

    public string CopyName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CopyText))]
    public partial bool Copied { get; internal set; }

    public string CopyText => Copied ? FinishText.Copied : FinishText.Copy;

    [RelayCommand]
    private void Copy() => _copy(this);
}

/// <summary>A numbered step with its copyable command (flat, so the view's row template binds plain members).</summary>
public sealed record TryItStepCopy(TryItStepRow Row, CopyLine Line, int Count)
{
    public int Number => Row.Number;

    public string NumberText => Row.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string Label => Row.Label;

    public string Note => Row.Note;

    public bool HasNote => Row.HasNote;

    /// <summary>What Narrator reads for the row: "Step 2 of 3, Start the shop: npm start".</summary>
    public string Name => FinishText.StepName(Row.Number, Count, Row.Label, Row.Command);
}

/// <summary>A box or a block ("What to look at", "How to use it", "The proof…") with its copyable command; Line is null without one.</summary>
public sealed record TryItBoxCopy(TryItLine Box, CopyLine? Line)
{
    public string Title => Box.Title;

    public string Text => Box.Text;

    public bool HasText => Box.HasText;

    public bool HasCommand => Line is not null;
}

/// <summary>
/// M3-22i (gap5 FinalReportTryIt): the report's "Try it" card with its Copy buttons and its two links. Copy feedback is said once
/// in a polite live region (<see cref="Outcome"/>); a clipboard another app holds is said in plain words, never swallowed.
/// "Open README.md" opens the project's file the M3-12 way (its default app only for a passive type, else the edit verb), never
/// through a link or outside the project; "Open the project folder" opens File Explorer. Built on the UI thread.
/// </summary>
public sealed partial class TryItCard : ObservableObject
{
    /// <summary>How long Copy reads "Copied" (gap5, shipped <see cref="FinishText.Copied"/>).</summary>
    public static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(2);

    private readonly string _root;
    private readonly FinishDeps _deps;
    private readonly List<CopyLine> _lines = [];
    private ITimer? _revert;

    public TryItCard(TryItSection section, string root, FinishDeps deps)
    {
        Section = section;
        _root = root;
        _deps = deps;
        Steps = section.Steps.Select(s => new TryItStepCopy(s, Line(s.Command, s.CopyName), section.Steps.Count)).ToList();
        LookAt = Box(section.LookAt);
        Request = Box(section.Request);
        Usage = Box(section.Usage);
        Proof = Box(section.Proof);
    }

    public TryItSection Section { get; }

    public IReadOnlyList<TryItStepCopy> Steps { get; }

    public TryItBoxCopy? LookAt { get; }

    public TryItBoxCopy? Request { get; }

    public TryItBoxCopy? Usage { get; }

    public TryItBoxCopy? Proof { get; }

    public bool HasBoxes => LookAt is not null || Request is not null;

    public bool CanOpenSource => Section.OpenPath is not null;

    /// <summary>"Copied", or why it could not be copied or opened; said once by the page.</summary>
    [ObservableProperty]
    public partial string Outcome { get; private set; } = string.Empty;

    /// <summary>The code behind a problem ("Code: clipboard_unavailable (…)"), under Show details.</summary>
    [ObservableProperty]
    public partial string OutcomeCode { get; private set; } = string.Empty;

    private TryItBoxCopy? Box(TryItLine? box) => box is null ? null : new TryItBoxCopy(box, box.Command.Length > 0 ? Line(box.Command, box.CopyName) : null);

    private CopyLine Line(string text, string name)
    {
        var line = new CopyLine(text, name, Copy);
        _lines.Add(line);
        return line;
    }

    private void Copy(CopyLine line)
    {
        try
        {
            _deps.Clipboard.SetText(line.Text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            line.Copied = false;
            (Outcome, OutcomeCode) = (FinishText.CopyFailed, FinishText.Code(FinishViewModel.ClipboardFailedCode) + " (" + ex.GetType().Name + " 0x"
                + ex.ErrorCode.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ")");
            return;
        }
        foreach (var other in _lines)
            other.Copied = ReferenceEquals(other, line);
        (Outcome, OutcomeCode) = (string.Empty, string.Empty);
        Outcome = FinishText.Copied; // set again, so a second Copy is said again
        _revert?.Dispose();
        _revert = _deps.Time.CreateTimer(_ => _deps.Dispatcher.Post(() => line.Copied = false), null, CopiedFor, Timeout.InfiniteTimeSpan);
    }

    /// <summary>"Open README.md", "Open cost.ts": the project's file, if it is still a plain file of the project.</summary>
    [RelayCommand]
    private void OpenSource()
    {
        if (Section.OpenPath is not { } relative)
            return;
        var opened = TryItCheck.ProjectFile(_root, relative) is { } full && _deps.Opener.Open(full, EditorRule.VerbFor(full));
        (Outcome, OutcomeCode) = opened ? (string.Empty, string.Empty) : (FinishText.FileNotOpened, string.Empty);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (Directory.Exists(_root))
            _deps.Launcher.OpenFolder(_root);
        else
            (Outcome, OutcomeCode) = (FinishText.FolderGone, FinishText.Code(FinishViewModel.FolderMissingCode));
    }

    /// <summary>The page left the report or a new report replaced it: no timer outlives the card.</summary>
    public void Close() => _revert?.Dispose();
}
