using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Presentation.Finish;

/// <summary>Why the user's branch was left as it was (or, M3-13, held), in plain words (main/Handoff's dashed cell, gap2/StatesB's delivery error).</summary>
/// <param name="Title">One plain sentence: what happened.</param>
/// <param name="Body">Why, and what is kept safe.</param>
/// <param name="Action">What the person does next; the files to move follow it when there are any.</param>
/// <param name="Safe">The work is safe on its own branch and nothing in the folder changed (false after a checkout that stopped part-way).</param>
public sealed record HandoffReason(string Title, string Body, string Action, bool Safe);

/// <summary>
/// M3-13: the reason main was left as it was, from the hand-off's code and facts (<see cref="HandoffState"/>), never from its
/// detail text, which is for the command line (and which suggests a stash for uncommitted changes: the app never does).
/// </summary>
public static class HandoffText
{
    public static HandoffReason Reason(HandoffState handoff, string branch)
    {
        ArgumentNullException.ThrowIfNull(handoff);
        ArgumentNullException.ThrowIfNull(branch);
        // F-03: "nothing in your folder changed" only when no file was updated before the hand-off stopped.
        var safe = !handoff.FilesApplied;
        var hasCommand = handoff.Command is not null;
        var bringIn = hasCommand
            ? "Bring the finished work in yourself with the command in the details, or check again."
            : $"Switch to {branch} and bring the finished work in yourself (the branch name is in the details), or check again.";
        var inTheWay = Math.Max(handoff.InTheWayCount, handoff.InTheWay.Count);
        return handoff.Code switch
        {
            HandoffCodes.HeldNotProven or HandoffCodes.HeldNotChecked => new(FinishText.HeldTitle(branch),
                FinishText.HeldBody(branch, handoff.Code == HandoffCodes.HeldNotChecked), FinishText.HeldAction(branch, hasCommand), true),
            HandoffCodes.FilesInTheWay => new(LeftAsItWas(branch), InTheWayBody(inTheWay), MoveThem(inTheWay, handoff.InTheWay.Count), safe),
            HandoffCodes.CheckoutDirty => new(LeftAsItWas(branch),
                $"Your project folder has changes to {branch} that are not committed yet. Kodemancer does not overwrite your changes.",
                "Commit your changes in your usual tool, then check again.", safe),
            HandoffCodes.BaseMoved when handoff.FilesApplied => new($"{Cap(branch)} changed during the final check",
                $"Your files already show the finished work, but someone added work to {branch} meanwhile, so it was not moved. Nothing of yours was overwritten.",
                bringIn, false),
            HandoffCodes.BaseMoved => new($"{Cap(branch)} changed during the final check",
                $"Someone added work to {branch} meanwhile, so the feature was not put on it. The finished work is kept safe.", bringIn, safe),
            HandoffCodes.NotFastForward => new($"{Cap(branch)} and the finished work went separate ways",
                $"{Cap(branch)} has work the feature did not start from, so Kodemancer did not move it. The finished work is kept safe.", bringIn, safe),
            HandoffCodes.BaseCheckedOut => new(LeftAsItWas(branch),
                $"{Cap(branch)} is busy in another working folder, or in the middle of a rebase there, so Kodemancer left it as it was.",
                "Finish what is going on there, then check again.", safe),
            HandoffCodes.BaseUnknown => new("Kodemancer does not know which branch to put it on",
                "No branch was checked out when the plan was approved. The finished work is kept safe on its own branch.",
                "Bring it into the branch you want; the branch name is in the details.", safe),
            HandoffCodes.CheckoutFailed => new(LeftAsItWas(branch),
                $"Updating your files stopped part-way, so {branch} was not moved. Nothing of yours was overwritten, but some files may already show the new work.",
                "Look at your project folder in your usual Git tool, then check again.", false),
            _ when handoff.FilesApplied => new(LeftAsItWas(branch),
                $"Your files already show the finished work, but Git could not move {branch}. Nothing of yours was overwritten.",
                "Look at your project folder in your usual Git tool, then check again; the details say what Git reported.", false),
            _ => new(LeftAsItWas(branch), "Git could not move it. The finished work is kept safe on its own branch.",
                "Check again in a moment; the details say what Git reported.", safe),
        };
    }

    private static string LeftAsItWas(string branch) => $"Your {branch} branch was left as it was";

    /// <summary>Review round 1: an old state may name no count; then no number is said ("0 files" would be untrue).</summary>
    private static string InTheWayBody(int count) => count switch
    {
        0 => "Files in your project folder are in the way: the delivered work adds the same files, and yours differ. Kodemancer does not overwrite or delete your files.",
        1 => "A file in your project folder is in the way: the delivered work adds the same file, and yours differs. Kodemancer does not overwrite or delete your files.",
        _ => $"{Cap(Number(count))} files in your project folder are in the way: the delivered work adds the same files, and yours differ. Kodemancer does not overwrite or delete your files.",
    };

    private static string MoveThem(int count, int named) => count switch
    {
        0 => "Move the files that are in the way out of the project folder, then check again.",
        1 => "Move this file out of the project folder, then check again:",
        _ when named < count => $"Move these {Number(count)} files out of the project folder, then check again. The first {named}:",
        _ => $"Move these {Number(count)} files out of the project folder, then check again:",
    };

    private static string Number(int n) => n switch
    {
        2 => "two",
        3 => "three",
        4 => "four",
        5 => "five",
        _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
