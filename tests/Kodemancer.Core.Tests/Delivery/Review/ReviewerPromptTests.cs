using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery.Review;

namespace Kodemancer.Core.Tests.Delivery.Review;

public sealed partial class ReviewerPromptTests
{
    [Fact]
    public void Full_AtMost60Lines_RPL060()
    {
        Assert.True(ReviewerPrompt.Full.Split('\n').Length <= 60, $"{ReviewerPrompt.Full.Split('\n').Length} lines");
    }

    [Fact]
    public void Example_ParsesWithTheVerdictParser_RPL006()
    {
        var parsed = VerdictParser.Parse(ReviewerPrompt.Example);
        Assert.True(parsed.IsSuccess, parsed.IsSuccess ? "" : string.Join("; ", parsed.Error));
    }

    [Fact]
    public void Text_NoCapsEmphasisNoStackNamesNoRunCommand_RPL060_LTP039()
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "APPROVED", "CHANGES_REQUESTED", "HIGH", "MEDIUM", "LOW", "JSON", "F-NN" };
        var caps = CapsWord().Matches(ReviewerPrompt.Text).Select(m => m.Value).Where(w => !allowed.Contains(w)).ToList();
        Assert.Empty(caps);
        foreach (var banned in new[] { "npm", "dotnet", "pytest", "cargo", "run_command" })
        {
            Assert.DoesNotContain(banned, ReviewerPrompt.Full, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("  {\"a\":1}  ", "{\"a\":1}")]
    [InlineData("```\n{\"a\":1}```", "{\"a\":1}")]
    public void StripFence_RemovesOneSurroundingFence(string text, string expected)
    {
        Assert.Equal(expected, ReviewerSession.StripFence(text));
    }

    [GeneratedRegex(@"\b[A-Z][A-Z_-]{2,}\b")]
    private static partial Regex CapsWord();
}
