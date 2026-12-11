using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tests.Permissions;

public sealed class FilePolicyStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("km-policy-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string SettingsPath => Path.Combine(_dir, "permissions.json");

    [Fact]
    public void Load_MissingFile_IsEmptyAllowlistMode()
    {
        var load = new FilePolicyStore(SettingsPath).Load();
        Assert.Null(load.Warning);
        Assert.Equal(PermissionMode.Allowlist, load.Policy.Mode);
    }

    [Fact]
    public void Load_ValidFile_ReadsListsAndMode_LTP071()
    {
        File.WriteAllText(SettingsPath, """{"mode":"full_auto","allowed_commands":["cargo  test*"],"denied_commands":["rm *"]}""");
        var load = new FilePolicyStore(SettingsPath).Load();
        var policy = load.Policy;
        Assert.Null(load.Warning);
        Assert.Null(load.Notice);
        Assert.Equal(PermissionMode.FullAuto, policy.Mode);
        Assert.Equal(["cargo test*"], policy.Allowed);
        Assert.Equal(["rm *"], policy.Denied);
    }

    [Fact]
    public void Load_LegacyTestCommand_IsIgnoredWithANotice_BlueprintPrinciple9()
    {
        File.WriteAllText(SettingsPath, """{"mode":"full_auto","allowed_commands":["git status"],"test_command":"dotnet test"}""");
        var load = new FilePolicyStore(SettingsPath).Load();
        Assert.Null(load.Warning);
        Assert.Contains("test_command", load.Notice, StringComparison.Ordinal);
        Assert.Equal(PermissionMode.FullAuto, load.Policy.Mode);
        Assert.Equal(["git status"], load.Policy.Allowed);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"mode":"yolo"}""")]
    [InlineData("""{"mode":"full_auto","allowed_commands":[null]}""")]
    [InlineData("[]")]
    public void Load_InvalidFile_FullAutoOffWithWarning_LTP080(string content)
    {
        File.WriteAllText(SettingsPath, content);
        var load = new FilePolicyStore(SettingsPath).Load();
        Assert.NotNull(load.Warning);
        Assert.Equal(PermissionMode.Ask, load.Policy.Mode);
    }

    [Fact]
    public void TryAddAllowed_PersistsAndIsIdempotent_KeepsOtherFields_LTP079()
    {
        File.WriteAllText(SettingsPath, """{"mode":"ask","extra":42}""");
        var store = new FilePolicyStore(SettingsPath);
        Assert.True(store.TryAddAllowed("npm run lint"));
        Assert.True(store.TryAddAllowed("npm run lint"));
        var policy = store.Load().Policy;
        Assert.Equal(["npm run lint"], policy.Allowed);
        Assert.Equal(PermissionMode.Ask, policy.Mode);
        Assert.Contains("\"extra\": 42", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(_dir)); // no temp file left behind.
    }

    [Fact]
    public void TryAddAllowed_NewFile_IsCreated_LTP079()
    {
        var store = new FilePolicyStore(SettingsPath);
        Assert.True(store.TryAddAllowed("make"));
        Assert.Equal(["make"], store.Load().Policy.Allowed);
    }

    [Fact]
    public async Task TryAddAllowed_Concurrent_KeepsEveryEntry_LTP079()
    {
        var store = new FilePolicyStore(SettingsPath);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => store.TryAddAllowed("make t" + i))));
        Assert.Equal(20, store.Load().Policy.Allowed.Count);
    }

    [Fact]
    public void TryAddAllowed_InvalidJson_IsNotPersisted_LTP079()
    {
        File.WriteAllText(SettingsPath, "{broken");
        Assert.False(new FilePolicyStore(SettingsPath).TryAddAllowed("make"));
        Assert.Equal("{broken", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void TryAddAllowed_SymlinkedSettings_IsNotPersisted_LTP079()
    {
        var real = Path.Combine(_dir, "real.json");
        File.WriteAllText(real, "{}");
        try
        {
            File.CreateSymbolicLink(SettingsPath, real);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows without symlink privilege: nothing to prove here.
        }
        Assert.False(new FilePolicyStore(SettingsPath).TryAddAllowed("make"));
        Assert.Equal("{}", File.ReadAllText(real));
    }

    [Fact]
    public void TryAddAllowed_KeepsFileMode_LTP079()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // ACLs are kept by File.Replace; covered by the Windows CI job behavior.
        }
        File.WriteAllText(SettingsPath, "{}");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(SettingsPath, mode);
        Assert.True(new FilePolicyStore(SettingsPath).TryAddAllowed("make"));
        Assert.Equal(mode, File.GetUnixFileMode(SettingsPath));
    }

    [Fact]
    public void TryChange_AddAndRemoveOnBothLists_KeepsOtherFields_M3_15()
    {
        File.WriteAllText(SettingsPath, """{"mode":"allowlist","allowed_commands":["git status"],"note":"mine"}""");
        var store = new FilePolicyStore(SettingsPath);

        Assert.True(store.TryChange(FilePolicyStore.AllowedField, "npm test *", add: true));
        Assert.True(store.TryChange(FilePolicyStore.DeniedField, "rm *", add: true));
        Assert.True(store.TryChange(FilePolicyStore.AllowedField, "git status", add: false));
        Assert.True(store.TryChange(FilePolicyStore.AllowedField, "npm test *", add: true)); // idempotent

        var policy = store.Load().Policy;
        Assert.Equal(["npm test *"], policy.Allowed);
        Assert.Equal(["rm *"], policy.Denied);
        Assert.Contains("\"note\": \"mine\"", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void TryChange_UnreadableFile_NeverWrittenOver_LTP080()
    {
        File.WriteAllText(SettingsPath, "not json");
        var store = new FilePolicyStore(SettingsPath);

        Assert.False(store.TryChange(FilePolicyStore.AllowedField, "make", add: true));
        Assert.False(store.TryChange(FilePolicyStore.DeniedField, "make", add: false));
        Assert.Equal("not json", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void TryChange_RemoveFromNoFile_IsDoneWithoutCreatingOne()
    {
        Assert.True(new FilePolicyStore(SettingsPath).TryChange(FilePolicyStore.DeniedField, "rm *", add: false));
        Assert.False(File.Exists(SettingsPath));
    }
}
