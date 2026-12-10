using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class TaskDocumentTests
{
    /// <summary>Normalized to LF: a Windows checkout gives this source (and the raw literal) CRLF.</summary>
    internal static string ValidTask(string id = "T01") => $$"""
        ---
        id: {{id}}
        title: Parse the files
        depends_on: [T00]
        scope:
          - src/Delivery/**
        tier: normal
        skills: [csharp]
        proof:
          - dotnet build
          - scripts/test.sh --filter Delivery
        covers: [G1]
        ---

        ## Objective
        Implements `Approach`.

        ## Acceptance Criteria
        1. The parser reads the fields.
        2) Bad input is a coded result
           and never throws.

        ```
        3. not a criterion inside a fence
        ```
        """.ReplaceLineEndings("\n");

    private static string Code(string text) => TaskDocument.Parse(text).Error.Code;

    private static string Replace(string from, string to) => ValidTask().Replace(from, to, StringComparison.Ordinal);

    [Fact]
    public void Parse_ValidTask_ReadsEveryField_RPL017()
    {
        var task = TaskDocument.Parse(ValidTask()).Value;
        Assert.Equal("T01", task.Id);
        Assert.Equal("Parse the files", task.Title);
        Assert.Equal(["T00"], task.DependsOn);
        Assert.Equal(["src/Delivery/**"], task.Scope);
        Assert.Equal(TaskTier.Normal, task.Tier);
        Assert.Equal(["csharp"], task.Skills);
        Assert.Equal(["dotnet build", "scripts/test.sh --filter Delivery"], task.Proof);
        Assert.Equal(["G1"], task.Covers);
        Assert.Equal("Implements `Approach`.", task.Objective);
        Assert.Empty(task.Warnings);
    }

    [Fact]
    public void Parse_NumberedCriteria_JoinsContinuationsAndIgnoresFences_RPL018()
    {
        var task = TaskDocument.Parse(ValidTask()).Value;
        Assert.Equal(["The parser reads the fields.", "Bad input is a coded result and never throws."], task.Criteria);
    }

    [Fact]
    public void Parse_CrlfAndBom_ParsesLikeLf()
    {
        var crlf = TaskDocument.Parse("﻿" + ValidTask().Replace("\n", "\r\n", StringComparison.Ordinal)).Value;
        var lf = TaskDocument.Parse(ValidTask()).Value;
        Assert.Equal(lf.Proof, crlf.Proof);
        Assert.Equal(lf.Criteria, crlf.Criteria);
        Assert.Equal(lf.Objective, crlf.Objective);
    }

    [Fact]
    public void Parse_OptionalListsAbsent_AreEmpty()
    {
        var text = Replace("depends_on: [T00]\n", "").Replace("skills: [csharp]\n", "", StringComparison.Ordinal);
        var task = TaskDocument.Parse(text).Value;
        Assert.Empty(task.DependsOn);
        Assert.Empty(task.Skills);
    }

    [Theory]
    [InlineData("simple", TaskTier.Simple)]
    [InlineData("complex", TaskTier.Complex)]
    public void Parse_Tiers_FollowBlueprint(string tier, TaskTier expected) =>
        Assert.Equal(expected, TaskDocument.Parse(Replace("tier: normal", "tier: " + tier)).Value.Tier);

    [Fact]
    public void Parse_UnknownField_IsWarning_RPL015()
    {
        var task = TaskDocument.Parse(Replace("tier: normal", "tier: normal\nstatus: DONE")).Value;
        Assert.Equal(DeliveryCodes.UnknownField, Assert.Single(task.Warnings).Code);
    }

    [Fact]
    public void Parse_UnknownTier_IsUnknownTier() => Assert.Equal(DeliveryCodes.UnknownTier, Code(Replace("tier: normal", "tier: mechanical")));

    [Theory]
    [InlineData("proof: []")]
    [InlineData("proof:")]
    [InlineData("proof: ['  ']")]
    public void Parse_EmptyProof_IsEmptyProof_Principle9(string proof)
    {
        var text = Replace("proof:\n  - dotnet build\n  - scripts/test.sh --filter Delivery", proof);
        Assert.Equal(DeliveryCodes.EmptyProof, Code(text));
    }

    [Fact]
    public void Parse_ProofAsScalar_IsWrongType() =>
        Assert.Equal(DeliveryCodes.WrongType, Code(Replace("proof:\n  - dotnet build\n  - scripts/test.sh --filter Delivery", "proof: dotnet build")));

    [Fact]
    public void Parse_ScopeAsMapping_IsWrongType() =>
        Assert.Equal(DeliveryCodes.WrongType, Code(Replace("scope:\n  - src/Delivery/**", "scope:\n  a: b")));

    [Fact]
    public void Parse_MissingTier_IsMissingField() => Assert.Equal(DeliveryCodes.MissingField, Code(Replace("tier: normal\n", "")));

    [Fact]
    public void Parse_InvalidDependency_IsInvalidId_DLV007() =>
        Assert.Equal(DeliveryCodes.InvalidId, Code(Replace("depends_on: [T00]", "depends_on: [\"--upload-pack=x\"]")));

    [Fact]
    public void Parse_InvalidId_IsInvalidId_DLV007() => Assert.Equal(DeliveryCodes.InvalidId, Code(ValidTask("../T01")));

    [Fact]
    public void Parse_MissingObjective_IsMissingSection_RPL017() =>
        Assert.Equal(DeliveryCodes.MissingSection, Code(Replace("## Objective", "## Goal")));

    [Fact]
    public void Parse_NoNumberedCriterion_IsNoCriteria_RPL018()
    {
        var text = ValidTask()[..ValidTask().IndexOf("1. The parser", StringComparison.Ordinal)] + "- a bullet, not numbered\n";
        Assert.Equal(DeliveryCodes.NoCriteria, Code(text));
    }

    [Fact]
    public void Parse_NoFrontMatter_IsMissingFrontMatter() => Assert.Equal(DeliveryCodes.MissingFrontMatter, Code("## Objective\nx"));

    [Fact]
    public void TaskSetParse_ValidFiles_KeepsAllTasks()
    {
        var set = TaskSet.Parse([("T01.md", ValidTask("T01")), ("T02.md", ValidTask("T02"))]);
        Assert.Equal(["T01", "T02"], set.Tasks.Select(t => t.Id));
        Assert.Empty(set.Problems);
    }

    [Fact]
    public void TaskSetParse_IdNotFileName_IsIdMismatch()
    {
        var set = TaskSet.Parse([("T09.md", ValidTask("T01"))]);
        Assert.Empty(set.Tasks);
        Assert.Equal(DeliveryCodes.IdMismatch, Assert.Single(set.Problems).Error.Code);
    }

    [Fact]
    public void TaskSetParse_IdsDifferingOnlyInCase_AreDuplicateId_DLV007()
    {
        var set = TaskSet.Parse([("t01.md", ValidTask("t01")), ("T01.md", ValidTask("T01")), ("T02.md", ValidTask("T02"))]);
        Assert.Equal(["T02"], set.Tasks.Select(t => t.Id));
        Assert.Equal(2, set.Problems.Count);
        Assert.All(set.Problems, p => Assert.Equal(DeliveryCodes.DuplicateId, p.Error.Code));
    }

    [Fact]
    public void TaskSetParse_BadFile_IsReportedWithItsName()
    {
        var set = TaskSet.Parse([("T03.md", "no front matter")]);
        var problem = Assert.Single(set.Problems);
        Assert.Equal("T03.md", problem.FileName);
        Assert.Equal(DeliveryCodes.MissingFrontMatter, problem.Error.Code);
    }
}
