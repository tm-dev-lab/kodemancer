using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Review;

namespace Kodemancer.Core.Tests.Delivery.Review;

public sealed class ReviewContractTests
{
    private static readonly string[] Criteria = ["The parser reads the fields.", "Errors are coded.", "(manual) The dialog looks right."];

    private static ReviewContext Context(IReadOnlyList<Finding>? known = null, string[]? changed = null, bool flaky = false) =>
        new(Criteria, known ?? [], changed ?? ["src/Kodemancer.Core/Delivery/Review/ReviewContract.cs", "tests/ATests.cs"], flaky);

    private static CriterionVerdict C(int id, CriterionStatus status = CriterionStatus.Met) => new(id, status, new("A test covers it.", []));

    private static VerdictFinding F(
        string id = "F-01",
        FindingSeverity severity = FindingSeverity.Medium,
        string path = "src/Kodemancer.Core/Delivery/Review/ReviewContract.cs",
        FindingConfidence confidence = FindingConfidence.High,
        string? scenario = "input -> wrong result") =>
        new(id, severity, new(path, 4), "A problem.", scenario, "No problem.", "Fix it.", confidence);

    private static ReviewerVerdict V(
        ReviewVerdict verdict = ReviewVerdict.Approved,
        IReadOnlyList<VerdictFinding>? findings = null,
        IReadOnlyList<PreviousFindingVerdict>? previous = null,
        IReadOnlyList<CriterionVerdict>? criteria = null,
        bool weakens = false,
        string? weakensDetail = null,
        bool flakyAck = false) =>
        new(verdict, "Summary.", criteria ?? [C(1), C(2), C(3, CriterionStatus.Manual)], findings ?? [], previous ?? [], weakens, weakensDetail, flakyAck);

    private static Finding Known(string id, FindingSeverity severity = FindingSeverity.Medium, FindingStatus status = FindingStatus.Open) =>
        new(id, severity, "src/A.cs:1", "Old problem.", "Fixed.", "Fix.", status);

    private static ReviewOutcome Ok(ReviewerVerdict v, ReviewContext? context = null)
    {
        var r = ReviewContract.Evaluate(v, context ?? Context());
        Assert.True(r.IsSuccess, r.IsSuccess ? "" : string.Join("; ", r.Error));
        return r.Value;
    }

    private static List<string> Codes(ReviewerVerdict v, ReviewContext? context = null) =>
        ReviewContract.Validate(v, context ?? Context()).Select(e => e.Code).ToList();

    [Fact]
    public void Evaluate_CleanApproval_ApprovedWithNothingBlocking()
    {
        var o = Ok(V());
        Assert.Equal(ReviewVerdict.Approved, o.EffectiveVerdict);
        Assert.Empty(o.Blocking);
        Assert.Empty(o.Observations);
        Assert.False(o.EscalateWeakenedChecks);
    }

    [Fact]
    public void Review_JsonApprovedWithHigh_FailsAndRepairNamesIt_DLV051()
    {
        var json = """
            {"verdict":"APPROVED","summary":"ok","criteria":[{"id":1,"status":"met","evidence":{"text":"t"}},{"id":2,"status":"met","evidence":{"text":"t"}},{"id":3,"status":"manual","evidence":{"text":"manual check"}}],
             "findings":[{"id":"F-01","severity":"HIGH","location":{"path":"src/A.cs"},"description":"d","failure_scenario":"x -> y","expected":"e","recommendation":"r","confidence":"high"}],
             "previous_findings":[],"weakens_checks":false,"flaky_acknowledged":false}
            """;
        var r = ReviewContract.Review(json, Context());
        Assert.Equal(VerdictCodes.ApprovedWithHigh, Assert.Single(r.Error).Code);
        Assert.Contains("approved_with_high", VerdictRepair.Request(r.Error), StringComparison.Ordinal);
    }

    [Fact]
    public void Review_MalformedJson_ReturnsParseError()
    {
        Assert.Equal(VerdictCodes.InvalidJson, Assert.Single(ReviewContract.Review("{", Context()).Error).Code);
    }

    [Fact]
    public void Validate_ApprovedWithHigh_Invalid_DLV051() =>
        Assert.Equal([VerdictCodes.ApprovedWithHigh], Codes(V(findings: [F(severity: FindingSeverity.High)])));

    [Fact]
    public void Validate_ApprovedWithLowConfidenceHigh_StillInvalid_DLV051() =>
        Assert.Equal([VerdictCodes.ApprovedWithHigh], Codes(V(findings: [F(severity: FindingSeverity.High, confidence: FindingConfidence.Low)])));

