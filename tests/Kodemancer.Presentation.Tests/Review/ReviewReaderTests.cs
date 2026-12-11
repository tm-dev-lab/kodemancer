using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;
using LibGit2Sharp;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12: one task's facts and diff from the fixtures (Git for delivered, the receipt from the commit, never the folder).</summary>
public sealed class ReviewReaderTests
{
    private static readonly ReviewTarget T03 = new("012", "T03");
    private static readonly ReviewTarget T04 = new("012", "T04");

    [Fact]
    public void Read_DeliveredTask_ReadsTheReceiptFromItsIntegrationCommit()
    {
        using var repo = AppFixtures.Review();

        var facts = Facts(repo, T03);

        Assert.Equal(ReviewStage.Delivered, facts.Stage);
        Assert.NotNull(facts.Commit);
        Assert.NotNull(facts.Receipt);
        Assert.Equal(("Export invoices as CSV", 3, 5), (facts.FeatureTitle, facts.TaskNumber, facts.TaskCount));
        Assert.Equal(2, facts.Receipt!.ProofRuns.Count);
        Assert.Equal("a test measured 61 MB at most", facts.Criteria[1].Evidence);
        Assert.Equal(facts.TestedSha, facts.ReviewedSha);
        Assert.Equal(1.71m, facts.Usd);
    }

    [Fact]
    public void Read_DeliveredWithoutReceipt_IsDeliveredWithNone()
    {
        using var repo = AppFixtures.Review();

        var facts = Facts(repo, new ReviewTarget("012", "T01"));

        Assert.Equal(ReviewStage.Delivered, facts.Stage);
        Assert.Null(facts.Receipt);
        Assert.Null(facts.ReceiptProblem);
    }

    [Fact]
    public void ReadDiff_Delivered_IsTheCommitAgainstItsParent_WithoutTheReceipt()
    {
        using var repo = AppFixtures.Review();
        var facts = Facts(repo, T03);

        var diff = ReviewReader.ReadDiff(repo.Root, facts);

        Assert.True(diff.IsSuccess, diff.IsSuccess ? "" : diff.Error.ToString());
        Assert.Equal(["src/export/stream.test.ts", "src/export/stream.ts", "src/routes/export.ts"], diff.Value.Files.Select(f => f.Path));
        var stream = diff.Value.Files[1];
        Assert.Equal((16, 3), (stream.Added, stream.Deleted));
        Assert.StartsWith("@@ -2,7 +2,20 @@", stream.Unified[0].Text, StringComparison.Ordinal);
        Assert.Equal(diff.Value.Files.Sum(f => f.Added), diff.Value.Added);
    }

    [Fact]
    public void Read_Approved_IsApproved_WithItsBranchDiff()
    {
        using var repo = AppFixtures.ReviewApproved();

        var facts = Facts(repo, T04);
        var diff = ReviewReader.ReadDiff(repo.Root, facts);

        Assert.Equal(ReviewStage.Approved, facts.Stage);
        Assert.Null(facts.Commit);
        Assert.Equal("the button links to /invoices/export, a test checks the request", facts.Criteria[0].Evidence);
        Assert.Equal(["web/src/InvoiceList.tsx", "web/src/strings.ts"], diff.Value.Files.Select(f => f.Path)); // the Export diff stays first
        Assert.Equal((7, 1), (diff.Value.Added, diff.Value.Deleted));
        Assert.Equal(["web/src/strings.ts"], facts.Granted); // M3-34: the person allowed it for T04
    }

    [Fact]
    public void Read_OldSupervisedAcceptanceWait_ReadsAsApproved_M3_37()
    {
        // A state written by Supervised (which left v1): the task waits for an acceptance no screen asks for any more. It reads
        // as tested and approved; the next run adds it by itself.
        using var repo = AppFixtures.ReviewApproved();
        var state = File.ReadAllText(Path.Combine(repo.Root, ".kodemancer", "state", "012.json"));
        var old = state.Replace("\"status\": \"APPROVED\",", "\"status\": \"NEEDS_YOU\", \"resume_status\": \"APPROVED\", \"needs_you\": [ { \"kind\": \"ACCEPTANCE\", \"detail\": \"Supervised: the delivery waits for the human\", \"at\": \"2026-12-10T14:31:00+00:00\" } ],", StringComparison.Ordinal);
        Assert.NotEqual(state, old);
        repo.Write(".kodemancer/state/012.json", old);

        var facts = Facts(repo, T04);

        Assert.Equal((ReviewStage.Approved, DeliveryTaskStatus.NeedsYou), (facts.Stage, facts.State.Status));
    }

    [Fact]
    public void Fixture_ReviewedShaIsTheTaskBranchTip()
    {
        // The state names a SHA the fixture's commits produce; a change to a layer must update it, or the scene reads nothing.
        using var repo = AppFixtures.ReviewApproved();
        using var git = new Repository(repo.Root);

        Assert.Equal(git.Refs["refs/heads/kodemancer-task/012/T04"].TargetIdentifier, Facts(repo, T04).ReviewedSha);
    }

    [Fact]
    public void Read_TaskNotStarted_IsNotReviewed()
    {
        using var repo = AppFixtures.Review();

        Assert.Equal(ReviewStage.NotReviewed, Facts(repo, new ReviewTarget("012", "T05")).Stage);
    }

