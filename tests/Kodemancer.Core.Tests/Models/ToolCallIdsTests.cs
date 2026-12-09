using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Models;

public class ToolCallIdsTests
{
    private static ChatMessage Assistant(params string[] ids) =>
        new(MessageRole.Assistant, ids.Select(id => (ContentPart)new ToolCallPart(id, "t", "{}")).ToArray());

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void IsMissing_EmptyOrWhitespace_True(string id) => Assert.True(ToolCallIds.IsMissing(id)); // LTP-009

    [Fact]
    public void CheckUnique_DistinctIds_Succeeds()
    {
        var result = ToolCallIds.CheckUnique([Assistant("a")], Assistant("b", "c"));
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void CheckUnique_DuplicateWithinResponse_FailsWithId()
    {
        // LTP-009: a duplicate id fails before anything runs.
        var result = ToolCallIds.CheckUnique([], Assistant("a", "a"));
        Assert.False(result.IsSuccess);
        Assert.Equal("a", result.Error.Id);
    }

    [Fact]
    public void CheckUnique_DuplicateAgainstHistory_Fails()
    {
        var result = ToolCallIds.CheckUnique([Assistant("a")], Assistant("a"));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void CheckUnique_MissingIds_AreNotDuplicates()
    {
        // Missing ids are filled with synthetic ids by the loop (LTP-009), not rejected here.
        Assert.True(ToolCallIds.CheckUnique([], Assistant("", " ")).IsSuccess);
    }

    [Fact]
    public void SyntheticAllocator_Next_IsMonotonicAndSkipsTakenIds()
    {
        // LTP-009 / PRV-058: synthetic ids never collide and never reuse a number.
        var allocator = new SyntheticToolCallIdAllocator("kodemancer");
        var taken = new HashSet<string>(StringComparer.Ordinal) { "kodemancer-synth-2" };
        Assert.Equal("kodemancer-synth-1", allocator.Next(taken));
        Assert.Equal("kodemancer-synth-3", allocator.Next(taken));
        Assert.Equal("kodemancer-synth-4", allocator.Next(taken));
    }
}
