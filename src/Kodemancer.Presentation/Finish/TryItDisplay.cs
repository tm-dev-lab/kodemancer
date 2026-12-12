using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Finish;

/// <summary>One numbered step of "Try it": the planner's title, the exact command, the note under it, and Copy's Narrator name.</summary>
public sealed record TryItStepRow(int Number, string Label, string Command, string Note, string CopyName)
{
    public bool HasNote => Note.Length > 0;
}

/// <summary>One copyable line of a box ("What to look at"'s address, "An example request"'s command, the usage, the proof).</summary>
public sealed record TryItLine(string Title, string Text, string Command, string CopyName)
{
    public bool HasText => Text.Length > 0;
}

/// <summary>
/// M3-22i (gap5 FinalReportTryIt a, b, c): the report's "Try it" as drawn, from the try-it the final check confirmed and saved.
/// Only commands it found in the project are here (owner: the final check "corrects or drops"); the app never runs them from this page.
/// </summary>
/// <param name="OpenPath">The project file "Open README.md" or "Open cost.ts" opens (relative to the project); null without one.</param>
public sealed record TryItSection(
    TryItKind Kind,
    string Caption,
    IReadOnlyList<TryItStepRow> Steps,
    TryItLine? LookAt,
    TryItLine? Request,
    IReadOnlyList<TextPart> Where,
    TryItLine? Usage,
    TryItLine? Proof,
    string NothingTitle,
    IReadOnlyList<TextPart> NothingBody,
    string SourceLine,
    string? OpenPath)
{
    public string OpenLabel => OpenPath is null ? string.Empty : FinishText.OpenFile(OpenPath);

    public bool IsRun => Kind == TryItKind.Run;

    public bool IsLibrary => Kind == TryItKind.Library;

    public bool IsNothing => Kind == TryItKind.None;
}

public static class TryItDisplay
{
    /// <summary>
    /// The section, or null: shown only for a feature whose final check passed and whose work is in the person's project, with
    /// something confirmed (a check that could not run, a failed one or a plan without try-it shows no section). Never the
    /// planner's unconfirmed text.
    /// </summary>
    public static TryItSection? Section(FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Final is not { Status: FinalVerificationStatus.Passed, TryIt: { } t } final || !FinalJudgement.OnBranch(facts))
            return null;
        var ran = final.Proofs.Where(p => p.ExitCode == 0 && !p.TimedOut).Select(p => TryItCheck.Normalize(p.Command)).ToHashSet(StringComparer.Ordinal);
        string Note(TryItStep s) => s.Note ?? (ran.Contains(TryItCheck.Normalize(s.Command)) ? FinishText.SameTestsPassed : string.Empty);
        var steps = t.Steps.Select((s, i) => new TryItStepRow(i + 1, s.Label, s.Command, Note(s), FinishText.CopyStep(s.Label))).ToList();
        var lookAt = t.LookAt is { } l ? new TryItLine(FinishText.WhatToLookAt, l.Text, l.Address ?? string.Empty, FinishText.CopyAddress) : null;
        var request = t.Request is { } q ? new TryItLine(FinishText.AnExampleRequest, q.Text, q.Command, FinishText.CopyRequest) : null;
        IReadOnlyList<TextPart> where = t.Where is { } w
            ? [new TextPart(w.Path, TextPartStyle.Code), new TextPart(" · ", TextPartStyle.Plain), .. PlanTryIt.Split(w.Text)]
            : [];
        var usage = t.Usage is { } u ? new TryItLine(FinishText.HowToUseIt, string.Empty, u, FinishText.CopyUsage) : null;
        var proof = t.ProofCommand is { } p
            ? new TryItLine(t.Kind == TryItKind.None ? FinishText.TheProof : FinishText.RunItsTests, string.Empty, p,
                t.Kind == TryItKind.None ? FinishText.CopyProof : FinishText.CopyTests)
            : null;
        var (sourceLine, open) = t.Kind switch
        {
            TryItKind.Library when t.Where is { } part => (FinishText.FromDeliveredFiles, part.Path),
            TryItKind.Run when t.Source is { } s => (FinishText.FromSource(s.File, s.Section), s.File),
            _ => (string.Empty, (string?)null),
        };
        return new TryItSection(t.Kind, Caption(t), steps, lookAt, request, where, usage, proof,
            t.Kind == TryItKind.None ? FinishText.NothingToRun(t.Area ?? string.Empty) : string.Empty,
            t.WhyNothing is { } why ? PlanTryIt.Split(why) : [], sourceLine, open);
    }

    /// <summary>The muted caption beside "Try it": where it came from (a), a part (b), or only that it was checked (c).</summary>
    private static string Caption(TryItPlan t) => t.Kind switch
    {
        TryItKind.Run when t.Source is { } s && Path.GetFileName(s.File).StartsWith("README", StringComparison.OrdinalIgnoreCase) => FinishText.TryItFromReadme,
        TryItKind.Library => FinishText.TryItPart,
        _ => FinishText.TryItChecked,
    };

    /// <summary>The same section in the saved report (Markdown), commands in code spans; nothing when there is no section.</summary>
    public static string Markdown(TryItSection? section)
    {
        if (section is null)
            return string.Empty;
        var md = new System.Text.StringBuilder();
        md.Append("## ").Append(FinishText.TryItHeading).AppendLine().AppendLine().Append('_').Append(section.Caption).AppendLine("_").AppendLine();
        if (section.IsNothing)
        {
            md.Append("**").Append(section.NothingTitle).AppendLine("**").AppendLine();
            if (section.NothingBody.Count > 0)
                md.AppendLine(Words(section.NothingBody)).AppendLine();
        }
        foreach (var step in section.Steps)
        {
            md.Append(step.Number).Append(". ").Append(step.Label).Append(": `").Append(step.Command).AppendLine("`");
            if (step.HasNote)
                md.Append("   ").AppendLine(step.Note);
        }
        if (section.Where.Count > 0)
            md.AppendLine().Append(FinishText.WhereItIs).Append(": ").AppendLine(Words(section.Where));
        foreach (var line in new[] { section.LookAt, section.Request, section.Usage, section.Proof }.OfType<TryItLine>())
        {
            md.AppendLine().Append(line.Title).Append(':');
            if (line.HasText)
                md.Append(' ').Append(line.Text);
            if (line.Command.Length > 0)
                md.Append(" `").Append(line.Command).Append('`');
            md.AppendLine();
        }
        if (section.SourceLine.Length > 0)
            md.AppendLine().AppendLine(section.SourceLine);
        md.AppendLine().AppendLine(FinishText.NeverRunsHere).AppendLine();
        return md.ToString();
    }

    private static string Words(IReadOnlyList<TextPart> parts) =>
        string.Concat(parts.Select(p => p.Style == TextPartStyle.Code ? "`" + p.Text + "`" : p.Text));
}