    [Fact]
    public void Read_UnknownTaskOrDamagedState_IsACodedError()
    {
        using var repo = AppFixtures.Review();
        Assert.Equal(ReviewCodes.TaskUnreadable, ReviewReader.Read(repo.Root, new ReviewTarget("012", "T09")).Error.Code);

        repo.Write(".kodemancer/state/012.json", "{ \"version\": 1, ");
        Assert.Equal(ReviewCodes.TaskUnreadable, ReviewReader.Read(repo.Root, T03).Error.Code);
    }

    [Fact]
    public void Pick_TheLastDelivered()
    {
        using var review = AppFixtures.Review();
        using var approved = AppFixtures.ReviewApproved();
        using var bare = AppFixtures.Base();

        Assert.Equal(T03, ReviewReader.Pick(AppFixtures.Read(review, AppFixtures.Options(lockAlive: false))));
        Assert.Equal(T03, ReviewReader.Pick(AppFixtures.Read(approved, AppFixtures.Options(lockAlive: false)))); // M3-37: no acceptance wait comes first
        Assert.Null(ReviewReader.Pick(AppFixtures.Read(bare)));
    }

    [Fact]
    public void InProjectFolder_OnlyWhenTheFolderHoldsTheVersionShown()
    {
        using var repo = AppFixtures.Review();
        var facts = Facts(repo, T03);
        const string path = "src/export/stream.ts";

        Assert.Null(ReviewReader.InProjectFolder(repo.Root, facts.DiffHead!, path).Value); // still only on the feature's branch
        using (var git = new Repository(repo.Root))
        {
            var text = ((Blob)git.Lookup<Commit>(facts.DiffHead)[path].Target).GetContentText();
            repo.Write(path, text.Replace("\n", "\r\n", StringComparison.Ordinal)); // Git may check it out with CRLF
        }
        Assert.Equal(Path.GetFullPath(repo.PathOf(path)), ReviewReader.InProjectFolder(repo.Root, facts.DiffHead!, path).Value);
        Assert.Null(ReviewReader.InProjectFolder(repo.Root, facts.DiffHead!, "../outside.ts").Value);
    }

    [Fact]
    public void Contained_ASiblingFolderSharingTheRootsName_IsOutside()
    {
        var root = Path.Combine(Path.GetTempPath(), "proj");

        Assert.Null(ReviewReader.Contained(root, "../proj-other/a.ts")); // root + separator: "proj-other" is not inside "proj"
        Assert.Null(ReviewReader.Contained(root, "../proj"));
        Assert.Null(ReviewReader.Contained(root, "../outside.ts"));
        Assert.Equal(Path.Combine(root, "src", "a.ts"), ReviewReader.Contained(root + Path.DirectorySeparatorChar, "src/a.ts"));
    }

    [Fact]
    public void InProjectFolder_GitCannotReadTheCommit_IsACodedError_NotNotInFolder()
    {
        using var repo = AppFixtures.Review();
        const string path = "src/export/stream.ts";
        var head = Facts(repo, T03).DiffHead!;
        repo.Write(path, "anything");
        Directory.Move(Path.Combine(repo.Root, ".git"), Path.Combine(repo.Root, ".git-moved")); // Git can no longer open it

        var check = ReviewReader.InProjectFolder(repo.Root, head, path);

        Assert.False(check.IsSuccess);
        Assert.Equal(ReviewCodes.GitFailed, check.Error.Code);
    }

    [Fact]
    public void ReadDiff_ParentCannotBeRead_IsTheChangesError_NotNoChanges()
    {
        using var repo = AppFixtures.Review();
        var facts = Facts(repo, T03);

        var diff = ReviewReader.ReadDiff(repo.Root, facts with { Commit = new string('1', 40), DiffHead = new string('1', 40) });

        Assert.False(diff.IsSuccess);
        Assert.Equal(ReviewCodes.GitFailed, diff.Error.Code);
    }

    [Fact]
    public void Read_SpendLogUnreadable_LeavesTheCostUnknown_NotZero()
    {
        using var repo = AppFixtures.Review();
        var spend = new DeliveryPaths(repo.Root).SpendFile("012");
        Assert.True(File.Exists(spend));

        // Another handle that shares nothing (Windows: FileShare.None; Unix: .NET's advisory lock): the read fails after its retries.
        using (new FileStream(spend, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(Facts(repo, T03).Usd);
        Assert.Equal(1.71m, Facts(repo, T03).Usd);
    }

    [Fact]
    public void Labs_OnlyWhenTheCatalogAgrees()
    {
        var catalog = ModelCatalog.LoadSnapshot().Value;
        var labs = ReviewReader.Labs(catalog);

        Assert.Equal("openai", labs("gpt-5"));
        Assert.Null(labs("no-such-model"));
    }

    internal static ReviewFacts Facts(FixtureRepo repo, ReviewTarget target)
    {
        var read = ReviewReader.Read(repo.Root, target);
        Assert.True(read.IsSuccess, read.IsSuccess ? "" : read.Error.ToString());
        return read.Value;
    }
}
