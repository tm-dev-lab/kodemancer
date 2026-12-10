using System.Text;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class ReceiptTests
{
    private static Receipt Sample() => new()
    {
        SpecId = "M2",
        TaskId = "T01",
        Title = "Parse the files",
        Criteria = [new CriterionCoverage(1, "The parser reads the fields.", true, "tests/X.cs:10"), new CriterionCoverage(2, "(manual) Looks right.", false, null)],
        Proof = ["dotnet build", "scripts/test.sh"],
        ProofRuns = [new ProofRun("dotnet build", 0, false, 1200, "Build succeeded."), new ProofRun("scripts/test.sh", null, true, 600000, "...")],
        TestedSha = "abc123",
        EvidenceReusedAtIntegration = true,
        Attempts = [new AttemptRecord(1, TaskTier.Normal, "model-x", DateTimeOffset.UnixEpoch)],
        Review = new ReviewRecord("model-y", ReviewVerdict.Approved, "abc123"),
        FindingsResolved = [new ResolvedFinding("F-01", FindingSeverity.High)],
        Spend = [new TierSpend("Standard", 1000, 200, 0.42m)],
        Pending = ["media placeholder: logo"],
        StartedAt = DateTimeOffset.UnixEpoch,
        CompletedAt = DateTimeOffset.UnixEpoch.AddHours(1),
    };

    [Fact]
    public void ToJsonFromJson_FullReceipt_RoundTrips_DLV090()
    {
        var original = Sample();
        var back = Receipt.FromJson(original.ToJson()).Value;
        Assert.Equal(original.Criteria, back.Criteria);
        Assert.Equal(original.Proof, back.Proof);
        Assert.Equal(original.ProofRuns, back.ProofRuns);
        Assert.Equal(original.Review, back.Review);
        Assert.Equal(original.Attempts, back.Attempts);
        Assert.Equal(original.FindingsResolved, back.FindingsResolved);
        Assert.Equal(original.Spend, back.Spend);
        Assert.Equal(original.Pending, back.Pending);
        Assert.True(back.EvidenceReusedAtIntegration);
        Assert.Equal(original.CompletedAt, back.CompletedAt);
        Assert.Equal(original.ToJson(), back.ToJson());
    }

    [Fact]
    public void ToJson_HasNoIntegrationSha_ItComesFromGit_DLV090()
    {
        var json = Encoding.UTF8.GetString(Sample().ToJson());
        Assert.DoesNotContain("integrat", json.Replace("evidence_reused_at_integration", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"APPROVED\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    public void FromJson_Malformed_IsInvalidState(string json) =>
        Assert.Equal(DeliveryCodes.InvalidState, Receipt.FromJson(Encoding.UTF8.GetBytes(json)).Error.Code);
}
