using Microsoft.UI.Xaml;

namespace Kodemancer.App;

/// <summary>M3-01 spike: starts the probe window; unhandled errors land in the report folder.</summary>
public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => SpikeReport.WriteCrash(SpikeOptions.Current.OutDir, "xaml", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            SpikeReport.WriteCrash(SpikeOptions.Current.OutDir, "appdomain", e.ExceptionObject as Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow(SpikeOptions.Current);
        _window.Activate();
    }
}
