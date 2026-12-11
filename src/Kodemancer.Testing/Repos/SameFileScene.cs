using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using LibGit2Sharp;

namespace Kodemancer.Testing.Repos;

/// <summary>
/// M3-39 (gap3/SameFile 1-7): puts a finished feature of a fixture project in the "you and the AI changed the same file" state, as
/// the engine would have saved it: the base branch gets the version both started from, the feature's branch the AI's version, the
/// working folder the person's uncommitted version, and the feature's state the hand-off and its question. Real commits, so the
/// pages read real differences. For tests and UI scenes only; no run, no model.
/// </summary>
public static class SameFileScene
{
    private static readonly Signature Sig = new("Fixture", "fixture@example.invalid", new DateTimeOffset(2026, 12, 10, 16, 0, 0, TimeSpan.Zero));

    /// <summary>When the feature finished and its hand-off was decided (the mockups' "finished 10 Dec, 16:42").</summary>
    public static readonly DateTimeOffset AskedAt = new(2026, 12, 10, 16, 42, 0, TimeSpan.Zero);

    /// <summary>When the question started waiting: six minutes before the UI scenes' clock (frame 7's "waiting 6 min").</summary>
    public static readonly DateTimeOffset WaitingSince = new(2026, 12, 10, 13, 59, 0, TimeSpan.Zero);

    /// <summary>The README both started from (frame 2).</summary>
    public const string Start = "# invoicer\n\n## What invoicer does\n\n• Create and send invoices\n• Track who has paid\n";

    /// <summary>The person's README: one new line.</summary>
    public const string Yours = Start + "• Send a reminder when an invoice is late\n";

    /// <summary>The AI's README: one new line and a new section.</summary>
    public const string Ai = Start + "• Download all invoices as a CSV file\n\n## Exporting invoices\n\nOpen the invoice list and click Export. You get one file with a row for each invoice.\n";

    /// <summary>The three files of frames 3 and 4.</summary>
    public static readonly IReadOnlyList<string> ThreeFiles = ["README.md", "web/src/InvoiceList.tsx", "web/src/invoices.css"];

    /// <summary>What the scene's question looks like now.</summary>
    public enum Moment
    {
        /// <summary>Waiting for the person (frames 1-4, 7).</summary>
        Asked,

        /// <summary>Answered with <c>choice</c>; the backup saved and the join under way (frame 5).</summary>
        Applying,

        /// <summary>Delivered with <c>choice</c>; the version not kept is in a backup with Restore (frame 6).</summary>
        Delivered,
    }

    /// <returns>The question as saved.</returns>
    public static SameFileState Ask(string root, string specId, IReadOnlyList<string>? paths = null, Moment moment = Moment.Asked,
        SameFileChoice choice = SameFileChoice.Join)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        paths ??= ["README.md"];
        var files = paths.Select((p, i) => (Path: p, Start: Text(p, Start, i), Yours: Text(p, Yours, i), Ai: Text(p, Ai, i))).ToList();
        string baseTip, tip;
        var entries = new List<SameFileEntry>();
        using (var repo = new Repository(root))
        {
            var main = repo.Branches["main"].Tip;
            var feature = repo.Branches["kodemancer/" + specId].Tip;
            var mainNext = Commit(repo, main, [], files.Select(f => (f.Path, f.Start)), "docs: say what invoicer does\n");
            var featureNext = Commit(repo, feature, [mainNext], files.Select(f => (f.Path, f.Ai)), $"feat({specId}): finish the README\n");
            repo.Refs.Add("refs/heads/main", mainNext.Id, "scene", allowOverwrite: true);
            repo.Refs.Add("refs/heads/kodemancer/" + specId, featureNext.Id, "scene", allowOverwrite: true);
            (baseTip, tip) = (mainNext.Sha, featureNext.Sha);
            foreach (var f in files)
            {
                entries.Add(new SameFileEntry(f.Path, FileVersion.Of(Bytes(f.Yours)), FileVersion.Of(Bytes(f.Ai), Blob(featureNext, f.Path)),
                    FileVersion.Of(Bytes(f.Start), Blob(mainNext, f.Path))));
            }
        }
        foreach (var f in files)
            Write(root, f.Path, moment == Moment.Delivered && choice == SameFileChoice.KeepMine ? f.Yours : moment == Moment.Delivered ? f.Ai : f.Yours);
        var asked = new SameFileState(SameFileState.Of(SameFileSource.Uncommitted, tip, baseTip, entries), SameFileSource.Uncommitted, tip, baseTip, entries,
            SameFileStage.Asked, WaitingSince);
        var question = moment == Moment.Asked ? asked : asked with
        {
            Stage = moment == Moment.Delivered ? SameFileStage.Delivered : SameFileStage.Answered,
            AnsweredAt = AskedAt.AddMinutes(5),
            Files = asked.Files.Select(f => f with { Choice = choice }).ToList(),
        };
        var paths2 = new DeliveryPaths(root);
        var store = new StateStore(paths2);
        var snapshot = store.Load(specId).Value;
        var state = snapshot.State!;
        var handoff = moment == Moment.Delivered
            ? new HandoffState(HandoffCodes.AdvancedCheckout, "main fast-forwarded", null, AskedAt.AddMinutes(8)) { Tip = tip }
            : new HandoffState(HandoffCodes.SameFile, $"you changed {paths.Count} file(s) the feature changed too", null, AskedAt)
            {
                Tip = tip, SameFiles = entries, SameFileSource = SameFileSource.Uncommitted, BaseTip = baseTip,
            };
        var saved = store.Save(state with { Handoff = handoff, SameFile = question }, snapshot.Hash);
        if (!saved.IsSuccess)
            throw new InvalidOperationException("the scene's state was not saved: " + saved.Error);
        if (moment != Moment.Asked)
        {
            var backups = new FileBackups(paths2, specId);
            foreach (var f in files)
            {
                var notKept = choice == SameFileChoice.KeepMine ? (BackupKind.Ai, f.Ai) : (BackupKind.Yours, f.Yours);
                if (!backups.Save(f.Path, notKept.Item1, Bytes(notKept.Item2), question.Id, shown: true, AskedAt.AddMinutes(5)).IsSuccess)
                    throw new InvalidOperationException("the scene's backup was not saved");
            }
        }
        return question;
    }

    /// <summary>The first file is the README; the others get a small text of their own with the same kind of change.</summary>
    private static string Text(string path, string readme, int index) => index == 0 ? readme
        : $"// {path}\n" + readme.Replace("# invoicer", "# part " + index.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Blob(Commit commit, string path) => ((Blob)commit[path].Target).Sha;

    private static void Write(string root, string path, string text)
    {
        var full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Bytes(text));
    }

    private static Commit Commit(Repository repo, Commit parent, IEnumerable<Commit> more, IEnumerable<(string Path, string Text)> files, string message)
    {
        var tree = TreeDefinition.From(parent.Tree);
        foreach (var (path, text) in files)
            tree.Add(path, repo.ObjectDatabase.CreateBlob(new MemoryStream(Bytes(text))), Mode.NonExecutableFile);
        return repo.ObjectDatabase.CreateCommit(Sig, Sig, message, repo.ObjectDatabase.CreateTree(tree), [parent, .. more], prettifyMessage: false);
    }
}
