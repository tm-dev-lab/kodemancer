using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

/// <summary>M3-22d: the planner's optional <c>proof_name</c>, a few plain words for the Board card ("Proof: the cart test").</summary>
public sealed class TaskDocumentProofNameTests
{
    private static TaskDocument With(string line) =>
        TaskDocument.Parse(TaskDocumentTests.ValidTask().Replace("covers: [G1]", "covers: [G1]\n" + line, StringComparison.Ordinal)).Value;

    [Fact]
    public void Parse_ProofName_IsReadWithoutWarnings_M3_22d()
    {
        var task = With("proof_name: the parser test");

        Assert.Equal("the parser test", task.ProofName);
        Assert.Empty(task.Warnings);
    }

    [Fact]
    public void Parse_NoProofName_IsNullNeverAnError_M3_22d() =>
        Assert.Null(TaskDocument.Parse(TaskDocumentTests.ValidTask()).Value.ProofName);

    [Fact]
    public void Parse_ProofNameTooLong_IsDroppedNotAPlanError_M3_22d() =>
        Assert.Null(With("proof_name: " + new string('a', TaskDocument.MaxProofName + 1)).ProofName);

    [Theory]
    [InlineData("the cart test", "the cart test")]
    [InlineData("a\u0007b", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void PlainProofName_KeepsOnlyShortPlainText_M3_22d(string? name, string? expected) =>
        Assert.Equal(expected, TaskDocument.PlainProofName(name));
}
