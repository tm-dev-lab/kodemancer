using Kodemancer.Core.Binding;

namespace Kodemancer.Hosting.Tests;

/// <summary>Moved from the CLI by M3-02: config locations, config loading and key resolution (M1-19).</summary>
public class ConfigFileTests
{
    [Fact]
    public void DefaultConfigFile_OnWindows_IsUnderAppData()
    {
        using var box = new HostingSandbox();
        box.Env["APPDATA"] = Path.Combine(box.Root, "AppData");

        Assert.Equal(Path.Combine(box.Root, "AppData", "Kodemancer", "config.json"), HostPaths.DefaultConfigFile(box.Context(windows: true)));
    }

    [Fact]
    public void DefaultConfigFile_WithXdg_UsesXdgConfigHome()
    {
        using var box = new HostingSandbox();
        box.Env["XDG_CONFIG_HOME"] = Path.Combine(box.Root, "xdg");

        Assert.Equal(Path.Combine(box.Root, "xdg", "kodemancer", "config.json"), HostPaths.DefaultConfigFile(box.Context()));
    }

    [Fact]
    public void DefaultPaths_WithOnlyHome_UseDotConfigAndDotLocalShare()
    {
        using var box = new HostingSandbox();

        Assert.Equal(box.ConfigPath, HostPaths.DefaultConfigFile(box.Context()));
        Assert.Equal(Path.Combine(box.Home, ".local", "share", "kodemancer", "sessions"), HostPaths.SessionsDirectory(box.Context()));
    }

    [Fact]
    public void SessionsDirectory_OnWindows_IsUnderLocalAppData()
    {
        using var box = new HostingSandbox();
        box.Env["LOCALAPPDATA"] = Path.Combine(box.Root, "Local");

        Assert.Equal(Path.Combine(box.Root, "Local", "Kodemancer", "sessions"), HostPaths.SessionsDirectory(box.Context(windows: true)));
    }

    [Fact]
    public void Load_ConfigInsideTheRepo_IsRefused()
    {
        using var box = new HostingSandbox();
        var path = box.WriteConfig(HostingSandbox.AnthropicConfig, Path.Combine(box.Repo, "sub", "config.json"));

        var r = ConfigFile.Load(box.Context(), path, box.Repo);

        Assert.Equal("config_in_repo", r.Error.Code);
    }

    [Fact]
    public void Load_ConfigReachedThroughALinkIntoTheRepo_IsRefused()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // creating a symbolic link needs a privilege the Windows runner may not have
        }
        using var box = new HostingSandbox();
        box.WriteConfig(HostingSandbox.AnthropicConfig, Path.Combine(box.Repo, "config.json"));
        var link = Path.Combine(box.Root, "link");
        Directory.CreateSymbolicLink(link, box.Repo);

        var r = ConfigFile.Load(box.Context(), Path.Combine(link, "config.json"), box.Repo);

        Assert.Equal("config_in_repo", r.Error.Code);
    }

    [Fact]
    public void Load_ConfigOutsideTheRepo_Parses()
    {
        using var box = new HostingSandbox();
        box.WriteConfig(HostingSandbox.AnthropicConfig);

        var r = ConfigFile.Load(box.Context(), null, box.Repo);

        Assert.Equal(box.ConfigPath, r.Value.Path);
        Assert.Equal(2, r.Value.Config.Connections.Count);
    }

    [Fact]
    public void Load_MissingFile_IsConfigNotFound()
    {
        using var box = new HostingSandbox();

        Assert.Equal("config_not_found", ConfigFile.Load(box.Context(), null, null).Error.Code);
    }

    [Fact]
    public void Resolve_DefaultTarget_ReadsKodemancerSlashConnection_M119()
    {
        using var box = new HostingSandbox();
        box.SetKey("claude", "  " + HostingSandbox.FakeKey + "\n");

        Assert.Equal(HostingSandbox.FakeKey, new KeyResolver(box.Context()).Resolve("credman:Kodemancer/claude", "claude").Value.Reveal());
    }

    [Fact]
    public void Resolve_ExplicitCredmanTarget_IsReadAsWritten_M119()
    {
        using var box = new HostingSandbox();
        box.Keys.Write("Kodemancer.Claude", HostingSandbox.FakeKey);
        var keys = new KeyResolver(box.Context());

        Assert.Equal(HostingSandbox.FakeKey, keys.Resolve("credman:Kodemancer.Claude", "claude").Value.Reveal());
        Assert.Equal(new BindingError("credman_missing", "claude"), keys.Resolve("credman:Other", "claude").Error);
    }

    [Fact]
    public void Resolve_NoCredentialStore_IsCredmanUnsupported()
    {
        using var box = new HostingSandbox();

        Assert.Equal(new BindingError("credman_unsupported", "claude"),
            new KeyResolver(box.Context(noCredentialStore: true)).Resolve("credman:Kodemancer/claude", "claude").Error);
    }
}
