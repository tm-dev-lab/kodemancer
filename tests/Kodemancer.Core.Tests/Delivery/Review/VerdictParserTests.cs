using System.Text.Json.Nodes;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Review;

namespace Kodemancer.Core.Tests.Delivery.Review;

public sealed class VerdictParserTests
{
    internal static JsonObject Finding(string id = "F-01", string severity = "MEDIUM", string path = "src/A.cs", string confidence = "high") => new()
    {
        ["id"] = id,
        ["severity"] = severity,
        ["location"] = new JsonObject { ["path"] = path, ["line"] = 12 },
        ["description"] = "Null input crashes.",
        ["failure_scenario"] = "Parse(null) -> NullReferenceException",
        ["expected"] = "A coded error.",
        ["recommendation"] = "Guard the input.",
        ["confidence"] = confidence,
    };

    internal static JsonObject Criterion(int id, string status = "met") => new()
    {
        ["id"] = id,
        ["status"] = status,
        ["evidence"] = new JsonObject
        {
            ["text"] = "Covered by a test.",
            ["refs"] = new JsonArray(new JsonObject { ["path"] = "tests/ATests.cs", ["start_line"] = 3, ["end_line"] = 9 }),
        },
    };

    internal static JsonObject Verdict(string verdict = "APPROVED", JsonArray? criteria = null, JsonArray? findings = null, JsonArray? previous = null) => new()
    {
        ["verdict"] = verdict,
        ["summary"] = "Looks right.",
        ["criteria"] = criteria ?? new JsonArray(Criterion(1), Criterion(2)),
        ["findings"] = findings ?? [],
        ["previous_findings"] = previous ?? [],
        ["weakens_checks"] = false,
        ["flaky_acknowledged"] = false,
    };

    private static IReadOnlyList<DeliveryError> Errors(JsonNode json)
    {
        var r = VerdictParser.Parse(json.ToJsonString());
        Assert.False(r.IsSuccess);
        return r.Error;
    }

    [Fact]
    public void Parse_FullVerdict_ReadsEveryField_RPL006()
    {
        var json = Verdict("CHANGES_REQUESTED", findings: [Finding(severity: "HIGH", confidence: "low")],
            previous: [new JsonObject { ["id"] = "F-00", ["status"] = "still_open", ["note"] = "Not fixed." }]);
        json["weakens_checks"] = true;
        json["weakens_checks_detail"] = "Deletes a test.";
        json["flaky_acknowledged"] = true;
        json["criteria"] = new JsonArray(Criterion(1, "not_met"), Criterion(2, "manual"));

        var v = VerdictParser.Parse(json.ToJsonString()).Value;

        Assert.Equal(ReviewVerdict.ChangesRequested, v.Verdict);
        Assert.Equal([CriterionStatus.NotMet, CriterionStatus.Manual], v.Criteria.Select(c => c.Status));
        Assert.Equal(new EvidenceRef("tests/ATests.cs", 3, 9), Assert.Single(v.Criteria[0].Evidence.Refs));
        var f = Assert.Single(v.Findings);
        Assert.Equal((FindingSeverity.High, FindingConfidence.Low, "src/A.cs:12"), (f.Severity, f.Confidence, f.Location.ToString()));
        Assert.Equal(PreviousFindingStatus.StillOpen, Assert.Single(v.PreviousFindings).Status);
        Assert.True(v.WeakensChecks && v.FlakyAcknowledged);
        Assert.Equal("Deletes a test.", v.WeakensChecksDetail);
    }

    [Fact]
    public void Parse_OptionalFieldsAbsent_Succeeds()
    {
        var finding = Finding();
        finding.Remove("failure_scenario");
        ((JsonObject)finding["location"]!).Remove("line");
        var criterion = Criterion(1);
        ((JsonObject)criterion["evidence"]!).Remove("refs");

        var v = VerdictParser.Parse(Verdict(criteria: [criterion], findings: [finding]).ToJsonString()).Value;

        Assert.Null(v.Findings[0].FailureScenario);
        Assert.Null(v.Findings[0].Location.Line);
        Assert.Empty(v.Criteria[0].Evidence.Refs);
        Assert.Null(v.WeakensChecksDetail);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    public void Parse_MalformedJson_InvalidJson(string text)
    {
        var r = VerdictParser.Parse(text);
        Assert.Equal(VerdictCodes.InvalidJson, Assert.Single(r.Error).Code);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"APPROVED\"")]
    public void Parse_RootNotObject_WrongType(string text) =>
        Assert.Equal(DeliveryCodes.WrongType, Assert.Single(VerdictParser.Parse(text).Error).Code);