    [Fact]
    public void Validate_ChangesRequestedWithoutFindings_Invalid_DLV051() =>
        Assert.Equal([VerdictCodes.ChangesRequestedWithoutFindings], Codes(V(ReviewVerdict.ChangesRequested)));

    [Fact]
    public void Validate_DuplicateFindingIds_InvalidCaseInsensitive_DLV051() =>
        Assert.Equal([DeliveryCodes.DuplicateId], Codes(V(ReviewVerdict.ChangesRequested, [F("F-01"), F("f-01")])));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Validate_HighWithoutFailureScenario_Invalid_DLV051(string? scenario) =>
        Assert.Equal([VerdictCodes.HighWithoutFailureScenario], Codes(V(ReviewVerdict.ChangesRequested, [F(severity: FindingSeverity.High, scenario: scenario)])));

    [Fact]
    public void Validate_MediumWithoutFailureScenario_Valid() =>
        Assert.Empty(Codes(V(ReviewVerdict.ChangesRequested, [F(scenario: null)])));

    [Fact]
    public void Validate_ApprovedWithCriterionNotMet_Invalid_DLV052() =>
        Assert.Equal([VerdictCodes.CriterionNotMet], Codes(V(criteria: [C(1), C(2, CriterionStatus.NotMet), C(3)])));

    [Fact]
    public void Validate_ApprovedWithCriterionMissing_Invalid_RPL044() =>
        Assert.Equal([VerdictCodes.CriterionMissing], Codes(V(criteria: [C(1), C(3)])));

    [Fact]
    public void Validate_ChangesRequestedWithCriteriaMissing_Valid() =>
        Assert.Empty(Codes(V(ReviewVerdict.ChangesRequested, [F()], criteria: [C(2, CriterionStatus.NotMet)])));

    [Fact]
    public void Validate_ManualTaskCriterionNotMetUnderApproval_Valid_RPL048() =>
        Assert.Empty(Codes(V(criteria: [C(1), C(2), C(3, CriterionStatus.NotMet)])));

