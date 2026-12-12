using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;

namespace Kodemancer.Core.Tests.Delivery.Planner;

/// <summary>
/// M3-22d: "Other: write your own answer". An own answer is the person's text with no option and no note; it is stored with the
/// state and reaches the planner as free text (RPL-033's options stay the default).
/// </summary>
public sealed class PlanOwnAnswerTests
{
    private static readonly PlanQuestion Q = new("Q1", "Where is data kept?", [new PlanOption("a", "A file"), new PlanOption("b", "A database")], "a", "Simplest.");

    [Fact]
    public void Validate_OwnAnswer_Accepted_M3_22d() =>
        Assert.Null(PlanQuestions.Validate([Q], [PlanAnswer.Written("Q1", "  Keep it in SQLite ")]));

    [Fact]
    public void Written_TrimsAndHasNoOption_M3_22d()
    {
        var own = PlanAnswer.Written("Q1", "  Keep it in SQLite ");

        Assert.Equal(("Keep it in SQLite", string.Empty, (string?)null, true), (own.Own, own.OptionId, own.Note, own.IsOwn));
    }

    [Fact]
    public void Validate_OwnAnswerWithAnOptionANoteOrNoText_IsAnswerInvalid_M3_22d()
    {
        Assert.Equal(PlannerCodes.AnswerInvalid, PlanQuestions.Validate([Q], [new PlanAnswer("Q1", "a") { Own = "mine" }])?.Code);
        Assert.Equal(PlannerCodes.AnswerInvalid, PlanQuestions.Validate([Q], [PlanAnswer.Written("Q1", "mine") with { Note = "n" }])?.Code);
        Assert.Equal(PlannerCodes.AnswerInvalid, PlanQuestions.Validate([Q], [new PlanAnswer("Q1", string.Empty) { Own = "   " }])?.Code);
    }

    [Fact]
    public void Snapshot_OwnAnswer_GoesToThePlannerAsFreeText_M3_22d()
    {
        var root = Directory.CreateTempSubdirectory("km-own-").FullName;
        try
        {
            var state = PlannerState.Start("015", "An online shop") with { Questions = [Q], Answers = [PlanAnswer.Written("Q1", "Keep it\nin SQLite")] };

            var text = PlannerSnapshot.Render(root, state, []);

            Assert.Contains("- Where is data kept? -> none of the options; the user's own answer: Keep it in SQLite", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Json_OwnAnswer_RoundTrips_OldAnswerLoadsWithoutOne_M3_22d()
    {
        var back = System.Text.Json.JsonSerializer.Deserialize<PlanAnswer>(DeliveryJson.Serialize(PlanAnswer.Written("Q1", "mine")), DeliveryJson.Options)!;
        var old = System.Text.Json.JsonSerializer.Deserialize<PlanAnswer>("""{"question_id":"Q1","option_id":"a","note":null}""", DeliveryJson.Options)!;

        Assert.Equal(("mine", true), (back.Own, back.IsOwn));
        Assert.Equal(((string?)null, false, "a"), (old.Own, old.IsOwn, old.OptionId));
    }
}