    [Fact]
    public void Parse_UnknownFieldsAtEveryLevel_EachReported_RPL006()
    {
        var finding = Finding();
        finding["status"] = "new"; // RPL-006 field dropped with arbitration (Q10)
        ((JsonObject)finding["location"]!)["column"] = 3;
        var criterion = Criterion(1);
        criterion["n"] = 1;
        ((JsonObject)criterion["evidence"]!)["extra"] = "x";
        ((JsonObject)((JsonArray)criterion["evidence"]!["refs"]!)[0]!)["sha"] = "abc";
        var json = Verdict(criteria: [criterion], findings: [finding],
            previous: [new JsonObject { ["id"] = "F-00", ["status"] = "closed", ["note"] = "Done.", ["continues"] = "F-01" }]);
        json["declared"] = new JsonArray();

        var errors = Errors(json);

        Assert.All(errors, e => Assert.Equal(DeliveryCodes.UnknownField, e.Code));
        foreach (var path in new[] { "$.declared", "$.findings[0].status", "$.findings[0].location.column", "$.criteria[0].n",
            "$.criteria[0].evidence.extra", "$.criteria[0].evidence.refs[0].sha", "$.previous_findings[0].continues" })
        {
            Assert.Contains(errors, e => e.Detail.Contains($"`{path}`", StringComparison.Ordinal));
        }
        Assert.Equal(7, errors.Count);
    }

    [Fact]
    public void Parse_RepeatedRootKey_DuplicateField()
    {
        var text = Verdict().ToJsonString().Replace("{\"verdict\":\"APPROVED\",", "{\"verdict\":\"APPROVED\",\"verdict\":\"CHANGES_REQUESTED\",", StringComparison.Ordinal);
        var e = Assert.Single(VerdictParser.Parse(text).Error);
        Assert.Equal((VerdictCodes.DuplicateField, "`$.verdict` appears more than once"), (e.Code, e.Detail));
    }

    [Fact]
    public void Parse_RepeatedKeyInFinding_DuplicateField()
    {
        var text = Verdict(findings: [Finding()]).ToJsonString().Replace("\"severity\":\"MEDIUM\",", "\"severity\":\"MEDIUM\",\"severity\":\"LOW\",", StringComparison.Ordinal);
        var e = Assert.Single(VerdictParser.Parse(text).Error);
        Assert.Equal((VerdictCodes.DuplicateField, "`$.findings[0].severity` appears more than once"), (e.Code, e.Detail));
    }

