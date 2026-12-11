using System.Globalization;

namespace Kodemancer.Presentation.Review;

/// <summary>
/// M3-12: every word the Review page shows, as <c>docs/design/mockups/main/Review.png</c> draws it (its HTML in
/// <c>main/src/Review.dc.html</c>), its states from <c>gap2/StatesA.png</c>, and, behind "Show details", what the approved frame
/// 3 (<c>3-review.png</c>) put on the main path (owner, "Simple first frames": models, tries, commits and commands only behind
/// details). Plain words (principle 10): no codes in a sentence; codes sit behind "Show details".
/// </summary>
public static class ReviewText
{
    public const string Title = "Review";

    // Header (main/Review).
    public const string OpenInEditor = "Open in editor";
    public const string AddedByItself = "Tested and approved · added to the feature by itself";
    public const string AddedAfterYou = "Tested and approved · added to the feature after you accepted it";
    public const string WaitsForYou = "Tested and approved · waits for you to accept it";
    public const string BeingAdded = "Tested and approved · being added to the feature";

    // Verdict.
    public const string VerdictDetails = "Show details · tries, reviewer, commits";
    public const string HideDetails = "Hide details";
    public const string FirstTryTurnedDown = "The first try was turned down.";
    public const string EarlierTriesTurnedDown = "An earlier try was turned down.";
    public const string TheReviewerFound = "The reviewer found:";
    public const string TurnedDownWord = "Turned down";
    public const string ReplacedWord = "Replaced by the next try";
    public const string ApprovedWord = "Approved";
    public const string FixedAlongTheWay = "Fixed along the way";
    public const string NotesNotBlocking = "Notes, not blocking";
    public const string CopyCommit = "Copy commit";
    public const string CommitCopied = "Copied";

    // What changed.
    public const string WhatChanged = "What changed";
    public const string ShowChanges = "Show the changes";
    public const string HideChanges = "Hide the changes";
    public const string SideBySide = "Side by side";
    public const string OneColumn = "One column";
    public const string LoadingChanges = "Loading what changed";
    public const string ChangesNotShown = "The changes could not be shown";
    public const string ChangesNotShownBody = "Git could not read them. The test results and the review are still shown; only the list of changes is missing.";
    public const string TryAgain = "Try again";
    public const string ShowDetails = "Show details";
    public const string NoFileChanges = "No file changes were found for this task.";
    public const string NotText = "This file is not text, so it is not shown here.";
    public const string OnlySettingsChanged = "Only this file's name or settings changed, not its text.";

    // Proof (main/Review).
    public const string Proof = "Proof";
    public const string ProvenDelivered = "Proven · delivered";
    public const string ProvenWaiting = "Proven · waits for you";
    public const string Proven = "Proven";
    public const string WhatWasProven = "What was proven";
    public const string CheckedByHand = "for you to check by hand";
    public const string SameCode = "The code that was tested is exactly the code that was reviewed.";
    public const string DifferentCode = "The code that was tested is not the code that was reviewed.";
    public const string TestsPassedNoCount = "Kodemancer ran the tests itself: they passed.";
    public const string NoReceipt = "No receipt was saved with this task, so its test results cannot be shown.";
    public const string ReceiptUnreadable = "This task's receipt could not be read, so its test results cannot be shown.";
    public const string ProofDetails = "Show details · commands, output and commits";
    public const string CostOfTask = "cost of this task";
    public const string TestedCommit = "Tested commit";
    public const string ReviewedCommit = "Reviewed commit";
    public const string SameCommit = "same commit";
    public const string NoOutput = "No output.";
    public const string ResultsAfterDelivery = "Each command's output is kept in the receipt once the task is delivered.";

    // Supervised (frame 3's bar, in plain words).
    public const string SupervisedLine = "Waiting for you: accept it to add it to the feature, or send it back with a note.";
    public const string AcceptAndDeliver = "Accept and deliver";
    public const string RetryWithNote = "Retry with a note";
    public const string NoteHeading = "Your note for the next try";
    public const string NoteHint = "This counts as a new try. Everything so far is kept, and the note is saved with the task.";
    public const string Cancel = "Cancel";
    public const string SendBack = "Try again";
    public const string Accepted = "Accepted. It is added to the feature as the feature goes on.";
    public const string SentBack = "Sent back with your note. The next try starts as the feature goes on.";
    public const string AnswerNotSaved = "Your answer was not saved. Nothing was changed.";

    // Open in editor.
    public const string NotInFolderYet = "This version is not in your project folder yet. It arrives there when the feature is put on your branch.";
    public const string CouldNotOpen = "Windows could not open this file.";
    public const string CouldNotCheck = "Could not check whether this version is in your project folder, so nothing was opened.";

    // Page states (gap2/StatesA).
    public const string NothingToReview = "Nothing to review yet";
    public const string NothingToReviewBody = "Finished work shows up here, with what changed and how it was tested.";
    public const string OpenTheBoard = "Open the board";
    public const string Loading = "Opening this task";
    public const string TaskNotShown = "This task could not be shown";
    public const string TaskNotShownBody = "Its files could not be read. Nothing was changed.";

