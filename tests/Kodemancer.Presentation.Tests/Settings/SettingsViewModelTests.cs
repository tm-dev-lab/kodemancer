using Kodemancer.Core.Delivery;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Settings;

/// <summary>
/// M3-15: the project's part of Settings: spending limits (none by default, owner 2026-12-10), How features run
/// (the project's consent) and Appearance; and follow-ups (a) and (b) of the raise.
/// </summary>
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly SettingsHarness _h = new();

    public void Dispose() => _h.Dispose();

    private ProjectSettings SavedSettings() => ProjectSettingsStore.Load(_h.Host, _h.Repo).Value.Settings;

    [Fact]
    public async Task Limits_ByDefault_EmptyMeaningNoLimit_NothingWritten()
    {
        var vm = await _h.OpenAsync();

        Assert.Equal((string.Empty, string.Empty), (vm.TaskLimitText, vm.FeatureLimitText));
        Assert.Equal(ProjectSettings.Default, SavedSettings());
        Assert.False(File.Exists(ProjectSettingsStore.FileFor(_h.Host, _h.Repo)));
        Assert.True(vm.CanEditProject);
        Assert.Equal("settings:empty", vm.SceneWord);
    }

    [Fact]
    public async Task FeatureLimit_Commit_SavedOutsideTheRepoAndTicks()
    {
        var vm = await _h.OpenAsync();
        var reloads = 0;
        vm.ProjectSettingsSaved += () => reloads++;

        vm.FeatureLimitText = "20";
        vm.CommitFeatureLimit();

        Assert.Equal(20.00m, SavedSettings().FeatureLimitUsd);
        Assert.Equal(("$20.00", 1, 1), (vm.FeatureLimitText, vm.FeatureSaveCount, reloads));
        Assert.StartsWith(_h.Home, ProjectSettingsStore.FileFor(_h.Host, _h.Repo), StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(_h.Repo, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("0", AutonomyText.LimitNotPositive)]
    [InlineData("abc", AutonomyText.LimitNotAnAmount)]
    [InlineData("-5", AutonomyText.LimitNotPositive)]
    public async Task TaskLimit_Invalid_InlineAndNotSaved(string typed, string error)
    {
        var vm = await _h.OpenAsync();

        vm.TaskLimitText = typed;
        Assert.Equal(error, vm.TaskLimitError);
        vm.CommitTaskLimit();

        Assert.Equal(error, vm.TaskLimitError);
        Assert.Null(SavedSettings().TaskLimitUsd);
        Assert.Equal(0, vm.TaskSaveCount);
    }

    [Fact]
    public async Task TaskLimit_ClearedAgain_BackToNoLimit()
    {
        var vm = await _h.OpenAsync();
        vm.TaskLimitText = "$2.50";
        vm.CommitTaskLimit();

        vm.TaskLimitText = string.Empty;
        vm.CommitTaskLimit();

        Assert.Null(SavedSettings().TaskLimitUsd);
        Assert.Equal(2, vm.TaskSaveCount);
    }

    [Fact]
    public async Task Limits_AppliedToEveryRun_SmallerWins()
    {
        var vm = await _h.OpenAsync();
        vm.TaskLimitText = "3";
        vm.CommitTaskLimit();
        vm.FeatureLimitText = "12";
        vm.CommitFeatureLimit();

        var applied = ProjectSettingsStore.Apply(_h.Host, _h.Repo, new DeliverySettings("012") { MaxUsd = 15m }).Value;

        Assert.Equal((12m, 3m), (applied.MaxUsd, applied.TaskMaxUsd));
    }

    [Fact]
    public async Task OldFileSayingSupervised_OpensAsGuided_LimitsShown_NoDamage_M3_37()
    {
        var file = ProjectSettingsStore.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\n  \"task_limit_usd\": 3,\n  \"feature_limit_usd\": null,\n  \"supervised\": true\n}");

        var vm = await _h.OpenAsync();

        Assert.True(vm.IsGuided);
        Assert.False(vm.ShowsLimitsNotice);
        Assert.True(vm.CanEditProject);
        Assert.Equal(ShellText.Usd(3m), vm.TaskLimitText);
        Assert.Equal(new ProjectSettings(3m, null), SavedSettings());
    }

    [Fact]
    public async Task DamagedSettingsFile_CopiedAsideAndReset_LineUntilSavedAgain_M3_36()
    {
        var file = ProjectSettingsStore.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ broken");

        var vm = await _h.OpenAsync();

        Assert.False(vm.LimitsDamaged);
        Assert.True(vm.CanEditProject);
        Assert.True(vm.ShowsLimitsNotice);
        Assert.Equal((SettingsText.LimitsResetTitle, SettingsText.LimitsResetBody), (vm.LimitsNoticeTitle, vm.LimitsNoticeBody));
        Assert.Equal(string.Empty, vm.FeatureLimitText); // no limit now, said in the line
        var copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + SettingsRepair.CopyMarker + "*"));
        Assert.Equal("{ broken", File.ReadAllText(copy));

        vm.FeatureLimitText = "20";
        vm.CommitFeatureLimit();
        Assert.True(vm.ShowsLimitsNotice); // review F-01: the task limit was lost too
        vm.CommitTaskLimit(); // "No limit" for each task, saved on purpose

        Assert.False(vm.ShowsLimitsNotice);
        Assert.Equal(20m, SavedSettings().FeatureLimitUsd);
    }

    [Fact]
    public async Task OpenProject_DamagedLimits_SetAsideBeforeAnyRun_M3_36()
    {
        var file = ProjectSettingsStore.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "[]");

        await new Kodemancer.Presentation.Intake.HostedIntake(_h.Host, _h.ConfigPath).RebuildAsync(_h.Repo, DateTimeOffset.UnixEpoch);

        // Review F-01: the limit could not be read back, so no run starts (the Board says why) until a limit is saved.
        Assert.True(ProjectSettingsStore.Load(_h.Host, _h.Repo).Value.Settings.LimitsLost);
        Assert.Equal(ProjectSettingsStore.LimitsLostCode,
            ProjectSettingsStore.Apply(_h.Host, _h.Repo, new Kodemancer.Hosting.Delivery.DeliverySettings("012")).Error.Code);
        Assert.Equal(RunText.LimitsLost, RunText.NotStarted(ProjectSettingsStore.LimitsLostCode));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + SettingsRepair.CopyMarker + "*"));
    }

    [Fact]
    public async Task LimitsLost_NoLimitSavedAgainOnPurpose_RunsAgain_M3_36()
    {
        var file = ProjectSettingsStore.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ broken");
        var vm = await _h.OpenAsync();
        Assert.True(vm.ShowsLimitsNotice);

        vm.FeatureLimitText = string.Empty; // "No limit", as before the damage: still a decision the person makes
        vm.CommitFeatureLimit();
        vm.CommitTaskLimit();

        Assert.False(vm.ShowsLimitsNotice);
        Assert.False(ProjectSettingsStore.Load(_h.Host, _h.Repo).Value.Settings.LimitsLost);
        Assert.True(ProjectSettingsStore.Apply(_h.Host, _h.Repo, new Kodemancer.Hosting.Delivery.DeliverySettings("012")).IsSuccess);
    }

    /// <summary>Review F-01: only the limit that was lost ends the stop; leaving the recovered field unchanged does not.</summary>
    [Fact]
    public async Task FeatureLimitLost_TaskFieldCommittedUnchanged_StillRefused_M3_36()
    {
        var file = ProjectSettingsStore.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\n  \"task_limit_usd\": 3,\n  \"feature_limit_usd\": 2O\n}");
        var vm = await _h.OpenAsync();
        Assert.True(vm.ShowsLimitsNotice);

        vm.CommitTaskLimit(); // focus passes through the recovered field
        vm.TaskLimitText = "4";
        vm.CommitTaskLimit(); // and even a new task limit

        Assert.True(vm.ShowsLimitsNotice);
        Assert.Equal(ProjectSettingsStore.LimitsLostCode,
            ProjectSettingsStore.Apply(_h.Host, _h.Repo, new Kodemancer.Hosting.Delivery.DeliverySettings("012")).Error.Code);

        vm.FeatureLimitText = "20";
        vm.CommitFeatureLimit();

        Assert.False(vm.ShowsLimitsNotice);
        var saved = ProjectSettingsStore.Load(_h.Host, _h.Repo).Value.Settings;
        Assert.Equal((4m, 20m, false), (saved.TaskLimitUsd, saved.FeatureLimitUsd, saved.LimitsLost));
    }

    [Fact]
    public async Task LimitsPartlyDamaged_ValuesKept_NoLine_M3_36()
    {
        var file = ProjectSettingsStore.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\n  \"task_limit_usd\": 3,\n  \"feature_limit_usd\": 20,\n  oops");

        var vm = await _h.OpenAsync();

        Assert.False(vm.ShowsLimitsNotice);
        Assert.Equal(("$3.00", "$20.00"), (vm.TaskLimitText, vm.FeatureLimitText));
    }

    [Fact]
    public async Task NoProject_LimitsAndModeNeedOne()
    {
        var vm = await _h.OpenAsync(project: false);

        Assert.False(vm.HasProject);
        vm.FeatureLimitText = "20";
        vm.CommitFeatureLimit();
        Assert.Equal(SettingsText.LimitsNeedProject, vm.FeatureLimitError);
        await vm.ChooseAutonomousCommand.ExecuteAsync(null);
        Assert.False(vm.Consent.IsOpen);
    }

    [Fact]
    public async Task Autonomous_AsksForTheProjectThenRecordsAProjectConsentWithoutALimit()
    {
        var vm = await _h.OpenAsync();

        await vm.ChooseAutonomousCommand.ExecuteAsync(null);
        Assert.True(vm.Consent.IsOpen);
        Assert.Equal("Let features in invoicer run on their own?", vm.Consent.Title);
        Assert.False(vm.Consent.ShowsLimit);
        Assert.Equal("settings:consent", vm.SceneWord);
        vm.Consent.AcceptCommand.Execute(null);

        var consent = AutonomyConsents.ForProject(new DeliveryPaths(_h.Repo));
        Assert.Equal((ConsentScope.Project, (string?)null, (decimal?)null), (consent!.Scope, consent.SpecId, consent.SpendLimitUsd));
        Assert.True(vm.IsAutonomous);
        Assert.False(vm.Consent.IsOpen);
    }

    [Fact]
    public async Task Autonomous_Cancelled_StaysGuidedNothingRecorded()
    {
        var vm = await _h.OpenAsync();

        await vm.ChooseAutonomousCommand.ExecuteAsync(null);
        vm.Consent.CancelCommand.Execute(null);

        Assert.True(vm.IsGuided);
        Assert.Null(AutonomyConsents.ForProject(new DeliveryPaths(_h.Repo)));
    }

    [Fact]
    public async Task Guided_WithdrawsTheProjectConsent()
    {
        var paths = new DeliveryPaths(_h.Repo);
        AutonomyConsents.Record(paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", SettingsHarness.Now, null));
        var vm = await _h.OpenAsync();
        Assert.True(vm.IsAutonomous);

        vm.ChooseGuidedCommand.Execute(null);

        Assert.True(vm.IsGuided);
        Assert.Null(AutonomyConsents.ForProject(paths));
    }

    [Fact]
    public async Task Appearance_ThemeAndMotionGoToTheShell()
    {
        var vm = await _h.OpenAsync();

        vm.Theme = ThemeChoice.Light;
        vm.ReducedMotion = true;

        Assert.Equal(new AppPreferences(ThemeChoice.Light, true), _h.Prefs);
        Assert.Null(vm.AppearanceError);
    }

    [Fact]
    public async Task Subpages_OpenAndBack()
    {
        var vm = await _h.OpenAsync();

        vm.OpenCommandsCommand.Execute(null);
        Assert.Equal("settings:commands", vm.SceneWord);
        vm.Back();

        Assert.Equal(SettingsSubpage.Main, vm.Subpage);
    }

    // Follow-ups (a) and (b), with the cap's origin read from Settings.

    private static LaneView Lane(AutonomyConsent? consent, decimal spent, decimal? runCap, bool fromSettings)
    {
        using var repo = AppFixtures.Live();
        var lane = AppFixtures.Read(repo, AppFixtures.Options(null)).Active!;
        var cap = AutonomyConsents.EffectiveCap(runCap, consent);
        return lane with
        {
            Consent = consent,
            Spend = lane.Spend with { Usd = spent, CapUsd = cap, RunCapUsd = runCap, RunCapFromSettings = fromSettings },
        };
    }

    private static AutonomyConsent Consent(ConsentScope scope, decimal? limit) =>
        new(scope, scope == ConsentScope.Feature ? "012" : null, "Ana", SettingsHarness.Now, limit);

    [Fact]
    public void FollowUpA_ProjectConsent_NoRaiseAndSaysWhy()
    {
        var lane = Lane(Consent(ConsentScope.Project, null), 9m, 15m, fromSettings: false);

        Assert.Null(AutonomyDisplay.RaiseFor(lane));
        Assert.Equal(AutonomyText.LimitSetAtOpen, AutonomyDisplay.NoRaiseReason(lane));
    }

    [Fact]
    public void FollowUpA_ProjectConsentWithItsOwnLimit_NoRaiseItBelongsToTheProject()
    {
        var lane = Lane(Consent(ConsentScope.Project, 10m), 9m, null, fromSettings: false);

        Assert.Null(AutonomyDisplay.RaiseFor(lane));
        Assert.Equal(AutonomyText.LimitIsProjects, AutonomyDisplay.NoRaiseReason(lane));
    }

    [Fact]
    public void FollowUpA_ProjectConsentUnderASettingsLimit_RaisedInSettings()
    {
        var lane = Lane(Consent(ConsentScope.Project, null), 9m, 15m, fromSettings: true);

        Assert.Null(AutonomyDisplay.RaiseFor(lane));
        Assert.Equal(AutonomyText.LimitSetInSettings, AutonomyDisplay.NoRaiseReason(lane));
    }

    [Fact]
    public void FollowUpB_RunCapAtOrBelowTheSpend_NoRaiseAndTheSetWhenOpenedReason()
    {
        var lane = Lane(Consent(ConsentScope.Feature, 10m), 16m, 16m, fromSettings: false);

        Assert.Null(AutonomyDisplay.RaiseFor(lane));
        Assert.Equal(AutonomyText.LimitSetAtOpen, AutonomyDisplay.NoRaiseReason(lane));
    }

    [Fact]
    public void FollowUpB_RunCapAboveTheSpend_RaiseUpToIt()
    {
        var lane = Lane(Consent(ConsentScope.Feature, 10m), 9m, 25m, fromSettings: true);

        Assert.Equal(new RaiseFigures(10m, 25m, true), AutonomyDisplay.RaiseFor(lane));
        Assert.Null(AutonomyDisplay.NoRaiseReason(lane));
    }

    [Fact]
    public void SnapshotReader_SettingsLimitBelowTheLaunchCap_IsTheRunCapFromSettings()
    {
        using var repo = AppFixtures.Live();

        var lane = AppFixtures.Read(repo, AppFixtures.Options(15m) with { SettingsCapUsd = () => 12m }).Active!;

        Assert.Equal((12m, true), (lane.Spend.RunCapUsd, lane.Spend.RunCapFromSettings));
    }
}
