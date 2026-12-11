using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>
/// M3-02: the delivery services return results and write nothing to the console. The full flows run through the CLI's
/// tests (`Kodemancer.Cli.Tests`, which drive these services); here, the failures that need no repository.
/// </summary>
public class DeliveryServicesTests
{
    private static ModelCatalog NoCatalog() => throw new InvalidOperationException("the catalog is loaded only after the config");

    [Fact]
    public void Approve_NotARepository_ReturnsTheErrorWithNothingDone()
    {
        using var box = new HostingSandbox();

        var result = ApprovalService.Approve(box.Context(), box.Repo, "S1");

        Assert.Equal(HostingError.Invalid, result.Error!.Code);
        Assert.Contains("is not a Git repository", result.Error.Message, StringComparison.Ordinal);
        Assert.Null(result.Committed);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Prepare_NotARepository_FailsBeforeLoadingTheCatalog()
    {
        using var box = new HostingSandbox();

        var prepared = DeliveryService.Prepare(box.Context(), box.Repo, new DeliverySettings("S1"), null, NoCatalog);

        Assert.Contains("is not a Git repository", prepared.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unblock_NotARepository_IsAnError()
    {
        using var box = new HostingSandbox();

        var applied = DeliveryService.Unblock(box.Context(), box.Repo, new DeliverySettings("S1"), "T1", "continue", null);

        Assert.Equal(HostingError.Invalid, applied.Error.Code);
    }

    [Fact]
    public void CheckHandoff_NotARepository_IsAnError_M3_13()
    {
        using var box = new HostingSandbox();

        var checkedAgain = DeliveryService.CheckHandoff(box.Context(), box.Repo, "S1");

        Assert.Equal(HostingError.Invalid, checkedAgain.Error.Code);
    }

    [Fact]
    public async Task Plan_NotARepository_FailsBeforeAnyModel()
    {
        using var box = new HostingSandbox();

        var ran = await PlanService.RunAsync(box.Context(), new PlanRequest(box.Repo, "S1"), NoCatalog, null, CancellationToken.None);

        Assert.Contains("is not a Git repository", ran.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetupDone_NotARepository_IsAnError_NotAVerifyFailure()
    {
        using var box = new HostingSandbox();

        var resumed = await SetupDoneService.ResumeAsync(box.Context(), box.Repo, "S1", "T1", CancellationToken.None);

        Assert.Equal(HostingError.Invalid, resumed.Error.Code);
        Assert.NotEqual(RunnerCodes.HostSetupVerifyFailed, resumed.Error.Code);
    }

    [Fact]
    public void Options_CarryTheSettingsAndTheHostSeams_M215()
    {
        var points = new List<string>();
        var context = new HostContext { GetEnv = _ => null, CrashPoint = points.Add };

        var options = DeliveryComposer.Options(new DeliverySettings("S1") { MaxUsd = 2m, FinalVerification = true }, context);

        Assert.Equal(AutonomyMode.Guided, options.Mode);
        Assert.True(options.FinalVerification);
        Assert.Equal(2m, options.SpecBudget!.MaxUsd);
        options.CrashPoint!("x");
        Assert.Equal(["x"], points);
    }

    [Fact]
    public void Options_RefreshHostEnvironment_ReadsTheHostSource_M215()
    {
        var source = new CountingEnvironment();

        DeliveryComposer.Options(new DeliverySettings("S1"), new HostContext { GetEnv = _ => null, HostEnvironment = source }).RefreshHostEnvironment!();

        Assert.Equal(1, source.Reads);
    }

    private sealed class CountingEnvironment : IHostEnvironmentSource
    {
        public int Reads { get; private set; }

        public IReadOnlyDictionary<string, string>? Read()
        {
            Reads++;
            return new Dictionary<string, string>();
        }
    }
}
