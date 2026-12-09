using System.Text;
using Kodemancer.Core.Providers.Relax;

namespace Kodemancer.Core.Tests.Providers.Relax;

/// <summary>The shared ladder state (PRV-025, PRV-038, PRV-043) and the body matching.</summary>
public class RelaxLadderTests
{
    private static RelaxText Body(string text) => RelaxText.From(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("upstream returned 400", "stream", false)]
    [InlineData("stream is not supported", "stream", true)]
    [InlineData("streaming is not supported", "stream", true)]
    [InlineData("'stream': unknown field", "stream", true)]
    [InlineData("unknown parameter reasoning_effort", "effort", true)]
    [InlineData("thinking.display: extra inputs", "display", true)]
    [InlineData("we could not include that", "include", true)]
    public void Mentions_FieldNameShapedMatch_PRV025(string body, string needle, bool expected)
    {
        Assert.Equal(expected, Body(body).Mentions(needle));
    }

    [Fact]
    public void MentionsContext_InsideAWord_StillGuards_PRV027()
    {
        Assert.True(Body("max_input_tokens exceeds the modelcontext").MentionsContext);
    }

    [Fact]
    public void TryApply_WithoutLearn_RemembersNothing_PRV025()
    {
        var learned = new RelaxLearned();
        var ladder = new RelaxLadder(learned, null);

        Assert.True(ladder.TryApply(RelaxSteps.Stream));
        Assert.True(ladder.TryReduceMaxTokens(16384, remember: true));

        Assert.Empty(learned.Steps);
        Assert.Null(learned.MaxTokens);
    }

    [Fact]
    public void Learn_AfterApply_StoresStepsAndTheCitedLimit_PRV038()
    {
        var learned = new RelaxLearned();
        var ladder = new RelaxLadder(learned, null);
        ladder.TryApply(RelaxSteps.Effort);
        ladder.TryApply(RelaxSteps.ThinkingDisplay, remember: false);
        ladder.TryReduceMaxTokens(16384, remember: true);

        ladder.Learn();

        Assert.Equal([RelaxSteps.Effort], learned.Steps);
        Assert.Equal(16384, learned.MaxTokens);
    }

    [Fact]
    public void TryApply_AfterClose_IsRefusedAndKeepsTheStateInForce_PRV043()
    {
        var ladder = new RelaxLadder(new RelaxLearned(), null);
        ladder.TryApply(RelaxSteps.ThinkingDisplay);
        ladder.TakePending();

        ladder.Close();

        Assert.False(ladder.TryApply(RelaxSteps.Thinking));
        Assert.False(ladder.TakePending());
        Assert.True(ladder.Has(RelaxSteps.ThinkingDisplay));
        Assert.False(ladder.Has(RelaxSteps.Thinking));
    }
}