    [Fact]
    public void Evaluate_ReviewerMarksCriterionManual_ApprovedWithWarning_RPL048()
    {
        var o = Ok(V(criteria: [C(1), C(2, CriterionStatus.Manual), C(3)]));
        Assert.Equal(ReviewVerdict.Approved, o.EffectiveVerdict);
        Assert.Equal([VerdictCodes.ManualCriterion, VerdictCodes.ManualCriterion], o.Warnings.Select(w => w.Code));
        Assert.Contains(o.Warnings, w => w.Detail.StartsWith("criterion 2 ", StringComparison.Ordinal));
        Assert.Contains(o.Warnings, w => w.Detail.StartsWith("criterion 3 ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Validate_CriterionNotInTask_UnknownCriterion(int id) =>
        Assert.Contains(VerdictCodes.UnknownCriterion, Codes(V(ReviewVerdict.ChangesRequested, [F()], criteria: [C(id)])));

    [Fact]
    public void Validate_CriterionJudgedTwice_DuplicateId() =>
        Assert.Equal([DeliveryCodes.DuplicateId], Codes(V(criteria: [C(1), C(1), C(2), C(3)])));

    [Fact]
    public void Validate_OpenFindingNotAnswered_PreviousFindingUnaddressed() =>
        Assert.Equal([VerdictCodes.PreviousFindingUnaddressed], Codes(V(), Context([Known("F-01")])));

    [Fact]
    public void Validate_AnswerForUnknownOrResolvedFinding_UnknownPreviousFinding()
    {
        var context = Context([Known("F-01", status: FindingStatus.Resolved)]);
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.Closed, "ok"), new PreviousFindingVerdict("F-09", PreviousFindingStatus.Closed, "ok") };
        Assert.Equal([VerdictCodes.UnknownPreviousFinding, VerdictCodes.UnknownPreviousFinding], Codes(V(previous: previous), context));
    }

    [Fact]
    public void Validate_PreviousAnsweredTwice_DuplicateId()
    {
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.Closed, "ok"), new PreviousFindingVerdict("F-01", PreviousFindingStatus.Closed, "ok") };
        Assert.Equal([DeliveryCodes.DuplicateId], Codes(V(previous: previous), Context([Known("F-01")])));
    }

    [Theory]
    [InlineData(FindingStatus.Open)]
    [InlineData(FindingStatus.Resolved)]
    [InlineData(FindingStatus.Observation)]
    public void Validate_NewFindingReusesKnownId_FindingIdReused_DLV054(FindingStatus status)
    {
        var context = Context([Known("F-01", status: status)]);
        var previous = status == FindingStatus.Open ? new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.Closed, "ok") } : [];
        Assert.Equal([VerdictCodes.FindingIdReused], Codes(V(ReviewVerdict.ChangesRequested, [F("F-01")], previous), context));
    }

    [Theory]
    [InlineData(FindingSeverity.High)]
    [InlineData(FindingSeverity.Medium)]
    public void Validate_ApprovedWithStillOpenAboveLow_ApprovedWithOpenFinding(FindingSeverity severity)
    {
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.StillOpen, "not fixed") };
        Assert.Equal([VerdictCodes.ApprovedWithOpenFinding], Codes(V(previous: previous), Context([Known("F-01", severity)])));
    }

    [Fact]
    public void Evaluate_ApprovedWithStillOpenLow_ResolvedWithWarning()
    {
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.StillOpen, "minor") };
        var o = Ok(V(previous: previous), Context([Known("F-01", FindingSeverity.Low)]));
        Assert.Equal(ReviewVerdict.Approved, o.EffectiveVerdict);
        Assert.Equal(FindingStatus.Resolved, Assert.Single(o.UpdatedFindings).Status);
        Assert.Contains(o.Warnings, w => w.Code == VerdictCodes.OpenFindingResolved);
    }

    [Fact]
    public void Validate_ApprovedWithUnacknowledgedFlakyPass_Invalid_Q14() =>
        Assert.Equal([VerdictCodes.FlakyNotAcknowledged], Codes(V(), Context(flaky: true)));

    [Fact]
    public void Evaluate_ApprovedWithAcknowledgedFlakyPass_Approved_Q14() =>
        Assert.Equal(ReviewVerdict.Approved, Ok(V(flakyAck: true), Context(flaky: true)).EffectiveVerdict);

    [Fact]
    public void Validate_ChangesRequestedWithFlakyUnacknowledged_Valid() =>
        Assert.Empty(Codes(V(ReviewVerdict.ChangesRequested, [F()]), Context(flaky: true)));

    [Fact]
    public void Evaluate_OnlyLowConfidenceMedium_ConvertedToApprovedAsObservation_DLV053()
    {
        var finding = F(confidence: FindingConfidence.Low);
        var o = Ok(V(ReviewVerdict.ChangesRequested, [finding]));
        Assert.Equal(ReviewVerdict.Approved, o.EffectiveVerdict);
        Assert.Empty(o.Blocking);
        Assert.Equal(finding, Assert.Single(o.Observations));
        Assert.Contains(o.Warnings, w => w.Code == VerdictCodes.ConvertedToApproved);
    }

    [Fact]
    public void Evaluate_OnlyLowSeverity_ConvertedToApproved_DLV053() =>
        Assert.Equal(ReviewVerdict.Approved, Ok(V(ReviewVerdict.ChangesRequested, [F(severity: FindingSeverity.Low)])).EffectiveVerdict);

    [Fact]
    public void Evaluate_LowConfidenceHighUnderChangesRequested_StillBlocks_DLV056()
    {
        var o = Ok(V(ReviewVerdict.ChangesRequested, [F(severity: FindingSeverity.High, confidence: FindingConfidence.Low)]));
        Assert.Equal(ReviewVerdict.ChangesRequested, o.EffectiveVerdict);
        Assert.Equal("F-01", Assert.Single(o.Blocking).Id);
        Assert.Empty(o.Observations);
        Assert.Equal(FindingStatus.Open, Assert.Single(o.UpdatedFindings).Status);
    }

    [Fact]
    public void Evaluate_LowConfidenceMediumBesideLowConfidenceHigh_OnlyMediumIsObservation_DLV053()
    {
        var o = Ok(V(ReviewVerdict.ChangesRequested, [F("F-01", FindingSeverity.High, confidence: FindingConfidence.Low), F("F-02", confidence: FindingConfidence.Low)]));
        Assert.Equal(ReviewVerdict.ChangesRequested, o.EffectiveVerdict);
        Assert.Equal("F-01", Assert.Single(o.Blocking).Id);
        Assert.Equal("F-02", Assert.Single(o.Observations).Id);
        Assert.Equal([("F-01", FindingStatus.Open), ("F-02", FindingStatus.Observation)], o.UpdatedFindings.Select(f => (f.Id, f.Status)));
    }

    [Fact]
    public void Evaluate_NothingBlockingButCriterionUnmet_KeptChangesRequested_DLV053()
    {
        var o = Ok(V(ReviewVerdict.ChangesRequested, [F(confidence: FindingConfidence.Low)], criteria: [C(1), C(2, CriterionStatus.NotMet), C(3)]));
        Assert.Equal(ReviewVerdict.ChangesRequested, o.EffectiveVerdict);
        Assert.Empty(o.Blocking);
        Assert.Contains(o.Warnings, w => w.Code == VerdictCodes.NothingBlocking);
    }

    [Fact]
    public void Evaluate_NothingBlockingButFlakyUnacknowledged_KeptChangesRequested_Q14() =>
        Assert.Equal(ReviewVerdict.ChangesRequested, Ok(V(ReviewVerdict.ChangesRequested, [F(severity: FindingSeverity.Low)]), Context(flaky: true)).EffectiveVerdict);

    [Fact]
    public void Evaluate_LowConfidenceBesideBlocking_OnlyTheConfidentOneBlocks_DLV053()
    {
        var o = Ok(V(ReviewVerdict.ChangesRequested, [F("F-01"), F("F-02", confidence: FindingConfidence.Low)]));
        Assert.Equal(ReviewVerdict.ChangesRequested, o.EffectiveVerdict);
        Assert.Equal("F-01", Assert.Single(o.Blocking).Id);
        Assert.Equal("F-02", Assert.Single(o.Observations).Id);
    }

    [Fact]
    public void Evaluate_FindingsUnderApproval_AreObservations_DLV053()
    {
        var o = Ok(V(findings: [F(), F("F-02", FindingSeverity.Low)]));
        Assert.Equal(2, o.Observations.Count);
        Assert.All(o.UpdatedFindings, f => Assert.Equal(FindingStatus.Observation, f.Status));
    }

    [Theory]
    [InlineData("src/Kodemancer.Core/Delivery/Review/ReviewContract.cs")] // exact
    [InlineData("ReviewContract.cs")] // cited suffix of a changed file
    [InlineData("Review/ReviewContract.cs")]
    [InlineData("reviewcontract.CS")] // Windows rules: case-insensitive
    [InlineData(".\\src\\Kodemancer.Core\\Delivery\\Review\\ReviewContract.cs")] // backslashes and ./
    [InlineData("/home/me/repo/tests/ATests.cs")] // changed file is a suffix of the cited path
    [InlineData("")] // blank: unsure
    [InlineData("src/*.cs")] // glob: ambiguous
    [InlineData("../other/Thing.cs")] // parent segment: ambiguous
    [InlineData("src/Thing.cs:12")] // line glued to the path: ambiguous
    public void Evaluate_MediumCitedInsideDiffOrAmbiguous_StillBlocks_Q14(string path)
    {
        var o = Ok(V(ReviewVerdict.ChangesRequested, [F(path: path)]));
        Assert.Equal(ReviewVerdict.ChangesRequested, o.EffectiveVerdict);
        Assert.Single(o.Blocking);
    }

    [Theory]
    [InlineData("Contract.cs")] // suffix only off a segment boundary
    [InlineData("src/Other/Unrelated.cs")]
    [InlineData("C:/repo/src/Unrelated.cs")]
    public void Evaluate_MediumOutsideDiff_DemotedToObservation_Q14(string path)
    {
        var o = Ok(V(ReviewVerdict.ChangesRequested, [F(path: path)]));
        Assert.Equal(ReviewVerdict.Approved, o.EffectiveVerdict);
        Assert.Single(o.Observations);
        Assert.Equal(FindingStatus.Observation, Assert.Single(o.UpdatedFindings).Status);
    }

    [Fact]
    public void Evaluate_HighOutsideDiff_NeverDemoted_DLV056() =>
        Assert.Single(Ok(V(ReviewVerdict.ChangesRequested, [F(severity: FindingSeverity.High, path: "src/Missing.cs")])).Blocking);

    [Fact]
    public void Evaluate_EmptyChangedFileList_NoDemotion() =>
        Assert.Single(Ok(V(ReviewVerdict.ChangesRequested, [F(path: "src/Unrelated.cs")]), Context(changed: [])).Blocking);

    [Fact]
    public void Evaluate_TwoReviews_FindingsKeptByIdAcrossRounds_DLV054()
    {
        // Review 1: two blocking findings and one observation.
        var first = Ok(V(ReviewVerdict.ChangesRequested, [F("F-01"), F("F-02", FindingSeverity.High), F("F-03", confidence: FindingConfidence.Low)]));
        Assert.Equal(["F-01", "F-02"], first.Blocking.Select(f => f.Id));
        Assert.Equal(
            [("F-01", FindingStatus.Open), ("F-02", FindingStatus.Open), ("F-03", FindingStatus.Observation)],
            first.UpdatedFindings.Select(f => (f.Id, f.Status)));
        Assert.Equal("src/Kodemancer.Core/Delivery/Review/ReviewContract.cs:4", first.UpdatedFindings[0].Location);

        // Review 2: F-01 closed, F-02 still open, the observation's id cannot come back, F-04 is new.
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.Closed, "fixed"), new PreviousFindingVerdict("F-02", PreviousFindingStatus.StillOpen, "same") };
        var reuse = V(ReviewVerdict.ChangesRequested, [F("F-03")], previous);
        Assert.Equal([VerdictCodes.FindingIdReused], Codes(reuse, Context(first.UpdatedFindings)));

        var second = Ok(V(ReviewVerdict.ChangesRequested, [F("F-04")], previous), Context(first.UpdatedFindings));
        Assert.Equal(ReviewVerdict.ChangesRequested, second.EffectiveVerdict);
        Assert.Equal(["F-02", "F-04"], second.Blocking.Select(f => f.Id));
        Assert.Equal(
            [("F-01", FindingStatus.Resolved), ("F-02", FindingStatus.Open), ("F-03", FindingStatus.Observation), ("F-04", FindingStatus.Open)],
            second.UpdatedFindings.Select(f => (f.Id, f.Status)));
    }

    [Fact]
    public void Evaluate_ChangesRequestedWithOnlyStillOpen_ValidAndBlocks()
    {
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.StillOpen, "same") };
        var o = Ok(V(ReviewVerdict.ChangesRequested, previous: previous), Context([Known("F-01")]));
        Assert.Equal("F-01", Assert.Single(o.Blocking).Id);
        Assert.Equal(FindingStatus.Open, Assert.Single(o.UpdatedFindings).Status);
    }

    [Fact]
    public void Evaluate_ApprovalClosingEverything_ResolvesAllOpen_DLV054()
    {
        var previous = new[] { new PreviousFindingVerdict("F-01", PreviousFindingStatus.Closed, "fixed") };
        var known = new[] { Known("F-01"), Known("F-00", status: FindingStatus.Resolved), Known("F-05", status: FindingStatus.Observation) };
        var o = Ok(V(previous: previous), Context(known));
        Assert.Equal([FindingStatus.Resolved, FindingStatus.Resolved, FindingStatus.Observation], o.UpdatedFindings.Select(f => f.Status));
    }

    [Theory]
    [InlineData(ReviewVerdict.Approved)]
    [InlineData(ReviewVerdict.ChangesRequested)]
    public void Evaluate_WeakensChecks_RaisesEscalation_Blueprint41(ReviewVerdict verdict)
    {
        var findings = verdict == ReviewVerdict.Approved ? [] : new[] { F() };
        var o = Ok(V(verdict, findings, weakens: true, weakensDetail: "Removes the parser test."));
        Assert.True(o.EscalateWeakenedChecks);
        Assert.Equal(verdict, o.EffectiveVerdict);
        Assert.DoesNotContain(o.Warnings, w => w.Code == VerdictCodes.WeakensChecksWithoutDetail);
    }

    [Fact]
    public void Evaluate_WeakensChecksWithoutDetail_EscalatesWithWarning()
    {
        var o = Ok(V(weakens: true));
        Assert.True(o.EscalateWeakenedChecks);
        Assert.Contains(o.Warnings, w => w.Code == VerdictCodes.WeakensChecksWithoutDetail);
    }

    [Fact]
    public void Validate_SeveralViolations_AllReturnedForTheOneRepair_RPL005()
    {
        var v = V(findings: [F("F-01", FindingSeverity.High, scenario: null), F("F-01")], criteria: [C(1, CriterionStatus.NotMet), C(9)]);
        var codes = Codes(v, Context(flaky: true));
        Assert.Equal(
            new[] { DeliveryCodes.DuplicateId, VerdictCodes.HighWithoutFailureScenario, VerdictCodes.ApprovedWithHigh, VerdictCodes.UnknownCriterion,
                VerdictCodes.CriterionNotMet, VerdictCodes.CriterionMissing, VerdictCodes.CriterionMissing, VerdictCodes.FlakyNotAcknowledged }.Order(),
            codes.Order());
    }
}
