using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Kodemancer.App;

/// <summary>Proves CommunityToolkit.Mvvm source generators inside a WinUI build (x:Bind to generated members).</summary>
public sealed partial class SpikeViewModel : ObservableObject
{
    public SpikeViewModel()
    {
        Name = string.Empty;
        Greeting = string.Empty;
        Status = "running";
    }

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial string Greeting { get; set; }

    /// <summary>Read by the UI test: "running", then "done" or "done-with-errors" once every probe has reported.</summary>
    [ObservableProperty]
    public partial string Status { get; set; }

    [RelayCommand]
    private void Greet() => Greeting = $"Hello, {Name}!";
}
