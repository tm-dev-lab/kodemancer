using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Fix;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>
/// M3-33: the fix services return results. The full flow (held, planned, approved, built, checked again) is proven in the
/// Core's <c>FixApprovalTests</c> and through the app's view models; here, the failures that need no repository.
/// </summary>
public class FixServiceTests
{
    private static ModelCatalog NoCatalog() => throw new InvalidOperationException("the catalog is loaded only after the config");

    [Fact]
    public async Task PlanAsync_NotARepository_IsAnErrorBeforeTheCatalog()
    {
        using var box = new HostingSandbox();

        var planned = await FixService.PlanAsync(box.Context(), box.Repo, new FixPlanRequest("S1"), NoCatalog, null, null, CancellationToken.None);

        Assert.Equal(HostingError.Invalid, planned.Error.Code);
        Assert.Contains("is not a Git repository", planned.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Approve_NotARepository_IsAnError()
    {
        using var box = new HostingSandbox();

        var approved = FixService.Approve(box.Context(), box.Repo, "S1");

        Assert.Equal(HostingError.Invalid, approved.Error.Code);
    }

    [Fact]
    public void Remaining_NoLimit_NoBudget_WithALimit_WhatIsLeft()
    {
        using var box = new HostingSandbox();
        var paths = new DeliveryPaths(box.Repo);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.SpendFile("S1"))!);
        File.WriteAllText(paths.SpendFile("S1"), "not a spend line\n"); // skipped lines are not spend

        Assert.Null(FixService.Remaining(paths, "S1", null).Value);
        Assert.Equal(15.00m, FixService.Remaining(paths, "S1", 15.00m).Value!.MaxUsd);
    }
}
