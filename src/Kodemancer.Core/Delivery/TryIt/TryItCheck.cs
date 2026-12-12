using System.Text;
using System.Text.RegularExpressions;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.TryIt;

/// <summary>M3-22i: what the final check kept of the planner's "How to try it", and what it changed (said as run warnings).</summary>
/// <param name="Confirmed">The field as confirmed on the finished work; null when nothing that can be tried is left.</param>
public sealed record TryItConfirmation(TryItPlan? Confirmed, IReadOnlyList<string> Dropped, IReadOnlyList<string> Replaced);

/// <summary>
/// M3-22i (owner: "the plan proposes, the final check confirms; it corrects or drops"): the planner's try-it checked against the
/// finished work, on the final check's clean copy of the integration tip, with no AI call. The app's own rule, the same for every
/// stack (principle 8: no manifest or build-file parser): a command is kept only when it is one the app itself ran and passed on
/// that copy (an approved setup or proof command), or when it is written as code (a fenced block line or an inline code span) in
/// the project's own guides: the guide the planner named (Markdown or text, never under .kodemancer/) and the Markdown files at the project's root. A command that is
/// not found is replaced by the one code line of the named guide section with the same action (<see cref="Action"/>) that is not used yet,
/// else dropped; never invented. An address is kept only when a guide names it; an example request only when a guide shows it
/// (owner answer 5). The part's file must be a regular file of the project with the named symbol in it. Files are read without
/// following links and never outside the copy. Pure apart from those reads; never throws on content.
/// </summary>
public static partial class TryItCheck
{
    /// <summary>A guide larger than this is not read (a generated file, not a guide).</summary>
    public const int MaxGuideBytes = 512 * 1024;

    public static TryItConfirmation Confirm(TryItPlan plan, string worktree, IReadOnlyCollection<string> ran)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrEmpty(worktree);
        ArgumentNullException.ThrowIfNull(ran);
        var guides = Guides(worktree, plan.Source?.File);
        var code = guides.SelectMany(g => CodeLines(g.Text)).Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var proven = ran.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        bool Found(string command) => proven.Contains(Normalize(command)) || code.Contains(Normalize(command));
        var dropped = new List<string>();
        var replaced = new List<string>();

        var source = plan.Source;
        var sourceText = source is null ? null : guides.FirstOrDefault(g => g.Path == source.File)?.Text;
        if (source is not null && sourceText is null)
        {
            dropped.Add($"source `{source.File}` (not a guide of the project)");
            source = null;
        }
        var sectionLines = source?.Section is { } name && sourceText is not null ? Section(sourceText, name) : null;
        if (source?.Section is { } missing && sectionLines is null)
        {
            dropped.Add($"source section `{missing}` (not in {source.File})");
            source = source with { Section = null };
        }
        var sectionCode = sectionLines is null ? [] : CodeLines(string.Join('\n', sectionLines)).Distinct(StringComparer.Ordinal).ToList();

        var steps = new List<TryItStep>();
        foreach (var step in plan.Steps)
        {
            if (Found(step.Command))
            {
                steps.Add(step);
                continue;
            }
            var used = plan.Steps.Select(s => Normalize(s.Command)).Concat(steps.Select(s => Normalize(s.Command))).ToHashSet(StringComparer.Ordinal);
            var action = Action(step.Command);
            var candidates = sectionCode.Where(c => Action(c) == action && !used.Contains(Normalize(c))).ToList();
            if (candidates.Count == 1)
            {
                replaced.Add($"step `{step.Label}`: `{step.Command}` became `{candidates[0]}` (from {source!.File})");
                steps.Add(step with { Command = candidates[0] });
            }
            else
                dropped.Add($"step `{step.Label}`: `{step.Command}` (not found in the project)");
        }

        var lookAt = plan.LookAt;
        if (lookAt?.Address is { } address && !guides.Any(g => g.Text.Contains(address, StringComparison.Ordinal)))
        {
            dropped.Add($"address `{address}` (no guide names it)");
            lookAt = lookAt with { Address = null };
        }
        var request = plan.Request;
        if (request is not null && !code.Contains(Normalize(request.Command)))
        {
            dropped.Add($"example request `{request.Command}` (no guide shows it)");
            request = null;
        }
        var proof = plan.ProofCommand;
        if (proof is not null && !Found(proof))
        {
            dropped.Add($"proof command `{proof}` (not found in the project)");
            proof = null;
        }
        var (where, usage) = (plan.Where, plan.Usage);
        if (where is not null && !HasSymbol(worktree, where))
        {
            dropped.Add($"`{where.Symbol}` in `{where.Path}` (not in the finished work)");
            (where, usage) = (null, null);
        }
        else if (where is not null && usage is not null && !usage.Contains(where.Symbol, StringComparison.Ordinal))
        {
            dropped.Add($"usage line `{usage}` (it does not use `{where.Symbol}`)");
            usage = null;
        }

