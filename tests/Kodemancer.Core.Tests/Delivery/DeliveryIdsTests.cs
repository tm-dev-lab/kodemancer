using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class DeliveryIdsTests
{
    [Theory]
    [InlineData("T01")]
    [InlineData("M2-04_b")]
    [InlineData("CONSOLE")]
    [InlineData("COM10")]
    [InlineData("LPT")]
    [InlineData("NULL")]
    public void IsValid_PlainIds_AreValid_DLV007(string id) => Assert.True(DeliveryIds.IsValid(id));

    /// <summary>Ids become folder names (<c>specs/&lt;spec&gt;/</c>, worktrees): Windows device names would open the device.</summary>
    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("Prn")]
    [InlineData("aux")]
    [InlineData("NUL")]
    [InlineData("COM0")]
    [InlineData("com9")]
    [InlineData("LPT0")]
    [InlineData("Lpt9")]
    public void IsValid_WindowsReservedDeviceName_IsInvalid_DLV007(string id) => Assert.False(DeliveryIds.IsValid(id));

    [Theory]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("CON.txt")]
    [InlineData("")]
    [InlineData("-a")]
    [InlineData("../x")]
    public void IsValid_TrailingDotSpaceOrPathChars_IsInvalid_DLV007(string id) => Assert.False(DeliveryIds.IsValid(id));

    [Fact]
    public void TaskParse_ReservedId_IsInvalidId() =>
        Assert.Equal(DeliveryCodes.InvalidId, TaskDocument.Parse(TaskDocumentTests.ValidTask("nul")).Error.Code);
}
