namespace Kodemancer.Presentation.Finish;

/// <summary>M3-22i (gap5 FinalReportTryIt): the report's "Try it" card, rebuilt with the report it belongs to.</summary>
public sealed partial class FinishViewModel
{
    private string? _tryItKey;

    /// <summary>The card under the report's headline; null when the report has no "Try it".</summary>
    public TryItCard? TryIt { get; private set; }

    public bool HasTryIt => TryIt is not null;

    /// <summary>
    /// A reload that redraws the report with the same "Try it" keeps the card (its "Copied" and the focused Copy button stay);
    /// another section or another project gets a new one.
    /// </summary>
    partial void OnReportChanged(ReportPage? value)
    {
        var section = value?.TryIt;
        var key = section is not null && Root is { } root ? root + "\n" + TryItDisplay.Markdown(section) : null;
        if (key is not null && string.Equals(key, _tryItKey, StringComparison.Ordinal))
            return;
        TryIt?.Close();
        _tryItKey = key;
        TryIt = key is not null && section is not null && Root is { } r ? new TryItCard(section, r, _deps) : null;
        OnPropertyChanged(nameof(TryIt));
        OnPropertyChanged(nameof(HasTryIt));
    }
}
