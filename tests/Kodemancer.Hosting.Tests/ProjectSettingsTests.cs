using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting.Tests;

/// <summary>M3-15: the project's spending limits beside its command list; no limit by default (owner). M3-37: Supervised left v1.</summary>
public sealed class ProjectSettingsTests : IDisposable
{
    private readonly HostingSandbox _box = new();

    public void Dispose() => _box.Dispose();

    private HostContext Host => _box.Context();

    [Fact]
    public void Load_NoFile_IsNoLimit()
    {
        var loaded = ProjectSettingsStore.Load(Host, _box.Repo);

        Assert.Equal((ProjectSettings.Default, (string?)null), (loaded.Value.Settings, loaded.Value.Hash));
        Assert.Equal((null, null), (ProjectSettings.Default.TaskLimitUsd, ProjectSettings.Default.FeatureLimitUsd));
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsBesideTheCommandList()
    {
        var saved = ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(3m, 15m), null);

        var loaded = ProjectSettingsStore.Load(Host, _box.Repo).Value;
        Assert.Equal(new ProjectSettings(3m, 15m), loaded.Settings);
        Assert.Equal(saved.Value, loaded.Hash);
        var file = ProjectSettingsStore.FileFor(Host, _box.Repo)!;
        Assert.Equal(Path.GetDirectoryName(ProjectPolicy.FileFor(Host, _box.Repo)), Path.GetDirectoryName(file));
        Assert.False(HostPaths.IsInside(file, _box.Repo, windows: false)); // never in the repository
    }

    [Fact]
    public void Save_FileChangedSinceLoad_RefusedWithCode()
    {
        var first = ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, 10m), null).Value;
        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, 12m), first).IsSuccess);

        var stale = ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, 20m), first);

        Assert.Equal(ProjectSettingsStore.Changed, stale.Error.Code);
        Assert.Equal(12m, ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings.FeatureLimitUsd);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void Save_LimitNotAboveZero_Refused(double limit)
    {
        var saved = ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings((decimal)limit, null), null);

        Assert.Equal(ProjectSettingsStore.LimitInvalid, saved.Error.Code);
        Assert.False(File.Exists(ProjectSettingsStore.FileFor(Host, _box.Repo)));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"task_limit_usd\": 0}")]
    [InlineData("[]")]
    public void Load_DamagedFile_IsCodedNeverNoLimit(string text)
    {
        var file = ProjectSettingsStore.FileFor(Host, _box.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);

        Assert.Equal(ProjectSettingsStore.Unreadable, ProjectSettingsStore.Load(Host, _box.Repo).Error.Code);
        Assert.Equal(ProjectSettingsStore.Unreadable, ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012")).Error.Code);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(20.0, null, 20.0)]
    [InlineData(null, 15.0, 15.0)]
    [InlineData(20.0, 15.0, 15.0)]
    [InlineData(10.0, 15.0, 10.0)]
    public void Apply_FeatureLimit_TheSmallerOfTheRunsCapAndSettings(double? run, double? limit, double? expected)
    {
        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, (decimal?)limit), null).IsSuccess);

        var applied = ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012") { MaxUsd = (decimal?)run }).Value;

        Assert.Equal((decimal?)expected, applied.MaxUsd);
    }

    [Fact]
    public void Apply_TaskLimit_ReachesTheRunnerOptions()
    {
        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(3m, null), null).IsSuccess);

        var applied = ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012")).Value;
        var options = DeliveryComposer.Options(applied, Host);

        Assert.Equal((3m, (decimal?)null, (AutonomyMode?)null), (applied.TaskMaxUsd!.Value, applied.MaxUsd, applied.Autonomy));
        Assert.Equal(3m, options.TaskBudget!.MaxUsd);
        Assert.Null(options.SpecBudget);
        Assert.Equal(AutonomyMode.Guided, options.Mode);
    }

    [Fact]
    public void Load_OldFileSayingSupervised_ReadsAsGuided_KeepsTheLimits_AndTheKeyGoesOnSave_M3_37()
    {
        // A settings file written before Supervised left v1: no error, no data lost, nothing copied aside; the run is Guided.
        var file = ProjectSettingsStore.FileFor(Host, _box.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{\n  \"task_limit_usd\": 3,\n  \"feature_limit_usd\": 15,\n  \"supervised\": true\n}");

        var loaded = ProjectSettingsStore.Load(Host, _box.Repo);
        var applied = ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012")).Value;

        Assert.Equal(new ProjectSettings(3m, 15m), loaded.Value.Settings);
        Assert.True(ProjectSettingsStore.Parses(File.ReadAllBytes(file))); // never taken for a damaged file (M3-36's repair)
        Assert.Equal(AutonomyMode.Guided, DeliveryComposer.Options(applied, Host).Mode);
        Assert.Null(applied.Autonomy);
        Assert.Equal([file], Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + "*"));

        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, loaded.Value.Settings with { TaskLimitUsd = 4m }, loaded.Value.Hash).IsSuccess);
        Assert.DoesNotContain("supervised", File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Equal(new ProjectSettings(4m, 15m), ProjectSettingsStore.Load(Host, _box.Repo).Value.Settings);
    }

    [Fact]
    public void Apply_ARunThatNamedItsMode_KeepsIt()
    {
        Assert.True(ProjectSettingsStore.Save(Host, _box.Repo, new ProjectSettings(null, null), null).IsSuccess);

        var applied = ProjectSettingsStore.Apply(Host, _box.Repo, new DeliverySettings("012") { Autonomy = AutonomyMode.Autonomous }).Value;

        Assert.Equal(AutonomyMode.Autonomous, applied.Autonomy);
    }

    [Fact]
    public void Apply_NoFile_ChangesNothing()
    {
        var settings = new DeliverySettings("012") { MaxUsd = 5m };

        Assert.Equal(settings, ProjectSettingsStore.Apply(Host, _box.Repo, settings).Value);
        Assert.Null(DeliveryComposer.Options(new DeliverySettings("012"), Host).TaskBudget); // owner: no limit by default
    }
}

