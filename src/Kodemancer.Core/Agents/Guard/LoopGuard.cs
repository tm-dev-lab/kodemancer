using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents.Guard;

/// <summary>What the guard says about one call: notes to append to its result, and a stop.</summary>
/// <param name="Notes">Note texts, appended to the result after a blank line (LTP-020).</param>
/// <param name="NoteKinds">Kinds of the notes, for events: same_call, same_args, alternation, exploration, denials.</param>
/// <param name="Stop">Set when the session must end now (LTP-014, LTP-015, LTP-018).</param>
public sealed record GuardVerdict(IReadOnlyList<string> Notes, IReadOnlyList<string> NoteKinds, ExhaustionReason? Stop);

/// <summary>
/// Repetition and loop detectors of one session (LTP-012..LTP-019). Observes each executed call in
/// order with its full (uncut) result. Notes never stop the session; stops are typed (LTP-002).
/// </summary>
/// <param name="alternation">M1-17: LTP-016 detector on (a Nants-only extra).</param>
/// <param name="exploreStreak">M1-17: LTP-017 note on (a Nants-only extra).</param>
public sealed class LoopGuard(bool alternation = true, bool exploreStreak = true)
{
    public const int SameCallNoteAt = 3;
    public const int SameCallStopAt = 5;
    public const int SameArgsNoteAt = 4;
    public const int SameArgsStopAt = 6;
    public const int AlternationWindow = 6;
    public const int ExplorationStreak = 10;
    public const int DenialNoteAt = 3;
    public const int DenialStopAt = 5;

    /// <summary>LTP-019: a repetition signal counts for the early stop only within this many steps.</summary>
    public const int SignalWindowSteps = 20;

    private readonly Dictionary<string, int> _full = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _editArgs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _exploreArgs = new(StringComparer.Ordinal);
    private readonly List<string> _window = [];
    private int _exploreStreak;
    private int? _lastSignalStep;

    /// <summary>LTP-018: permission denials counted by type in this session.</summary>
    public int Denials { get; private set; }

    /// <summary>Observes one executed call at <paramref name="step"/> (1-based model request number).</summary>
    public GuardVerdict Observe(string name, string argumentsJson, string result, bool permissionDenied, int step)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(result);
        var notes = new List<string>();
        var kinds = new List<string>();
        ExhaustionReason? stop = null;
        var kind = ToolKinds.Of(name);
        var argsSig = CallSignature.Args(name, argumentsJson);
        var fullSig = CallSignature.Full(name, argumentsJson, result);

        // LTP-014: same call, same result, any tool.
        var full = Bump(_full, fullSig);
        if (full >= SameCallStopAt)
        {
            stop = new ExhaustionReason.Repeated();
        }
        else if (full == SameCallNoteAt)
        {
            Note(notes, kinds, LoopMessages.SameCallNote, "same_call", step);
        }

        // LTP-015: Explore/Edit by arguments alone; Explore counts reset after an Edit or Act.
        if (kind is ToolKind.Edit or ToolKind.Act)
        {
            _exploreArgs.Clear();
        }
        if (kind is ToolKind.Explore or ToolKind.Edit)
        {
            var args = Bump(kind == ToolKind.Edit ? _editArgs : _exploreArgs, argsSig);
            if (args >= SameArgsStopAt)
            {
                stop ??= new ExhaustionReason.Repeated();
            }
            else if (args == SameArgsNoteAt)
            {
                Note(notes, kinds, LoopMessages.SameArgsNote, "same_args", step);
            }
        }

        // LTP-016: A,B,A,B,A,B over the last 6 signatures; Act/Other use the full signature.
        if (alternation)
        {
            ObserveAlternation(kind, argsSig, fullSig, notes, kinds, step);
        }

        // LTP-017: long exploration without action; never stops, not a repetition signal.
        if (kind == ToolKind.Explore)
        {
            if (++_exploreStreak >= ExplorationStreak)
            {
                if (exploreStreak)
                {
                    notes.Add(LoopMessages.ExplorationNote);
                    kinds.Add("exploration");
                }
                _exploreStreak = 0;
            }
        }
        else if (kind is ToolKind.Edit or ToolKind.Act)
        {
            _exploreStreak = 0;
        }

        // LTP-018: denials by type, never by text.
        if (permissionDenied)
        {
            Denials++;
            if (Denials >= DenialStopAt)
            {
                stop ??= new ExhaustionReason.Denials();
            }
            else if (Denials == DenialNoteAt)
            {
                notes.Add(LoopMessages.DenialNote);
                kinds.Add("denials");
            }
        }
        return new GuardVerdict(notes, kinds, stop);
    }

    /// <summary>
    /// LTP-019: after a tool step, stop as Stalled from 2/3 of the ceiling when a repetition note
    /// (LTP-014/015/016) fired within the last 20 steps.
    /// </summary>
    public bool ShouldStall(int step, int maxSteps) =>
        step * 3 >= maxSteps * 2 && _lastSignalStep is { } at && step - at <= SignalWindowSteps;

    private void ObserveAlternation(ToolKind kind, string argsSig, string fullSig, List<string> notes, List<string> kinds, int step)
    {
        _window.Add(kind is ToolKind.Explore or ToolKind.Edit ? argsSig : fullSig);
        if (_window.Count > AlternationWindow)
        {
            _window.RemoveAt(0);
        }
        if (IsAlternation(_window))
        {
            Note(notes, kinds, LoopMessages.AlternationNote, "alternation", step);
            _window.Clear();
        }
    }

    private void Note(List<string> notes, List<string> kinds, string text, string kind, int step)
    {
        notes.Add(text);
        kinds.Add(kind);
        _lastSignalStep = step;
    }

    private static int Bump(Dictionary<string, int> counts, string key)
    {
        var n = counts.GetValueOrDefault(key) + 1;
        counts[key] = n;
        return n;
    }

    private static bool IsAlternation(List<string> w) =>
        w.Count == AlternationWindow
        && w[0] != w[1]
        && w[0] == w[2] && w[2] == w[4]
        && w[1] == w[3] && w[3] == w[5];
}
