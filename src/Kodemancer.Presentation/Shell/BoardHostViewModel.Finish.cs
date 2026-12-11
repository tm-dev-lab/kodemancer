using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-13: the Board's ways to the end of a feature: the lane links to the final check once every planned task is delivered, and
/// "No feature is running" names the feature delivered last (slice S6) with "Open the delivery".
/// </summary>
public sealed partial class BoardHostViewModel
{
    /// <summary>"Last delivered: … · 5 tasks · $9.84 · main advanced to 4d90b6f"; empty when nothing was delivered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastDelivered))]
    public partial string LastDelivered { get; private set; } = string.Empty;

    public bool HasLastDelivered => LastDelivered.Length > 0;

    private string? _lastDeliveredSpec;

    /// <summary>The lane's "See the final check"; set by the shell.</summary>
    public Action? OpenFinalCheck { get; set; }

    /// <summary>"Open the delivery" of the last delivered feature; set by the shell.</summary>
    public Action<string>? OpenDelivery { get; set; }

    private void ApplyFinish(ProjectSnapshot? snapshot)
    {
        _lastDeliveredSpec = snapshot?.LastDelivered?.SpecId;
        LastDelivered = snapshot?.LastDelivered is { } last ? BoardDisplay.LastDelivered(last) : string.Empty;
    }

    [RelayCommand]
    private void GoToFinalCheck() => OpenFinalCheck?.Invoke();

    [RelayCommand]
    private void GoToLastDelivery()
    {
        if (_lastDeliveredSpec is { } spec)
            OpenDelivery?.Invoke(spec);
    }
}
