using System.Globalization;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Shell;

public enum ThemeChoice
{
    Dark,
    Light,
    System,
}

/// <summary>
/// M3-05: the app's command line. A plain argument is a project folder to open at start. The other options are for the
/// UI-test harness (screenshot mode and scene control) and are harmless for a user: they never write outside
/// <see cref="DataDir"/>.
/// </summary>
/// <param name="Path">A folder to open at start, or null for first run.</param>
/// <param name="Theme">Overrides the saved theme for this run.</param>
/// <param name="DataDir">Where recent projects and preferences live; null is the user's local app data.</param>
/// <param name="Screenshot">Solid <c>background</c> instead of Mica, so captures are deterministic (M3-01 e).</param>
/// <param name="ClientSize">Client area in pixels to size the window to (screenshots).</param>
/// <param name="Now">The clock the shell formats dates with ("Today 14:02").</param>
/// <param name="HoldLoading">The Board stays in its loading state (S5 capture).</param>
/// <param name="ReportFile">Where the app writes the scene report (theme, backdrop, window, motion settings).</param>
/// <param name="SpendCapUsd">The feature's cap until M3-07 reads it from the run (a run setting, not on disk).</param>
/// <param name="SettingsScene">M3-15 scenes: <c>ok</c>, <c>refused</c>, <c>unreachable</c> or <c>credit</c>: Settings keeps keys in memory, the
/// catalog offline and answers every Test with that word (never a provider, never Credential Manager).</param>
/// <param name="PlannerScript">M3-14 scenes: <c>hold</c> or <c>busy</c> puts a <see cref="ScriptedPlanner"/> behind the Conversation (never a real model).</param>
/// <param name="Runs">M3-28 scenes: <c>off</c> hosts no run (the Board follows the files only); <c>hold</c> builds with the simulated model
/// of <see cref="Session.SimulatedRuns"/>, which holds every call (never a provider, never Credential Manager); M3-10's <c>ask</c> and
/// <c>ask-composite</c> have it ask for one command first (nothing runs). Null is the real
/// run, except in screenshot mode, where it is <c>off</c>, so no scene can start a real one.</param>
/// <param name="LiveMotion">M3-16: screenshot mode with its motion kept (the solid backdrop stays): the harness captures after the moments
/// played, so a reduced (CI's default) or full-motion run proves nothing is left mid-way or invisible.</param>
/// <param name="IntakeScript">M3-23 scenes: <c>hold</c> or <c>none</c> puts a <see cref="Intake.ScriptedIntake"/> behind the Board's
/// project analysis (a fixed price list, never a model). Null is the real one, except in screenshot mode, where it is <c>hold</c>.</param>
public sealed record LaunchOptions(
    string? Path,
    ThemeChoice? Theme,
    string? DataDir,
    bool Screenshot,
    (int Width, int Height)? ClientSize,
    DateTimeOffset? Now,
    bool HoldLoading,
    bool? ReducedMotion,
    string? ReportFile,
    decimal? SpendCapUsd,
    string? PlannerScript = null,
    string? SettingsScene = null,
    string? Runs = null,
    string? IntakeScript = null,
    bool LiveMotion = false,
    string? Ending = null,
    string? Working = null)
{
    /// <summary>
    /// M3-22j scenes: <c>--working builder|reviewer|testing</c> tells the Board who works on the task in flight, as a hosted run's
    /// events would (a fixed model, effort, skill and steps; no run, no model).
    /// </summary>
    public static bool IsSceneWorking(string? value) => value is "builder" or "reviewer" or "testing";

    /// <summary>
    /// M3-22h scenes: <c>--ending delivered|gap|held|waits</c> raises that ending for the followed feature, as if its run had just
    /// ended (the state files are the fixture's; no run). Plain: raised the first time the person leaves the Board (the banner on
    /// another page); with <c>@board</c>: raised once the Board shows the project (the report opens by itself).
    /// </summary>
    public static bool IsSceneEnding(string? value)
    {
        var parts = value?.Split('@');
        return parts is { Length: 1 or 2 } && (parts.Length == 1 || parts[1] == "board") && parts[0] is "delivered" or "gap" or "held" or "waits";
    }

    /// <summary>The intake in force: <see cref="IntakeScript"/>, or <c>hold</c> in screenshot mode; null is the real one.</summary>
    public string? IntakeInForce => IntakeScript ?? (Screenshot ? Intake.ScriptedIntake.Hold : null);

    /// <summary>The run hosting in force: <see cref="Runs"/>, or <c>off</c> in screenshot mode when none was given; null is the real one.</summary>
    public string? RunsInForce => Runs ?? (Screenshot ? Session.SimulatedRuns.Off : null);

    public static readonly LaunchOptions Default = new(null, null, null, false, null, null, false, null, null, null);

    public static Result<LaunchOptions, PresentationError> Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var o = Default;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Count ? args[++i] : null;
            PresentationError Bad(string detail) => new(LaunchCodes.InvalidArgument, $"{a}: {detail}");
            switch (a)
            {
                case "--screenshot":
                    o = o with { Screenshot = true };
                    break;
                case "--hold-loading":
                    o = o with { HoldLoading = true };
                    break;
                case "--live-motion":
                    o = o with { LiveMotion = true };
                    break;
                case "--reduced-motion":
                    o = o with { ReducedMotion = true };
                    break;
                case "--theme":
                    var theme = Next();
                    if (!Enum.TryParse<ThemeChoice>(theme, ignoreCase: true, out var t) || !Enum.IsDefined(t) || int.TryParse(theme, out _))
                        return Bad("expected dark, light or system");
                    o = o with { Theme = t };
                    break;
                case "--data-dir":
                    if (Next() is not { Length: > 0 } dir)
                        return Bad("expected a folder");
                    o = o with { DataDir = dir };
                    break;
                case "--report":
                    if (Next() is not { Length: > 0 } report)
                        return Bad("expected a file");
                    o = o with { ReportFile = report };
                    break;
                case "--client-size":
                    if (ParseSize(Next()) is not { } size)
                        return Bad("expected WIDTHxHEIGHT");
                    o = o with { ClientSize = size };
                    break;
                case "--now":
                    if (!DateTimeOffset.TryParse(Next(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var now))
                        return Bad("expected an ISO 8601 time");
                    o = o with { Now = now };
                    break;
                case "--spend-cap":
                    if (!decimal.TryParse(Next(), NumberStyles.Number, CultureInfo.InvariantCulture, out var cap) || cap <= 0)
                        return Bad("expected a positive amount");
                    o = o with { SpendCapUsd = cap };
                    break;
                case "--planner":
                    var script = Next();
                    if (!ScriptedPlanner.IsKnown(script))
                        return Bad("expected hold or busy");
                    o = o with { PlannerScript = script };
                    break;
                case "--settings-scene":
                    var answer = Next();
                    if (!Settings.SettingsServices.IsSceneAnswer(answer))
                        return Bad("expected ok, refused, unreachable or credit");
                    o = o with { SettingsScene = answer };
                    break;
                case "--runs":
                    var runs = Next();
                    if (!Session.SimulatedRuns.IsKnown(runs))
                        return Bad("expected off, hold, ask or ask-composite");
                    o = o with { Runs = runs };
                    break;
                case "--ending":
                    var ending = Next();
                    if (!IsSceneEnding(ending))
                        return Bad("expected delivered, gap, held or waits, optionally with @board");
                    o = o with { Ending = ending };
                    break;
                case "--working":
                    var working = Next();
                    if (!IsSceneWorking(working))
                        return Bad("expected builder, reviewer or testing");
                    o = o with { Working = working };
                    break;
                case "--intake":
                    var intake = Next();
                    if (!Intake.ScriptedIntake.IsKnown(intake))
                        return Bad("expected hold or none");
                    o = o with { IntakeScript = intake };
                    break;
                default:
                    if (a.StartsWith("--", StringComparison.Ordinal))
                        return Bad("unknown option");
                    if (o.Path is not null)
                        return Bad("only one folder can be opened");
                    o = o with { Path = a };
                    break;
            }
        }
        // Review note 4: the scene switches simulate a model or a key test; they never change a user's own data folder.
        if (!o.Screenshot && o.DataDir is null && SceneOnly(o) is { } option)
            return new PresentationError(LaunchCodes.InvalidArgument, $"{option}: only with --screenshot or --data-dir (UI scenes)");
        return o;
    }

    private static string? SceneOnly(LaunchOptions o) =>
        Session.SimulatedRuns.IsSimulated(o.Runs) ? "--runs " + o.Runs
        : o.PlannerScript is not null ? "--planner"
        : o.SettingsScene is not null ? "--settings-scene"
        : o.IntakeScript is not null ? "--intake"
        : o.Ending is not null ? "--ending"
        : o.Working is not null ? "--working"
        : null;

    private static (int, int)? ParseSize(string? text)
    {
        var parts = text?.Split('x', 'X');
        return parts is [var w, var h]
               && int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out var width)
               && int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var height)
               && width >= 320 && height >= 240
            ? (width, height)
            : null;
    }
}

public static class LaunchCodes
{
    public const string InvalidArgument = "invalid_argument";
}
