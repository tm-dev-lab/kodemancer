namespace Kodemancer.Presentation.Finish;

/// <summary>
/// M3-22i (gap5 FinalReportTryIt a, b, c): the words of the report's "Try it". The step titles, the "What to look at" sentence, the
/// usage line and the "why nothing" sentence are the planner's own words, checked by the final check; they are not here.
/// </summary>
public static partial class FinishText
{
    public const string TryItHeading = "Try it";
    public const string TryItFromReadme = "how to run it, from the project's README · checked on the finished work";
    public const string TryItPart = "a part to use in your code · checked on the finished work";
    public const string TryItChecked = "checked on the finished work";

    public const string WhatToLookAt = "What to look at";
    public const string AnExampleRequest = "An example request";
    public const string WhereItIs = "Where it is";
    public const string HowToUseIt = "How to use it";
    public const string RunItsTests = "Run its tests";
    public const string TheProof = "The proof, if you want to see it pass";
    public const string FromDeliveredFiles = "From the delivered files: the function and its tests";
    public const string NeverRunsHere = "Kodemancer never runs these from here. Paste them in a terminal opened in the project folder.";
    public const string OpenProjectFolder = "Open the project folder";

    /// <summary>
    /// The note under a step whose command is one the final check ran and passed on the finished work. TO CONFIRM WITH THE
    /// OWNER: the frame's "6 groups" is not said, since the app does not count test groups.
    /// </summary>
    public const string SameTestsPassed = "The same tests Kodemancer ran, all passing.";

    /// <summary>Said when "Open README.md" could not open the file (no app for it).</summary>
    public const string FileNotOpened = "The file could not be opened. It is in the project folder.";

    /// <summary>Narrator's name of a step row: "Step 2 of 3, Start the shop: npm start".</summary>
    public static string StepName(int number, int count, string label, string command) =>
        "Step " + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + " of " + count.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ", " + label + ": " + command;

    /// <summary>"From README.md › Running the shop", or "From README.md" without a section.</summary>
    public static string FromSource(string file, string? section) => "From " + file + (section is null ? string.Empty : " › " + section);

    /// <summary>"Open README.md", "Open cost.ts": the file's own name.</summary>
    public static string OpenFile(string path) => "Open " + Path.GetFileName(path.Replace('\\', '/').TrimEnd('/'));

    /// <summary>"Nothing to run: an internal change in the order code".</summary>
    public static string NothingToRun(string area) => "Nothing to run: an internal change in " + area;

    /// <summary>Copy's Narrator name for a step: "Copy the command to start the shop" (built from the planner's step title).</summary>
    public static string CopyStep(string label) =>
        "Copy the command to " + (label.Length > 1 && char.IsUpper(label[0]) && !char.IsUpper(label[1]) ? char.ToLowerInvariant(label[0]) + label[1..] : label);

    // TO CONFIRM WITH THE OWNER: the frame says "Copy the shop's address"; the app has no name for the product, so it says "the address".
    public const string CopyAddress = "Copy the address";
    public const string CopyRequest = "Copy the example request";
    public const string CopyUsage = "Copy the line that uses it";
    public const string CopyTests = "Copy the command to run its tests";
    public const string CopyProof = "Copy the proof command";
}
