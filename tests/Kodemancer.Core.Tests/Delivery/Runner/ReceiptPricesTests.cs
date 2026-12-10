using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M3-27: each receipt records the price source and catalog date of the task's models, or that no price was found.</summary>
public sealed class ReceiptPricesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset CatalogDate = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    private readonly RunnerFixture _fx = new();

    public ReceiptPricesTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Run_PriceLogRecorded_ReceiptStatesSourceDateAndNoPriceFound()
    {
        var file = _fx.Paths.PriceFile(RunnerFixture.Spec);
        PriceLog.Append(file, new PriceRecord(Now.AddDays(-2), "c", "model-normal", false, "no price found", null));
        PriceLog.Append(file, new PriceRecord(Now.AddHours(-1), "c", "model-normal", true, "models.dev (https://models.dev/api.json)", CatalogDate));
        PriceLog.Append(file, new PriceRecord(Now.AddHours(-1), "r", "reviewer-model", false, "no price found", null));
        PriceLog.Append(file, new PriceRecord(Now.AddHours(-1), "x", "unused-model", true, "embedded snapshot", null));

        var report = await _fx.Runner(new RunnerOptions { Clock = () => Now })
            .RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None);

        Assert.Equal(RunEnd.Completed, report.End);
        var bytes = GitTreeReader.ReadFile(_fx.Main, _fx.IntegrationCommit("T1")!, $".kodemancer/specs/{RunnerFixture.Spec}/receipts/T1.json").Value!;
        var prices = Receipt.FromJson(bytes).Value.Prices;
        Assert.Equal(2, prices.Count);
        Assert.Equal(("model-normal", true, CatalogDate), (prices[0].Model, prices[0].Priced, prices[0].CatalogDate!.Value));
        Assert.StartsWith("models.dev", prices[0].Source, StringComparison.Ordinal);
        Assert.Equal(("reviewer-model", false, "r"), (prices[1].Model, prices[1].Priced, prices[1].Connection));
    }

    [Fact]
    public void Read_CutLine_SkippedOthersKept()
    {
        var file = _fx.Paths.PriceFile(RunnerFixture.Spec);
        PriceLog.Append(file, new PriceRecord(Now, "c", "m", true, "embedded snapshot", null));
        File.AppendAllText(file, "{\"recordedAt\":");

        Assert.Equal("m", Assert.Single(PriceLog.Read(file)).Model);
    }

    [Fact]
    public void For_UnpricedThenPricedDuringTheTask_ListsBoth()
    {
        PriceRecord R(int hours, bool priced) => new(Now.AddHours(hours), "c", "m", priced, priced ? "embedded snapshot" : "no price found", null);
        var records = new[] { R(-5, true), R(-3, false), R(-1, true), R(2, false) };

        var during = PriceLog.For(records, ["m"], Now.AddHours(-2), Now);

        Assert.Equal([false, true], during.Select(r => r.Priced));
    }
}