    /// <summary>"Export invoices as CSV › Task 3 of 5".</summary>
    public static string Crumb(string feature, int number, int count) => $"{feature} › Task {N(number)} of {N(count)}";

    /// <summary>"A second AI approved this on the second try".</summary>
    public static string Verdict(int tries) =>
        tries <= 5 ? $"A second AI approved this on the {Ordinal(tries)} try" : $"A second AI approved this after {N(tries)} tries";

    /// <summary>"One note, not blocking:" / "2 notes, not blocking. The first:".</summary>
    public static string Notes(int count) => count == 1 ? "One note, not blocking:" : $"{N(count)} notes, not blocking. The first:";

    /// <summary>Text quoted from the reviewer, in curly quotes as drawn.</summary>
    public static string Quote(string text) => "“" + text.Trim() + "”";

    /// <summary>"Built by gpt-5 (OpenAI) · reviewed by claude-opus-4-5 (Anthropic)"; unknown parts are left out.</summary>
    public static string Models(string? builder, string? builderLab, string? reviewer, string? reviewerLab)
    {
        static string? Part(string word, string? model, string? lab) =>
            model is null ? null : lab is null ? $"{word} {model}" : $"{word} {model} ({Lab(lab)})";
        return string.Join(" · ", new[] { Part("Built by", builder, builderLab), Part("reviewed by", reviewer, reviewerLab) }.OfType<string>());
    }

    /// <summary>A canonical lab's name as people write it ("anthropic" → "Anthropic"); the id itself when not listed.</summary>
    public static string Lab(string lab) => lab switch
    {
        "openai" => "OpenAI",
        "xai" => "xAI",
        "deepseek" => "DeepSeek",
        "zhipu" => "Zhipu AI",
        _ => lab.Length == 0 ? lab : char.ToUpperInvariant(lab[0]) + lab[1..],
    };

    /// <summary>"Try 2" (the timeline's row).</summary>
    public static string Try(int number) => "Try " + N(number);

    /// <summary>"2 tries" / "1 try" (the proof footer).</summary>
    public static string Tries(int count) => count == 1 ? "1 try" : N(count) + " tries";

    /// <summary>"Kodemancer ran the tests itself: 2 checks passed."</summary>
    public static string ChecksPassed(int count) => $"Kodemancer ran the tests itself: {N(count)} {(count == 1 ? "check" : "checks")} passed.";

    /// <summary>"Kodemancer ran the tests itself: 1 of 2 checks did not pass." (a receipt never holds that for an approved task).</summary>
    public static string ChecksFailed(int failed, int count) => $"Kodemancer ran the tests itself: {N(failed)} of {N(count)} checks did not pass.";

    /// <summary>"3 files · +84 −21" (the minus is U+2212, as drawn).</summary>
    public static string Counts(int files, int added, int deleted) =>
        $"{N(files)} {(files == 1 ? "file" : "files")} · +{N(added)} −{N(deleted)}";

    public static string Added(int n) => "+" + N(n);

    public static string Deleted(int n) => "−" + N(n);

    /// <summary>A file too large for the line-by-line view.</summary>
    public static string TooLarge(int lines) => $"This file changed in {N(lines)} lines, too many to show here. Open it in your editor to read it.";

    /// <summary>Files past the list's limit.</summary>
    public static string MoreFiles(int hidden, int shown) => $"{N(hidden)} more {(hidden == 1 ? "file" : "files")} changed; only the first {N(shown)} are listed.";

    /// <summary>"exit 0", or "timed out".</summary>
    public static string Exit(int? code, bool timedOut) => timedOut ? "timed out" : code is { } c ? "exit " + N(c) : "did not finish";

    /// <summary>"2.4 s" (one decimal), "61 ms" below a second.</summary>
    public static string Duration(long ms) => ms < 1000 ? N((int)ms) + " ms" : (ms / 1000d).ToString("0.0", CultureInfo.InvariantCulture) + " s";

    /// <summary>"Delivered c52e9f0 to kodemancer/012 at 14:07, no click needed" (frame 3's Delivered tile, in details).</summary>
    public static string DeliveredLine(string shortSha, string branch, string when, bool byItself) =>
        $"Delivered {shortSha} to {branch} {when}, {(byItself ? "no click needed" : "after you accepted it")}";

    /// <summary>"at 14:07" today, else "on 9 Dec at 14:07".</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now) => at.Date == now.Date
        ? "at " + at.ToString("HH:mm", CultureInfo.InvariantCulture)
        : "on " + at.ToString("d MMM", CultureInfo.InvariantCulture) + " at " + at.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Narrator's name for a file button: "src/export/stream.ts, 17 lines added, 4 removed".</summary>
    public static string FileName(string path, int added, int deleted, bool allowed = false) =>
        $"{path}, {N(added)} lines added, {N(deleted)} removed" + (allowed ? ", allowed by you" : string.Empty);

    /// <summary>M3-34: a file outside the task's plan that the person allowed for it.</summary>
    public const string AllowedByYou = "Allowed by you";

    private static string Ordinal(int n) => n switch
    {
        1 => "first",
        2 => "second",
        3 => "third",
        4 => "fourth",
        _ => "fifth",
    };

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
}
