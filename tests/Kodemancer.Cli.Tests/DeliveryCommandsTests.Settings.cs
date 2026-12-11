using Kodemancer.Core.Delivery;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Cli.Tests;

/// <summary>
/// M3-15 review note 1: the CLI's deliver reads the project's Settings file too (limits, Supervised), and a damaged one is
/// refused with its code before any model is called, as in the app.
/// </summary>
public sealed partial class DeliveryCommandsTests
{
    private HostContext SettingsHost => new() { GetEnv = name => _box.Env.GetValueOrDefault(name), IsWindows = false };

    [Fact]
    public async Task Deliver_ProjectSettingsDamaged_RefusedWithItsCode_M3_15()
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        var file = ProjectSettingsStore.FileFor(SettingsHost, _box.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ not json");

        Assert.NotEqual(0, await Cli("deliver", "S1"));

        Assert.Contains(ProjectSettingsStore.Unreadable, _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(DeliveryTaskStatus.Todo, State().Tasks[0].Status);
    }

    /// <summary>M3-36 review F-01: a damaged limits file set aside on open, its limit lost: deliver spends nothing.</summary>
    [Fact]
    public async Task Deliver_LimitsLostAfterRepair_RefusedBeforeAnyModel_M3_36()
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        var file = ProjectSettingsStore.FileFor(SettingsHost, _box.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ \"feature_limit_usd\": 5x");
        Assert.Single(SettingsRepair.Repair(SettingsHost, null, _box.Repo, DateTimeOffset.UnixEpoch));

        Assert.NotEqual(0, await Cli("deliver", "S1"));

        Assert.Contains(ProjectSettingsStore.LimitsLostCode, _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(DeliveryTaskStatus.Todo, State().Tasks[0].Status);
    }

    /// <summary>
    /// M3-36 review F-03: a task file edited after approval, then a damaged state rebuilt from Git on open: the approval is
    /// the plan commit's, so deliver parks the task for approval (DLV-005) and no model is called.
    /// </summary>
    [Fact]
    public async Task Deliver_TaskEditedAfterApproval_StateRepaired_WaitsForApproval_M3_36()
    {
        Keys(AllTiers);
        Assert.Equal(0, await Cli("approve", "S1"));
        File.AppendAllText(Paths.TaskFile("S1", "T1"), "2. Also delete the tests.\n");
        File.WriteAllText(Paths.StateFile("S1"), "{ \"spec_id\": \"S1\", broken");
        Assert.Single(ProjectRebuild.RepairDamaged(_box.Repo, DateTimeOffset.UnixEpoch).Rebuilt);

        await Cli("deliver", "S1");

        var task = State().Tasks[0];
        Assert.Equal(DeliveryTaskStatus.NeedsYou, task.Status);
        Assert.Equal(NeedsYouKind.ExternalEdit, Assert.Single(task.NeedsYou).Kind);
    }
}