/// <summary>M3-15 (M1-19): keys written by the app go straight to the credential store, with the CLI's rules.</summary>
public sealed class ConnectionKeysTests : IDisposable
{
    private readonly HostingSandbox _box = new();

    public void Dispose() => _box.Dispose();

    private static ConnectionConfig Claude => new("claude", ProtocolFamily.AnthropicMessages, null, "credman:Kodemancer/claude") { Lab = "anthropic" };

    [Fact]
    public void Save_AKey_IsInTheStoreOnlyAndTheStateReadsSaved()
    {
        var host = _box.Context();
        Assert.Equal(KeyState.Missing, ConnectionKeys.State(host, Claude));

        var saved = ConnectionKeys.Save(host, Claude, "  " + HostingSandbox.FakeKey + " ");

        Assert.True(saved.Stored);
        Assert.Null(saved.Warning);
        Assert.Equal(HostingSandbox.FakeKey, _box.Keys.Items["Kodemancer/claude"]);
        Assert.Equal(KeyState.Saved, ConnectionKeys.State(host, Claude));
        Assert.DoesNotContain(HostingSandbox.FakeKey, saved.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Save_EmptyKey_RefusedAndNothingStored(string key)
    {
        Assert.Equal(ConnectionKeys.KeyEmpty, ConnectionKeys.Save(_box.Context(), Claude, key).Code);
        Assert.Empty(_box.Keys.Items);
    }

    [Fact]
    public void Save_UnexpectedShape_StoredWithAWarning()
    {
        var saved = ConnectionKeys.Save(_box.Context(), Claude, "sk-" + "test-other");

        Assert.Equal((true, KeyChecks.KeyShapeUnexpected), (saved.Stored, saved.Warning));
    }

    [Fact]
    public void Save_NoStoreOrAForeignTarget_RefusedWithCodes()
    {
        Assert.Equal("credman_unsupported", ConnectionKeys.Save(_box.Context(noCredentialStore: true), Claude, HostingSandbox.FakeKey).Code);
        Assert.Equal(ConnectionKeys.TargetForeign, ConnectionKeys.Save(_box.Context(), Claude with { KeyRef = "credman:Other/claude" }, HostingSandbox.FakeKey).Code);
        Assert.Equal(ConnectionKeys.NoKeyNeeded, ConnectionKeys.Save(_box.Context(), Claude with { KeyRef = null }, HostingSandbox.FakeKey).Code);
        Assert.Equal(KeyState.NotNeeded, ConnectionKeys.State(_box.Context(), Claude with { KeyRef = null }));
        Assert.Equal(KeyState.Unsupported, ConnectionKeys.State(_box.Context(noCredentialStore: true), Claude));
    }

    [Fact]
    public void Save_StoreFails_CodedCredmanFailed()
    {
        var host = new HostContext { GetEnv = _ => null, Credentials = new FailingStore() };

        Assert.Equal("credman_failed", ConnectionKeys.Save(host, Claude, HostingSandbox.FakeKey).Code);
        Assert.Equal(KeyState.Failed, ConnectionKeys.State(host, Claude));
    }

    private sealed class FailingStore : ICredentialStore
    {
        public string? Read(string target) => throw new CredentialStoreException("read", 5);

        public void Write(string target, string secret) => throw new CredentialStoreException("write", 5);

        public bool Delete(string target) => false;
    }
}
