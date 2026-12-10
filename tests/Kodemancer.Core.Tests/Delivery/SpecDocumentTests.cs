using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class SpecDocumentTests
{
    /// <summary>Normalized to LF: a Windows checkout gives this source (and the raw literal) CRLF.</summary>
    internal static readonly string ValidSpec = """
        ---
        id: M2
        title: Delivery with proof
        status: DRAFT
        ---

        ## Context
        Some context.

        ## Approach
        The approach.

        ## Assumptions
        - defaults chosen

        ## Global Acceptance Criteria
        1. A spec is delivered unattended.
        2. A killed run resumes
           to the same end state.
        """.ReplaceLineEndings("\n");

    private static string Code(string text) => SpecDocument.Parse(text).Error.Code;

    [Fact]
    public void Parse_ValidSpec_ReadsFieldsSectionsAndCriteria_RPL015_RPL016()
    {
        var spec = SpecDocument.Parse(ValidSpec).Value;
        Assert.Equal("M2", spec.Id);
        Assert.Equal("Delivery with proof", spec.Title);
        Assert.Equal(SpecStatus.Draft, spec.Status);
        Assert.Equal("Some context.", spec.Context);
        Assert.Equal("The approach.", spec.Approach);
        Assert.Equal("- defaults chosen", spec.Assumptions);
        Assert.Equal(
            [new GlobalCriterion("G1", "A spec is delivered unattended."), new GlobalCriterion("G2", "A killed run resumes to the same end state.")],
            spec.GlobalCriteria);
        Assert.Empty(spec.Warnings);
    }

    [Fact]
    public void Parse_ExplicitGRefs_KeepsTheirNumbers_RPL016()
    {
        var spec = SpecDocument.Parse(ValidSpec.Replace("1. A spec", "G3: A spec", StringComparison.Ordinal)).Value;
        Assert.Equal("G3", spec.GlobalCriteria[0].Ref);
    }

    [Fact]
    public void Parse_CrlfAndBom_ParsesLikeLf()
    {
        var spec = SpecDocument.Parse("﻿" + ValidSpec.Replace("\n", "\r\n", StringComparison.Ordinal)).Value;
        Assert.Equal("M2", spec.Id);
        Assert.Equal(2, spec.GlobalCriteria.Count);
    }

    [Fact]
    public void Parse_TestCommandField_IsUnknownFieldWarning_RPL015_Principle9()
    {
        var spec = SpecDocument.Parse(ValidSpec.Replace("status: DRAFT", "status: DRAFT\ntest_command: dotnet test", StringComparison.Ordinal)).Value;
        var warning = Assert.Single(spec.Warnings);
        Assert.Equal(DeliveryCodes.UnknownField, warning.Code);
        Assert.Contains("test_command", warning.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_NoFrontMatter_IsMissingFrontMatter() =>
        Assert.Equal(DeliveryCodes.MissingFrontMatter, Code("# Title\n\n## Context\n"));

    [Fact]
    public void Parse_NoClosingDelimiter_IsUnterminatedFrontMatter() =>
        Assert.Equal(DeliveryCodes.UnterminatedFrontMatter, Code("---\nid: M2\ntitle: x\n"));

    [Theory]
    [InlineData("---\nid: [unclosed\n---\n")]
    [InlineData("---\nid: a\nid: b\n---\n")]
    [InlineData("---\n- just\n- a list\n---\n")]
    public void Parse_BadYaml_IsInvalidYaml(string text) => Assert.Equal(DeliveryCodes.InvalidYaml, Code(text));

    [Fact]
    public void Parse_EmptyFrontMatter_IsMissingField() => Assert.Equal(DeliveryCodes.MissingField, Code("---\n---\n## Context\n"));

    [Fact]
    public void Parse_TitleAsList_IsWrongType() =>
        Assert.Equal(DeliveryCodes.WrongType, Code(ValidSpec.Replace("title: Delivery with proof", "title: [a, b]", StringComparison.Ordinal)));

    [Theory]
    [InlineData("-lead")]
    [InlineData("has.dot")]
    [InlineData("a/b")]
    public void Parse_InvalidId_IsInvalidId_DLV007(string id) =>
        Assert.Equal(DeliveryCodes.InvalidId, Code(ValidSpec.Replace("id: M2", "id: \"" + id + "\"", StringComparison.Ordinal)));

    [Fact]
    public void Parse_UnknownStatus_IsUnknownStatus_RPL015() =>
        Assert.Equal(DeliveryCodes.UnknownStatus, Code(ValidSpec.Replace("status: DRAFT", "status: draft", StringComparison.Ordinal)));

    [Fact]
    public void Parse_MissingAssumptions_IsMissingSection_RPL016() =>
        Assert.Equal(DeliveryCodes.MissingSection, Code(ValidSpec.Replace("## Assumptions", "## Notes", StringComparison.Ordinal)));

    [Fact]
    public void Parse_HeadingInsideCodeFence_IsNotASection_RPL016()
    {
        var text = ValidSpec.Replace("## Assumptions", "```\n## Assumptions\n```", StringComparison.Ordinal);
        Assert.Equal(DeliveryCodes.MissingSection, Code(text));
    }

    [Theory]
    [InlineData("T01", true)]
    [InlineData("a_b-9", true)]
    [InlineData("", false)]
    [InlineData("-x", false)]
    [InlineData("x.y", false)]
    [InlineData("é", false)]
    public void IsValid_Ids_FollowTheRule_DLV007(string id, bool valid) => Assert.Equal(valid, DeliveryIds.IsValid(id));

    [Fact]
    public void IsValid_LengthLimit_Is64_DLV007()
    {
        Assert.True(DeliveryIds.IsValid(new string('a', 64)));
        Assert.False(DeliveryIds.IsValid(new string('a', 65)));
    }
}
