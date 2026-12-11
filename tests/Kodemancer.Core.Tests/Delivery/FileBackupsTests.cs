using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Tests.Git;

namespace Kodemancer.Core.Tests.Delivery;

/// <summary>M3-39: backups are content-addressed, verified, listed apart from the state, and Restore puts the exact bytes back.</summary>
public sealed class FileBackupsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
    private readonly GitFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private string Root => _fx.Root;

    private FileBackups Store => new(new DeliveryPaths(Root), "S1");

    [Fact]
    public void Save_VerifiedOnce_UnderTheAppsState_NeverInTheProjectFiles()
    {
        var bytes = Encoding.UTF8.GetBytes("mine\r\n");

        var first = Store.Save("docs/README.md", BackupKind.Yours, bytes, "q1", shown: true, Now).Value;
        var again = Store.Save("docs/README.md", BackupKind.Yours, bytes, "q1", shown: true, Now).Value;

        Assert.Equal(first, again);
        Assert.Single(Store.List().Value);
        Assert.Equal(bytes, Store.Read(first.Sha256).Value);
        Assert.StartsWith(Path.Combine(Root, ".kodemancer", "state"), Store.Folder, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/abs.txt")]
    [InlineData(".git/config")]
    [InlineData("a\\b.txt")]
    public void Save_UnsafePath_Refused(string path) =>
        Assert.Equal(BackupCodes.UnsafePath, Store.Save(path, BackupKind.Yours, [1], "q1", true, Now).Error.Code);

    [Fact]
    public void Restore_ExactBytes_WhatItReplacesBackedUpFirst()
    {
        byte[] mine = [0xEF, 0xBB, 0xBF, (byte)'x', (byte)'\r', (byte)'\n', 0, 1, 2];
        var backup = Store.Save("a.bin", BackupKind.Yours, mine, "q1", true, Now).Value;
        File.WriteAllText(Path.Combine(Root, "a.bin"), "the AI's\n");

        var restored = Store.Restore(Root, backup.Id, Now);

        Assert.True(restored.IsSuccess, restored.ToString());
        Assert.Equal(mine, File.ReadAllBytes(Path.Combine(Root, "a.bin")));
        Assert.Contains(Store.List().Value, b => b.Kind == BackupKind.BeforeRestore && Encoding.UTF8.GetString(Store.Read(b.Sha256).Value) == "the AI's\n");
        Assert.True(Store.Restore(Root, backup.Id, Now).IsSuccess); // idempotent
    }

    [Fact]
    public void Restore_DamagedBackup_Refused_FileUntouched()
    {
        var backup = Store.Save("a.txt", BackupKind.Yours, Encoding.UTF8.GetBytes("mine\n"), "q1", true, Now).Value;
        File.WriteAllText(Path.Combine(Store.Folder, backup.Sha256 + ".bin"), "damaged");
        File.WriteAllText(Path.Combine(Root, "a.txt"), "now\n");

        Assert.Equal(BackupCodes.Damaged, Store.Restore(Root, backup.Id, Now).Error.Code);
        Assert.Equal("now\n", File.ReadAllText(Path.Combine(Root, "a.txt")));
    }
}
