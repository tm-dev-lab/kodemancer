using Kodemancer.Hosting.Delivery;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting.Tests;

/// <summary>M3-36: a damaged settings file is copied aside (kept), reset to its defaults, and the line outlives the reset.</summary>
public sealed class SettingsRepairTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 30, 0, TimeSpan.Zero);

    private readonly HostingSandbox _box = new();

    public void Dispose() => _box.Dispose();

    private HostContext Host => _box.Context();

    private static string[] CopiesOf(string file) => Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + SettingsRepair.CopyMarker + "*");

    private static string Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    [Fact]
    public void Repair_ServicesFileNotJson_CopiedAsideAndReset_TheLineShows()
    {
        var config = _box.WriteConfig("{ \"connections\": [ oops");

        var done = SettingsRepair.Repair(Host, null, null, Now);

        var reset = Assert.Single(done);
        Assert.Equal(SettingsFileKind.AiServices, reset.Kind);
        Assert.False(File.Exists(config));
        Assert.Equal("{ \"connections\": [ oops", File.ReadAllText(reset.Copy)); // the person's bytes, kept
        Assert.Equal([reset.Copy], CopiesOf(config));
        Assert.True(SettingsRepair.WasReset(config));
    }

    [Fact]
    public void Repair_LimitsTheStoreRefuses_RebuiltAndMarkedLost_RunsRefused()
    {
        var file = Write(ProjectSettingsStore.FileFor(Host, _box.Repo)!, "{\"task_limit_usd\": -4}");
        Assert.False(ProjectSettingsStore.Load(Host, _box.Repo).IsSuccess);

        var reset = Assert.Single(SettingsRepair.Repair(Host, _box.ConfigPath, _box.Repo, Now));

        Assert.Equal(SettingsFileKind.Limits, reset.Kind);
        var loaded = ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings;
        Assert.True(loaded.LimitsLost);
        Assert.Equal(ProjectSettingsStore.LimitsLostCode, ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012")).Error.Code);
        Assert.Equal("{\"task_limit_usd\": -4}", File.ReadAllText(Assert.Single(CopiesOf(file))));
    }

    /// <summary>Review F-01: a person who set a limit never runs without one; one whose values all read is never stopped.</summary>
    [Fact]
    public void Repair_LimitsPartlyBad_GoodValuesKept_RunsWithThem()
    {
        Write(ProjectSettingsStore.FileFor(Host, _box.Repo)!, "{\n  \"task_limit_usd\": null,\n  \"feature_limit_usd\": 12.5,\n  \"supervised\": true,\n  \"extra\": [oops\n}");

        Assert.Single(SettingsRepair.Repair(Host, _box.ConfigPath, _box.Repo, Now));

        var loaded = ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings;
        Assert.Equal((null, 12.5m, true, false), (loaded.TaskLimitUsd, loaded.FeatureLimitUsd, loaded.Supervised, loaded.LimitsLost));
        var applied = ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012") { MaxUsd = 30m });
        Assert.Equal(12.5m, applied.Value.MaxUsd);
    }

    [Theory]
    [InlineData("{ broken", null, null, true)]
    [InlineData("{\"task_limit_usd\": 2, \"feature_limit_usd\": 10\n", 2.0, 10.0, false)]
    [InlineData("{\"task_limit_usd\": 2, \"feature_limit_usd\": 0}", 2.0, null, true)]
    [InlineData("{\"task_limit_usd\": 2x, \"feature_limit_usd\": null}", null, null, true)]
    public void Salvage_ReadsWhatStillReads(string damaged, double? task, double? feature, bool lost)
    {
        var (bytes, limitsLost) = ProjectSettingsStore.Salvage(System.Text.Encoding.UTF8.GetBytes(damaged));

        Assert.Equal(lost, limitsLost);
        Assert.True(ProjectSettingsStore.Parses(bytes));
        var file = Write(ProjectSettingsStore.FileFor(Host, _box.Repo)!, System.Text.Encoding.UTF8.GetString(bytes));
        var loaded = ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings;
        Assert.Equal(((decimal?)task, (decimal?)feature, lost), (loaded.TaskLimitUsd, loaded.FeatureLimitUsd, loaded.LimitsLost));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Save_LimitsLostKeptOnlyWhenAsked()
    {
        Write(ProjectSettingsStore.FileFor(Host, _box.Repo)!, "{ broken");
        Assert.Single(SettingsRepair.Repair(Host, null, _box.Repo, Now));
        var hash = ProjectSettingsStore.Load(Host, _box.Repo).Value.Hash;

        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, null, true) { FeatureLimitLost = true }, hash).IsSuccess);
        Assert.True(ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings.LimitsLost); // a mode change keeps the stop
        hash = ProjectSettingsStore.Load(Host, _box.Repo).Value.Hash;
        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, null, true), hash).IsSuccess);
        Assert.False(ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings.LimitsLost); // "No limit", saved on purpose
    }

    [Fact]
    public void Repair_CommandListNotAnObject_RebuiltEmpty_FullAutoOff()
    {
        var file = Write(ProjectPolicy.FileFor(Host, _box.Repo)!, "[1, 2]");

        var reset = Assert.Single(SettingsRepair.Repair(Host, _box.ConfigPath, _box.Repo, Now));

        Assert.Equal(SettingsFileKind.Commands, reset.Kind);
        var load = ProjectPolicy.StoreFor(Host, _box.Repo).Load();
        Assert.True(load.ResetAfterDamage);
        Assert.Empty(load.Policy.Allowed);
        Assert.Equal("[1, 2]", File.ReadAllText(Assert.Single(CopiesOf(file))));
    }

    /// <summary>Review F-02: Autonomous after a commands reset: no Full auto, and a pattern denied before stays denied.</summary>
    [Fact]
    public void Repair_CommandsCutShort_DeniedKept_AutonomousRunsNothingUnasked()
    {
        Write(ProjectPolicy.FileFor(Host, _box.Repo)!,
            "{\"mode\": \"full_auto\", \"allowed_commands\": [\"dotnet build\"], \"denied_commands\": [\"curl *\", \"git push\"");

        Assert.Single(SettingsRepair.Repair(Host, null, _box.Repo, Now));

        var load = new ModeOverrideStore(ProjectPolicy.StoreFor(Host, _box.Repo), PermissionMode.FullAuto).Load();
        Assert.NotEqual(PermissionMode.FullAuto, load.Policy.Mode);
        Assert.NotNull(load.Warning);
        Assert.Contains("dotnet build", load.Policy.Allowed);
        Assert.Contains("curl *", load.Policy.Denied);
        Assert.Equal(Verdict.Deny, CommandEvaluator.Evaluate(["curl", "https://example.invalid"], load.Policy, AgentRole.Developer, windows: false).Verdict);
        Assert.Equal(Verdict.NeedsApproval, CommandEvaluator.Evaluate(["make"], load.Policy, AgentRole.Developer, windows: false).Verdict);
    }

    [Fact]
    public void Repair_CommandsThenListChanged_MarkerCleared_ModeAgain()
    {
        Write(ProjectPolicy.FileFor(Host, _box.Repo)!, "{\"mode\": \"ask\", \"allowed_commands\": [");
        Assert.Single(SettingsRepair.Repair(Host, null, _box.Repo, Now));
        var store = ProjectPolicy.StoreFor(Host, _box.Repo);
        Assert.Equal(PermissionMode.Ask, store.Load().Policy.Mode);

        Assert.True(store.TryAddAllowed("dotnet test"));

        var load = store.Load();
        Assert.False(load.ResetAfterDamage);
        Assert.Null(load.Warning);
        Assert.Equal(PermissionMode.FullAuto, new ModeOverrideStore(store, PermissionMode.FullAuto).Load().Policy.Mode);
    }

    [Fact]
    public void Repair_WholeFiles_LeftAlone_NoCopy()
    {
        var config = _box.WriteConfig(HostingSandbox.AnthropicConfig);
        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(2m, 10m, false), null).IsSuccess);

        var done = SettingsRepair.Repair(Host, null, _box.Repo, Now);

        Assert.Empty(done);
        Assert.True(File.Exists(config));
        Assert.Empty(CopiesOf(config));
        Assert.Equal(10m, ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings.FeatureLimitUsd);
        Assert.False(SettingsRepair.WasReset(config));
    }

    [Fact]
    public void Repair_WholeJsonTheLoaderDoesNotKnow_NotDamage_LeftAlone()
    {
        var config = _box.WriteConfig("{\"connections\": [{\"id\": \"x\", \"kind\": \"from_a_newer_version\"}]}");

        Assert.Empty(SettingsRepair.Repair(Host, null, null, Now));
        Assert.True(File.Exists(config));
    }

    [Fact]
    public void WasReset_SavedAgainAfterTheReset_LineEnds()
    {
        var file = _box.WriteConfig("not json");
        var reset = Assert.Single(SettingsRepair.Repair(Host, null, null, Now));
        File.SetLastWriteTimeUtc(reset.Copy, DateTime.UtcNow.AddMinutes(-1)); // clear of the file system's clock resolution
        Assert.True(SettingsRepair.WasReset(file));

        _box.WriteConfig(HostingSandbox.AnthropicConfig);

        Assert.False(SettingsRepair.WasReset(file));
    }

    [Fact]
    public void Repair_DamagedTwiceAtTheSameTime_BothCopiesKept()
    {
        var file = Write(ProjectPolicy.FileFor(Host, _box.Repo)!, "first");
        Assert.Single(SettingsRepair.Repair(Host, null, _box.Repo, Now));
        Write(file, "second");

        Assert.Single(SettingsRepair.Repair(Host, null, _box.Repo, Now));

        Assert.Equal(["first", "second"], CopiesOf(file).Order(StringComparer.Ordinal).Select(File.ReadAllText));
    }

    [Fact]
    public void ResetIfDamaged_FileChangedMeanwhile_Kept()
    {
        var file = Write(ProjectPolicy.FileFor(Host, _box.Repo)!, "broken");

        var reset = SettingsRepair.ResetIfDamaged(SettingsFileKind.Commands, file, bytes =>
        {
            File.WriteAllText(file, "{}"); // another window saves while the bytes are judged
            return SettingsRepair.NotAnObject(bytes);
        }, Now);

        Assert.Null(reset);
        Assert.Equal("{}", File.ReadAllText(file));
    }

    [Fact]
    public void NotAnObject_ObjectWithByteOrderMark_IsAnObject()
    {
        Assert.False(SettingsRepair.NotAnObject([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}']));
        Assert.True(SettingsRepair.NotAnObject("\"text\""u8.ToArray()));
        Assert.True(SettingsRepair.NotAnObject([]));
    }
}
