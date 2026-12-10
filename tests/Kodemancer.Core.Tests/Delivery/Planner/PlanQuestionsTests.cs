using System.Text.Json;
using Kodemancer.Core.Delivery.Planner;

namespace Kodemancer.Core.Tests.Delivery.Planner;

public sealed class PlanQuestionsTests
{
    internal static object Question(string id = "Q1", int options = 2, string recommended = "a") => new
    {
        id,
        text = "Where is data kept?",
        options = Enumerable.Range(0, options).Select(i => new { id = ((char)('a' + i)).ToString(), text = "Option " + i }).ToArray(),
        recommended,
        why = "Simplest.",
    };

    private static JsonElement Args(params object[] questions) => JsonSerializer.SerializeToElement(new { questions });

    [Fact]
    public void Parse_ValidQuestions_AreTypedData_RPL033()
    {
        var parsed = PlanQuestions.Parse(Args(Question(), Question("Q2", 4, "d")));
        Assert.True(parsed.IsSuccess);
        Assert.Equal(["Q1", "Q2"], parsed.Value.Select(q => q.Id));
        Assert.Equal("d", parsed.Value[1].Recommended);
        Assert.Equal(4, parsed.Value[1].Options.Count);
    }

    [Fact]
    public void Parse_FiveQuestions_Refused_RPL033()
    {
        var parsed = PlanQuestions.Parse(Args(Question("Q1"), Question("Q2"), Question("Q3"), Question("Q4"), Question("Q5")));
        Assert.Equal(PlannerCodes.QuestionInvalid, Assert.Single(parsed.Error).Code);
    }

    [Theory]
    [InlineData(1, "a")]
    [InlineData(5, "a")]
    [InlineData(2, "z")]
    public void Parse_BadOptionsOrRecommendation_Refused_RPL033(int options, string recommended)
    {
        Assert.False(PlanQuestions.Parse(Args(Question(options: options, recommended: recommended))).IsSuccess);
    }

    [Fact]
    public void Parse_DuplicateQuestionIdsOrMissingWhy_Refused()
    {
        Assert.False(PlanQuestions.Parse(Args(Question(), Question())).IsSuccess);
        Assert.False(PlanQuestions.Parse(JsonSerializer.SerializeToElement(new { questions = new[] { new { id = "Q1", text = "t" } } })).IsSuccess);
        Assert.False(PlanQuestions.Parse(JsonSerializer.SerializeToElement(new { questions = Array.Empty<object>() })).IsSuccess);
    }

    [Fact]
    public void Decide_TakesEveryRecommendation_RPL033()
    {
        var questions = PlanQuestions.Parse(Args(Question(), Question("Q2", 3, "c"))).Value;
        var answers = PlanQuestions.Decide(questions);
        Assert.Equal([("Q1", "a"), ("Q2", "c")], answers.Select(a => (a.QuestionId, a.OptionId)));
        Assert.Null(PlanQuestions.Validate(questions, answers));
    }

    [Fact]
    public void Validate_MissingUnknownOrStrayAnswer_IsAnswerInvalid()
    {
        var questions = PlanQuestions.Parse(Args(Question(), Question("Q2"))).Value;
        Assert.Equal(PlannerCodes.AnswerInvalid, PlanQuestions.Validate(questions, [new("Q1", "a")])?.Code);
        Assert.Equal(PlannerCodes.AnswerInvalid, PlanQuestions.Validate(questions, [new("Q1", "a"), new("Q2", "x")])?.Code);
        Assert.Equal(PlannerCodes.AnswerInvalid, PlanQuestions.Validate(questions, [new("Q1", "a"), new("Q2", "b"), new("Q3", "a")])?.Code);
        Assert.Null(PlanQuestions.Validate(questions, [new("Q1", "b"), new("Q2", "a", "note")]));
    }
}
