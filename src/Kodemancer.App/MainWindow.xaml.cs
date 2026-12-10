using System.Diagnostics;
using Kodemancer.App.Probes;
using Microsoft.UI.Xaml;

namespace Kodemancer.App;

/// <summary>
/// M3-01 spike: once the stage is loaded, runs every probe in order (window size, backdrop, motion, captures), writes
/// <c>app-report.json</c> and sets the status the UI test waits for. The window stays open for the test to drive.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int FrameWidth = 1440;
    private const int FrameHeight = 900;

    private readonly SpikeOptions _options;
    private readonly SpikeReport _report;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<string> _activations = [];
    private bool _started;

    public MainWindow(SpikeOptions options)
    {
        _options = options;
        _report = new SpikeReport(options.OutDir);
        ViewModel = new SpikeViewModel();
        InitializeComponent();
        Stage.Loaded += OnStageLoaded;

        // An inactive window draws the backdrop's fallback instead of Mica, so the report says when it was active.
        Activated += (_, args) => _activations.Add($"{_clock.ElapsedMilliseconds} ms: {args.WindowActivationState}");
    }

    public SpikeViewModel ViewModel { get; }

    private async void OnStageLoaded(object sender, RoutedEventArgs e)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            _report.Set("msFromProcessStartToLoaded",
                Math.Round((DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds));
            _report.Run("environment", EnvironmentProbe.Read);
            _report.Run("windowBeforeResize", () => WindowProbe.Read(this));
            _report.Run("resize", () => WindowProbe.MoveAndResizeClient(this, FrameWidth, FrameHeight));
            await Task.Delay(500);
            _report.Run("windowAfterResize", () => WindowProbe.Read(this));
            _report.Run("backdrop", () => BackdropProbe.Apply(this, Host));
            _report.Run("themes", () => BackdropProbe.ReadThemes(this));
            await _report.RunAsync("implicitAnimation", () => MotionProbe.ImplicitOffsetAsync(AnimationHost));
            await _report.RunAsync("connectedAnimation",
                () => MotionProbe.ConnectedAsync(ConnectedSource, ConnectedTarget));
            await Task.Delay(300);
            await _report.RunAsync("renderTargetBitmapDark",
                () => CaptureProbe.RenderAsync(Stage, Path.Combine(_options.OutDir, "rtb-stage-dark.png")));
            await _report.RunAsync("renderTargetBitmapDark1440",
                () => CaptureProbe.RenderAsync(Stage, Path.Combine(_options.OutDir, "rtb-stage-dark-1440.png"),
                    FrameWidth, FrameHeight));
            Stage.RequestedTheme = ElementTheme.Light;
            await Task.Delay(300);
            await _report.RunAsync("renderTargetBitmapLight",
                () => CaptureProbe.RenderAsync(Stage, Path.Combine(_options.OutDir, "rtb-stage-light.png")));
            Stage.RequestedTheme = ElementTheme.Dark;
            await Task.Delay(300);
        }
        catch (Exception ex)
        {
            _report.RecordError("fatal", ex);
        }
        finally
        {
            FinishReport();
        }
    }

    private void FinishReport()
    {
        try
        {
            _report.Set("windowActivationsUntilReport", _activations.ToArray());
            _report.Write();
            ViewModel.Status = _report.HasErrors ? "done-with-errors" : "done";
        }
        catch (Exception ex)
        {
            SpikeReport.WriteCrash(_options.OutDir, "report", ex);
            ViewModel.Status = "report-failed";
        }
    }
}
