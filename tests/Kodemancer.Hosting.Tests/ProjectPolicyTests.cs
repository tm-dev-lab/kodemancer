using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting.Tests;

/// <summary>Moved from the CLI by M3-02: the project's command settings and the mode override.</summary>
public class ProjectPolicyTests
{
    [Fact]
    public void ModeOverrideStore_InvalidSettings_KeepsTheAskFallback_LTP080()
    {
        var invalid = new FixedStore(new PolicyLoad(CommandPolicy.Empty with { Mode = PermissionMode.Ask }, "invalid"));
        var valid = new FixedStore(new PolicyLoad(CommandPolicy.Empty));

        Assert.Equal(PermissionMode.Ask, new ModeOverrideStore(invalid, PermissionMode.FullAuto).Load().Policy.Mode);
        Assert.Equal(PermissionMode.FullAuto, new ModeOverrideStore(valid, PermissionMode.FullAuto).Load().Policy.Mode);
    }

    /// <summary>
    /// M3-15: Git's working directory ends with a separator and the app's project root does not; both must name the same file,
    /// or the app's command lists and spending limits would never reach a run.
    /// </summary>
    [Fact]
    public void FileFor_TrailingSeparator_SameFile_M3_15()
    {
        using var box = new HostingSandbox();
        var repo = Path.GetFullPath(box.Repo);

        Assert.Equal(ProjectPolicy.FileFor(box.Context(), repo), ProjectPolicy.FileFor(box.Context(), repo + Path.DirectorySeparatorChar));
        Assert.Equal(ProjectSettingsStore.FileFor(box.Context(), repo), ProjectSettingsStore.FileFor(box.Context(), repo + "/"));
    }

    [Fact]
    public void FileFor_IsUnderTheConfigDirAndNeverInTheRepo_LTP079()
    {
        using var box = new HostingSandbox();

        var file = ProjectPolicy.FileFor(box.Context(), Path.GetFullPath(box.Repo));

        Assert.NotNull(file);
        Assert.StartsWith(Path.Combine(box.Home, ".config", "kodemancer", "projects") + Path.DirectorySeparatorChar, file, StringComparison.Ordinal);
        Assert.EndsWith(".commands.json", file, StringComparison.Ordinal);
    }

    [Fact]
    public void FileFor_NoConfigDir_IsNull()
    {
        using var box = new HostingSandbox();
        box.Env.Remove("HOME");

        Assert.Null(ProjectPolicy.FileFor(box.Context(), box.Repo));
        Assert.IsType<InMemoryPolicyStore>(ProjectPolicy.StoreFor(box.Context(), box.Repo));
    }

    private sealed class FixedStore(PolicyLoad load) : IPolicyStore
    {
        public PolicyLoad Load() => load;

        public bool TryAddAllowed(string pattern) => false;
    }
}
