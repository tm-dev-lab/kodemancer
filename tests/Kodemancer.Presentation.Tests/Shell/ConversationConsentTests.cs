using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-15 review F-01: the plan's "How it runs" switch reads the consent that covers the feature, the project's (Settings)
/// included, and its limit line shows the limit the run will use.
/// </summary>
public sealed class ConversationConsentTests
{
    [Fact]
    public async Task ProjectConsentOnly_SwitchReadsAutonomous_GuidedMarksTheFeature_M3_15()
    {
        using var repo = AppFixtures.Planning();
        var paths = new DeliveryPaths(repo.Root);
        Assert.True(AutonomyConsents.Record(paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", ShellHarness.Now, null)).IsSuccess);
        var rig = new ConversationRig(settingsCap: _ => 20m);
        var vm = rig.ViewModel;

        await vm.OpenAsync(repo.Root, "015");

        Assert.True(vm.IsAutonomous);
        Assert.Equal("$20.00", vm.Pane!.Limit); // Settings' feature limit binds: the project consent has none

        await vm.ChooseAutonomousCommand.ExecuteAsync(null);
        Assert.False(vm.Consent.IsOpen); // already Autonomous: no second dialog

        await vm.ChooseGuidedCommand.ExecuteAsync(null);

        Assert.False(vm.IsAutonomous);
        Assert.Null(AutonomyConsents.Covering(paths, "015"));
        Assert.NotNull(AutonomyConsents.ForProject(paths)); // the project's yes stays for the other features
    }

    [Fact]
    public async Task FeatureConsentAndSettingsLimit_ShowsTheSmaller_M3_15()
    {
        using var repo = AppFixtures.Planning();
        Assert.True(AutonomyConsents.Record(new DeliveryPaths(repo.Root), new AutonomyConsent(ConsentScope.Feature, "015", "Ana", ShellHarness.Now, 30m)).IsSuccess);
        var vm = new ConversationRig(settingsCap: _ => 25m).ViewModel;

        await vm.OpenAsync(repo.Root, "015");

        Assert.Equal("$25.00", vm.Pane!.Limit);
    }
}