        var confirmed = plan with { Steps = steps, LookAt = lookAt, Request = request, ProofCommand = proof, Where = where, Usage = usage, Source = source };
        var left = plan.Kind switch
        {
            TryItKind.Run => steps.Count > 0,
            TryItKind.Library => where is not null || proof is not null,
            _ => true,
        };
        return new TryItConfirmation(left ? confirmed : null, dropped, replaced);
    }

    /// <summary>Every text of the field through <paramref name="redact"/> (DLV-048: stored texts are redacted).</summary>
    public static TryItPlan Redacted(TryItPlan plan, Func<string, string> redact)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(redact);
        string? R(string? text) => text is null ? null : redact(text);
        return plan with
        {
            Summary = redact(plan.Summary),
            Steps = plan.Steps.Select(s => new TryItStep(redact(s.Label), redact(s.Command), R(s.Note))).ToList(),
            LookAt = plan.LookAt is { } l ? new TryItLookAt(redact(l.Text), R(l.Address)) : null,
            Request = plan.Request is { } q ? new TryItRequest(redact(q.Text), redact(q.Command)) : null,
            Where = plan.Where is { } w ? new TryItWhere(redact(w.Path), redact(w.Symbol), redact(w.Text)) : null,
            Usage = R(plan.Usage), Area = R(plan.Area), WhyNothing = R(plan.WhyNothing), ProofCommand = R(plan.ProofCommand),
            Source = plan.Source is { } s2 ? new TryItSource(redact(s2.File), R(s2.Section)) : null,
        };
    }

    /// <summary>
    /// A command as compared: spaces collapsed; a shell prompt in front of a doc's command (<c>$ </c>, <c>&gt; </c>, <c>% </c>,
    /// <c>PS&gt; </c>, <c>PS C:\app&gt; </c>) and a trailing comment (<c> # starts the server</c>) are not part of it.
    /// </summary>
    public static string Normalize(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var text = Spaces().Replace(command.Trim(), " ");
        text = Prompt().Replace(text, string.Empty, 1);
        var comment = text.IndexOf(" #", StringComparison.Ordinal);
        var quoted = comment > 0 && (text[..comment].Count(c => c == '"') % 2 == 1 || text[..comment].Count(c => c == '\'') % 2 == 1);
        return (comment > 0 && !quoted ? text[..comment] : text).Trim(); // a # inside quotes is text, not a comment
    }

    /// <summary>
    /// What a command does, for a correction (review F-02): the program and its first word, <c>run</c> folded in front of a script
    /// name (<c>npm start</c> and <c>npm run start</c> are the same action, <c>npm install</c> is not). A leading option keeps its
    /// value (<c>python -m http.server</c>). A step is corrected only to a command with the same action, else dropped.
    /// </summary>
    internal static string Action(string command)
    {
        var words = Normalize(command).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
            return words.Length == 0 ? string.Empty : words[0];
        if (words[1] is "run" or "run-script" && words.Length > 2 && !words[2].StartsWith('-'))
            return words[0] + " " + words[2];
        if (words[1].StartsWith('-'))
            return words[0] + " " + words[1] + (words.Length > 2 ? " " + words[2] : string.Empty);
        return words[0] + " " + words[1];
    }

    /// <summary>The lines of fenced blocks and the inline code spans of a Markdown text, each trimmed, empty ones left out.</summary>
    internal static IEnumerable<string> CodeLines(string markdown)
    {
        var fenced = false;
        var (blank, indented, inList) = (true, false, false);
        foreach (var raw in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            // An indented code block: four spaces or a tab, after a blank line (or another such line), not inside a list item.
            if (!fenced && line.Length > 0 && (raw.StartsWith("    ", StringComparison.Ordinal) || raw.StartsWith('\t')) && (blank || indented) && !inList)
            {
                (blank, indented) = (false, true);
                yield return Normalize(line);
                continue;
            }
            if (!fenced && line.Length > 0 && !raw.StartsWith(' ') && !raw.StartsWith('\t'))
                inList = ListItem().IsMatch(line);
            (blank, indented) = (line.Length == 0, indented && line.Length == 0);
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }
            if (fenced)
            {
                if (line.Length > 0)
                    yield return Normalize(line);
                continue;
            }
            foreach (Match m in InlineCode().Matches(line))
            {
                if (m.Groups[1].Value.Trim().Length > 0)
                    yield return Normalize(m.Groups[1].Value);
            }
        }
    }

    /// <summary>The lines under the heading named <paramref name="name"/> (any level, case ignored) up to the next heading as high; null without it.</summary>
    internal static IReadOnlyList<string>? Section(string markdown, string name)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var fenced = false;
        int start = -1, level = 0;
        var section = new List<string>();
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal))
                fenced = !fenced;
            var heading = fenced ? null : Heading().Match(line) is { Success: true } h ? h : null;
            if (start >= 0 && heading is not null && heading.Groups[1].Length <= level)
                break;
            if (start >= 0)
                section.Add(line);
            else if (heading is not null && string.Equals(heading.Groups[2].Value.Trim().TrimEnd('#').Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                (start, level) = (0, heading.Groups[1].Length);
        }
        return start < 0 ? null : section;
    }

    private sealed record Guide(string Path, string Text);

    /// <summary>The source file the planner named and every Markdown file at the project's root, read safely.</summary>
    private static List<Guide> Guides(string worktree, string? source)
    {
        var names = new List<string>();
        if (source is not null && !TryItFields.InAppFolder(source) && TryItFields.IsGuide(source))
            names.Add(source); // review F-01: never the plan's own text (spec, tasks, skills), never a source file's literals
        try
        {
            names.AddRange(Directory.EnumerateFiles(worktree).Select(System.IO.Path.GetFileName).OfType<string>()
                .Where(n => n.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No root listing: only the named source is read.
        }
        return names.Distinct(StringComparer.Ordinal).Select(n => ReadText(worktree, n, MaxGuideBytes) is { } text ? new Guide(n, text) : null).OfType<Guide>().ToList();
    }

    private static bool HasSymbol(string worktree, TryItWhere where)
    {
        if (TryItFields.InAppFolder(where.Path) || ReadText(worktree, where.Path, 4 * MaxGuideBytes) is not { } text)
            return false;
        for (var at = text.IndexOf(where.Symbol, StringComparison.Ordinal); at >= 0; at = text.IndexOf(where.Symbol, at + 1, StringComparison.Ordinal))
        {
            var before = at == 0 ? ' ' : text[at - 1];
            var after = at + where.Symbol.Length >= text.Length ? ' ' : text[at + where.Symbol.Length];
            if (!IsWord(before) && !IsWord(after))
                return true;
        }
        return false;

        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>
    /// The text of a regular file at a plain relative path inside <paramref name="root"/>, or null: never through a link (on any
    /// part of the path), never outside the root, never one larger than <paramref name="max"/> bytes.
    /// </summary>
    internal static string? ReadText(string root, string relative, int max)
    {
        try
        {
            if (ProjectFile(root, relative) is not { } full || new FileInfo(full).Length > max)
                return null;
            return File.ReadAllText(full, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null; // unreadable: not found, so nothing is confirmed from it
        }
    }

    /// <summary>
    /// The full path of a regular file at a plain relative path inside <paramref name="root"/>, or null: never through a link on
    /// any part of the path, never outside the root (also the report's "Open README.md", M3-22i).
    /// </summary>
    public static string? ProjectFile(string root, string relative)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(relative);
        try
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
            var top = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            if (System.IO.Path.IsPathRooted(relative) || !full.StartsWith(top, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return null;
            var walk = top.TrimEnd(System.IO.Path.DirectorySeparatorChar);
            foreach (var part in full[top.Length..].Split(System.IO.Path.DirectorySeparatorChar))
            {
                walk = System.IO.Path.Combine(walk, part);
                if (FileKind.Of(walk) == EntryKind.Link)
                    return null;
            }
            return FileKind.Of(full) == EntryKind.Regular ? full : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^(?:\$ |> |% |PS(?: [^>]*)?> )")]
    private static partial Regex Prompt();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(?:[-*+]|\d+[.)])\s")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"^\s{0,3}(#{1,6})\s+(.*)$")]
    private static partial Regex Heading();
}