    [Fact]
    public void Parse_RepeatedKeyInCriterionWithOtherErrors_AllCollected_RPL005()
    {
        var json = Verdict(criteria: [Criterion(1)]);
        json["bonus"] = 1;
        var text = json.ToJsonString().Replace("\"status\":\"met\",", "\"status\":\"met\",\"status\":\"not_met\",", StringComparison.Ordinal);

        var errors = VerdictParser.Parse(text).Error;

        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Code == VerdictCodes.DuplicateField && e.Detail == "`$.criteria[0].status` appears more than once");
        Assert.Contains(errors, e => e.Code == DeliveryCodes.UnknownField);
    }

    [Fact]
    public void Parse_KeysDifferingOnlyInCase_UnknownFieldNotDuplicate()
    {
        var json = Verdict();
        json["Verdict"] = "APPROVED";
        Assert.Equal(DeliveryCodes.UnknownField, Assert.Single(Errors(json)).Code);
    }

    [Theory]
    [InlineData("verdict")]
    [InlineData("summary")]
    [InlineData("criteria")]
    [InlineData("findings")]
    [InlineData("previous_findings")]
    [InlineData("weakens_checks")]
    [InlineData("flaky_acknowledged")]
    public void Parse_MissingTopLevelField_MissingField(string field)
    {
        var json = Verdict();
        json.Remove(field);
        var e = Assert.Single(Errors(json));
        Assert.Equal((DeliveryCodes.MissingField, $"`$.{field}` is required"), (e.Code, e.Detail));
    }

    [Fact]
    public void Parse_MissingNestedFields_AllReported()
    {
        var finding = Finding();
        finding.Remove("expected");
        finding.Remove("confidence");
        var criterion = Criterion(1);
        criterion.Remove("evidence");

        var errors = Errors(Verdict(criteria: [criterion], findings: [finding]));

        Assert.All(errors, e => Assert.Equal(DeliveryCodes.MissingField, e.Code));
        Assert.Equal(3, errors.Count);
    }

    [Theory]
    [InlineData("verdict", "1")]
    [InlineData("summary", "false")]
    [InlineData("summary", "null")]
    [InlineData("weakens_checks", "\"false\"")]
    [InlineData("flaky_acknowledged", "0")]
    [InlineData("criteria", "\"none\"")]
    [InlineData("findings", "{}")]
    [InlineData("weakens_checks_detail", "5")]
    public void Parse_WrongTopLevelType_WrongType(string field, string value)
    {
        var json = Verdict();
        json[field] = JsonNode.Parse(value);
        Assert.Equal(DeliveryCodes.WrongType, Assert.Single(Errors(json)).Code);
    }

    [Theory]
    [InlineData("\"1\"")]
    [InlineData("1.5")]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("null")]
    public void Parse_CriterionIdNotPositiveInteger_WrongType(string id)
    {
        var criterion = Criterion(1);
        criterion["id"] = JsonNode.Parse(id);
        Assert.Equal(DeliveryCodes.WrongType, Assert.Single(Errors(Verdict(criteria: [criterion]))).Code);
    }

    [Fact]
    public void Parse_LineAsString_WrongType()
    {
        var finding = Finding();
        ((JsonObject)finding["location"]!)["line"] = "12";
        var e = Assert.Single(Errors(Verdict(findings: [finding])));
        Assert.Equal(DeliveryCodes.WrongType, e.Code);
        Assert.Contains("$.findings[0].location.line", e.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_LocationAsString_WrongType()
    {
        var finding = Finding();
        finding["location"] = "src/A.cs:12";
        Assert.Equal(DeliveryCodes.WrongType, Assert.Single(Errors(Verdict(findings: [finding]))).Code);
    }

    [Theory]
    [InlineData("summary")]
    public void Parse_EmptyRequiredString_EmptyField(string field)
    {
        var json = Verdict();
        json[field] = "  ";
        Assert.Equal(VerdictCodes.EmptyField, Assert.Single(Errors(json)).Code);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("description")]
    [InlineData("expected")]
    [InlineData("recommendation")]
    public void Parse_EmptyFindingString_EmptyField(string field)
    {
        var finding = Finding();
        finding[field] = "";
        Assert.Equal(VerdictCodes.EmptyField, Assert.Single(Errors(Verdict(findings: [finding]))).Code);
    }

    [Theory]
    [InlineData("verdict", "approved")]
    [InlineData("verdict", "Approved")]
    [InlineData("verdict", "NONE")] // DLV-051: NONE is an error, never an approval
    public void Parse_VerdictCaseVariantOrUnknown_UnknownValue_DLV051(string field, string value)
    {
        var json = Verdict();
        json[field] = value;
        Assert.Equal(VerdictCodes.UnknownValue, Assert.Single(Errors(json)).Code);
    }

    [Theory]
    [InlineData("severity", "high")]
    [InlineData("severity", "CRITICAL")]
    [InlineData("confidence", "HIGH")]
    [InlineData("confidence", "certain")]
    public void Parse_FindingEnumCaseVariant_UnknownValue(string field, string value)
    {
        var finding = Finding();
        finding[field] = value;
        Assert.Equal(VerdictCodes.UnknownValue, Assert.Single(Errors(Verdict(findings: [finding]))).Code);
    }

    [Theory]
    [InlineData("MET")]
    [InlineData("partial")]
    public void Parse_CriterionStatusVariant_UnknownValue(string status) =>
        Assert.Equal(VerdictCodes.UnknownValue, Assert.Single(Errors(Verdict(criteria: [Criterion(1, status)]))).Code);

    [Fact]
    public void Parse_PreviousStatusVariant_UnknownValue()
    {
        var previous = new JsonObject { ["id"] = "F-01", ["status"] = "STILL_OPEN", ["note"] = "x" };
        Assert.Equal(VerdictCodes.UnknownValue, Assert.Single(Errors(Verdict(previous: [previous]))).Code);
    }

    [Fact]
    public void Parse_SeveralProblems_CollectedInOnePass_RPL005()
    {
        var json = Verdict(findings: [Finding(severity: "huge")]);
        json["summary"] = "";
        json["bonus"] = 1;
        json.Remove("flaky_acknowledged");

        var codes = Errors(json).Select(e => e.Code).Order().ToList();

        Assert.Equal([VerdictCodes.EmptyField, DeliveryCodes.MissingField, DeliveryCodes.UnknownField, VerdictCodes.UnknownValue], codes.Order());
    }

    [Fact]
    public void Request_Errors_ListsEachOnceWithCodeAndAsksForJsonOnly_RPL005()
    {
        var text = VerdictRepair.Request([
            new DeliveryError(DeliveryCodes.MissingField, "`$.summary` is required"),
            new DeliveryError(VerdictCodes.ApprovedWithHigh, "APPROVED cannot carry a HIGH finding (DLV-051)"),
        ]);

        Assert.StartsWith("Your review verdict was rejected.", text, StringComparison.Ordinal);
        Assert.Contains("- missing_field: `$.summary` is required\n", text, StringComparison.Ordinal);
        Assert.Contains("- approved_with_high: APPROVED cannot carry a HIGH finding (DLV-051)\n", text, StringComparison.Ordinal);
        Assert.Contains("only the corrected JSON object", text, StringComparison.Ordinal);
        Assert.EndsWith("This is the only retry; another invalid answer fails the review.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Request_ManyErrors_CapsTheList()
    {
        var errors = Enumerable.Range(1, 25).Select(i => new DeliveryError(DeliveryCodes.UnknownField, $"field {i}")).ToList();
        var text = VerdictRepair.Request(errors);
        Assert.Contains("field 20\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("field 21\n", text, StringComparison.Ordinal);
        Assert.Contains("- and 5 more\n", text, StringComparison.Ordinal);
    }
}
