using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery;

/// <summary>M3-22d: each try records the effort it ran with and the model's display name; an older state file loads without them.</summary>
public sealed class AttemptRecordTests
{
    [Fact]
    public void Json_EffortAndName_RoundTrip_M3_22d()
    {
        var at = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
        var record = new AttemptRecord(2, TaskTier.Complex, "claude-haiku-5-5", at) { Effort = Effort.High, ModelName = "Haiku 5.5" };

        var json = System.Text.Encoding.UTF8.GetString(DeliveryJson.Serialize(record));
        var back = JsonSerializer.Deserialize<AttemptRecord>(json, DeliveryJson.Options)!;

        Assert.Contains("\"effort\": \"HIGH\"", json, StringComparison.Ordinal);
        Assert.Equal((Effort.High, "Haiku 5.5"), (back.Effort, back.ModelName));
    }

    [Fact]
    public void Json_OldAttempt_LoadsWithNoEffortOrName_M3_22d()
    {
        var back = JsonSerializer.Deserialize<AttemptRecord>(
            """{"number":1,"tier":"simple","model":"m","started_at":"2026-12-11T09:00:00+00:00"}""", DeliveryJson.Options)!;

        Assert.Equal(((Effort?)null, (string?)null, "m"), (back.Effort, back.ModelName, back.Model));
    }
}
