namespace Kodemancer.Hosting.Tests;

/// <summary>M1-19 (moved by M3-02): the key store lives in Hosting; Credential Manager only on Windows.</summary>
public class CredentialStoreTests
{
    [Fact]
    public void System_OffWindows_HasNoCredentialStore_M119()
    {
        var context = HostContext.System();

        Assert.Equal(OperatingSystem.IsWindows(), context.Credentials is WindowsCredentialStore);
        Assert.Equal(OperatingSystem.IsWindows(), context.IsWindows);
    }

    /// <summary>The real Credential Manager: write, read and delete a throwaway target (Windows CI only).</summary>
    [Fact]
    public void WindowsCredentialStore_RealRoundTrip_M119()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Credential Manager exists only on Windows; windows-latest CI runs this
        }
        var target = "Kodemancer/test-" + Guid.NewGuid().ToString("N");
        var key = "sk-" + "test-" + Guid.NewGuid().ToString("N");
        var store = new WindowsCredentialStore();
        try
        {
            Assert.Null(store.Read(target));
            store.Write(target, key);
            Assert.Equal(key, store.Read(target));
            Assert.True(store.Delete(target));
            Assert.Null(store.Read(target));
            Assert.False(store.Delete(target));
        }
        finally
        {
            store.Delete(target);
        }
    }
}
