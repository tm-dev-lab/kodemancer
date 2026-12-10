using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class SpecHeaderTests
{
    [Fact]
    public void Parse_Idea_ReadsTitleAndDateWithoutSections()
    {
        var header = SpecHeader.Parse("---\nid: \"014\"\ntitle: An idea\nstatus: IDEA\ndate: 2026-12-08\n---\n").Value;

        Assert.Equal(("014", "An idea", "2026-12-08"), (header.Id, header.Title, header.Date));
        Assert.True(header.IsIdea);
    }

    [Fact]
    public void Parse_Spec_KeepsTheRawStatusAndNoDate()
    {
        var header = SpecHeader.Parse(SpecDocumentTests.ValidSpec).Value;

        Assert.Equal(("M2", "DRAFT", null), (header.Id, header.Status, header.Date));
        Assert.False(header.IsIdea);
    }

    [Theory]
    [InlineData("no front matter", DeliveryCodes.MissingFrontMatter)]
    [InlineData("---\nid: X1\ntitle: t\n---\n", DeliveryCodes.MissingField)]
    [InlineData("---\nid: ../x\ntitle: t\nstatus: IDEA\n---\n", DeliveryCodes.InvalidId)]
    [InlineData("---\nid: X1\ntitle: [t\n", DeliveryCodes.UnterminatedFrontMatter)]
    public void Parse_BadHeader_IsCodedError(string text, string code) => Assert.Equal(code, SpecHeader.Parse(text).Error.Code);
}
