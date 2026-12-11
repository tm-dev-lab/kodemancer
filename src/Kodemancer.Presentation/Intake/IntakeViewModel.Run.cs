using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kodemancer.Core.Delivery.Intake;

namespace Kodemancer.Presentation.Intake;

/// <summary>
/// M3-23: the analysis itself, from the panel. It starts only from a click (Analyze project, Analyze a part, Analyze
/// again); the progress inset shows five plain steps, the time and what was spent (and the limit only when the person set
/// one, M3-35); Stop keeps what was read.
/// A written summary opens the result page; any other end says what happened, with its code behind Show details.
/// </summary>
public sealed partial class IntakeViewModel
{
    private static readonly IntakeStep[] StepOrder = [IntakeStep.ListFiles, IntakeStep.FindBuild, IntakeStep.ReadNotes, IntakeStep.ReadCode, IntakeStep.Write];

    private CancellationTokenSource? _cts;
    private ITimer? _clock;
    private DateTimeOffset _started;
    private decimal _spent;
    private IntakeRun? _lastRun;

    [ObservableProperty]
    public partial string RunTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string RunStatus { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<IntakeStepRow> Steps { get; private set; } = [];

    /// <summary>The progress bar, 0 to 1: the share of the five steps done.</summary>
    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string EndTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string EndBody { get; private set; } = string.Empty;

    /// <summary>Behind Show details: the code and its detail.</summary>
    [ObservableProperty]
    public partial string EndCode { get; private set; } = string.Empty;

    private bool CanAnalyze() => Mode == IntakeMode.Offer && !NeedsService;

    private bool CanAnalyzePart() => Mode == IntakeMode.Large && !NeedsService && SelectedPart is not null;

    /// <summary>Analyze project: the whole repository (the one click that spends).</summary>
    [RelayCommand(CanExecute = nameof(CanAnalyze))]
    private Task Analyze() => _project is { } p && CanAnalyze() ? RunAsync(new IntakeRun(p.Root)) : Task.CompletedTask;

    /// <summary>A large repository: the chosen part, or everything.</summary>
    [RelayCommand(CanExecute = nameof(CanAnalyzePart))]
    private Task AnalyzePart() =>
        _project is { } p && CanAnalyzePart() ? RunAsync(new IntakeRun(p.Root) { Focus = SelectedPart!.Folder }) : Task.CompletedTask;

    /// <summary>Analyze again, after a stop, the limit or a failure: the same request (what was read is sent as read).</summary>
    [RelayCommand]
    private Task AnalyzeAgain() => Mode == IntakeMode.Ended && _lastRun is { } run && !NeedsService ? RunAsync(run) : Task.CompletedTask;

    /// <summary>Stop: the analysis ends at once and keeps what it read.</summary>
    [RelayCommand]
    private void Stop() => _cts?.Cancel();

    private async Task RunAsync(IntakeRun run)
    {
        CancelRun();
        var generation = _generation;
        _lastRun = run;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _started = _time.GetUtcNow();
        _spent = 0m;
        RunTitle = IntakeText.RunTitle(ProjectName);
        See(IntakeStep.ListFiles);
        Mode = IntakeMode.Running;
        _clock = _time.CreateTimer(_ => _dispatcher.Post(() =>
        {
            if (generation == _generation && Mode == IntakeMode.Running)
                Status();
        }), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        var result = await _intake.RunAsync(run, p => _dispatcher.Post(() =>
        {
            if (generation != _generation || Mode != IntakeMode.Running)
                return;
            _spent = p.Usd;
            See(p.Step);
        }), cts.Token).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            if (_cts == cts)
                _cts = null;
            cts.Dispose();
            if (generation == _generation)
                Finish(result);
        });
    }

    private void See(IntakeStep step)
    {
        var at = Array.IndexOf(StepOrder, step);
        if (step == IntakeStep.Done)
            at = StepOrder.Length;
        Steps = StepOrder.Select((s, i) => new IntakeStepRow(s, IntakeText.Step(s, i < at),
            i < at ? StepState.Done : i == at ? StepState.Now : StepState.Todo)).ToList();
        Progress = Math.Clamp(at, 0, StepOrder.Length) / (double)StepOrder.Length;
        Status();
    }

    private void Status() =>
        RunStatus = IntakeText.RunStatus(_time.GetUtcNow() - _started, _spent, _offer?.Cap, _offer?.Priced ?? false);

    private void Finish(IntakeRunResult result)
    {
        CancelRun();
        if (result.End == IntakeEnd.Written)
        {
            _readFor = _project?.Root;
            Checklist = Rows(review: true);
            Mode = IntakeMode.Review;
            if (_project is { } p)
                _actions.Summary(p.Root);
            return;
        }
        (EndTitle, EndBody) = result.End switch
        {
            IntakeEnd.Stopped => (IntakeText.StoppedTitle, IntakeText.StoppedBody),
            IntakeEnd.LimitReached => (IntakeText.LimitTitle, IntakeText.LimitBody),
            // M3-35: it ended without the summary (its steps ran out); a project with parts can be read one part at a time.
            IntakeEnd.Failed when result.Code == IntakeCodes.ProfileNotWritten && _offer is { Parts.Count: > 0 } => (IntakeText.FailedTitle, IntakeText.OutOfStepsBody),
            IntakeEnd.Failed when result.Code == Hosting.ProjectSettingsStore.LimitsLostCode => (IntakeText.FailedTitle, Shell.RunText.LimitsLost), // M3-36 F-01
            _ => (IntakeText.FailedTitle, IntakeText.FailedBody),
        };
        var unpriced = result.Unpriced || _offer is { Priced: false, Model: not null };
        EndBody += " " + IntakeText.EndedCost(result.Usd, unpriced, _spent);
        EndCode = IntakeText.EndedNoPrice(unpriced, _offer?.Model, _offer?.Connection) is { } named
            ? named + Environment.NewLine + IntakeText.CodeLine(result.Code, result.Detail)
            : IntakeText.CodeLine(result.Code, result.Detail);
        Mode = IntakeMode.Ended;
    }

    private void CancelRun()
    {
        _clock?.Dispose();
        _clock = null;
        _cts?.Cancel(); // the run ends on its own token and disposes it (Finish)
    }
}
