using Kodemancer.Core.Delivery;
using Kodemancer.Hosting;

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
}
