using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

public sealed class RecentProjectsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("km-recent-").FullName;

    private string Folder(string name) => Path.Combine(_dir, name);

    [Fact]
    public void Load_NoFile_IsEmpty() => Assert.Empty(new RecentProjectsStore(_dir).Load());

    [Fact]
    public void Load_DamagedFile_IsEmptyNotAnError()
    {
        File.WriteAllText(Path.Combine(_dir, RecentProjectsStore.FileName), "{ not json");

        Assert.Empty(new RecentProjectsStore(_dir).Load());
    }

    [Fact]
    public void Add_SameFolderAgain_MovesItToTheTopOnce()
    {
        var store = new RecentProjectsStore(_dir);
        store.Add(Folder("a"), Now.AddHours(-2));
        store.Add(Folder("b"), Now.AddHours(-1));

        store.Add(Folder("a"), Now);

        Assert.Equal([Folder("a"), Folder("b")], store.Load().Select(r => r.Path));
    }

    [Fact]
    public void Add_EleventhFolder_KeepsTheTenNewest()
    {
        var store = new RecentProjectsStore(_dir);
        for (var i = 0; i < 11; i++)
            Assert.True(store.Add(Folder("p" + i), Now.AddMinutes(i)).IsSuccess);

        var paths = store.Load().Select(r => r.Path).ToList();

        Assert.Equal(RecentProjectsStore.Max, paths.Count);
        Assert.Equal(Folder("p10"), paths[0]);
        Assert.DoesNotContain(Folder("p0"), paths);
    }

    [Fact]
    public void Remove_DropsTheFolderOnly()
    {
        var store = new RecentProjectsStore(_dir);
        store.Add(Folder("a"), Now.AddHours(-1));
        store.Add(Folder("b"), Now);

        Assert.True(store.Remove(Folder("b")).IsSuccess);

        Assert.Equal([Folder("a")], store.Load().Select(r => r.Path));
    }

    [Theory]
    [InlineData(2026, 12, 10, 14, 2, "Today 14:02")]
    [InlineData(2026, 12, 8, 9, 0, "8 Dec")]
    [InlineData(2025, 11, 3, 9, 0, "3 Nov 2025")]
    public void FormatWhen_IsTheFramesWords(int y, int m, int d, int h, int min, string expected) =>
        Assert.Equal(expected, RecentProjectRow.FormatWhen(new DateTimeOffset(y, m, d, h, min, 0, TimeSpan.Zero), Now));

    [Fact]
    public void From_MissingFolder_IsFolderNotFoundAndCannotOpen()
    {
        var row = RecentProjectRow.From(new RecentProject(Folder("docs-site"), Now), folderExists: false, snapshot: null, Now);

        Assert.Equal((ShellText.FolderNotFound, RecentStatusTone.Missing, false), (row.Status, row.Tone, row.CanOpen));
        Assert.Equal("Remove from list, docs-site", row.RemoveName);
    }

    [Fact]
    public void StatusOf_LiveFixture_IsRunning()
    {
        using var repo = AppFixtures.Live();

        Assert.Equal(("012 running", RecentStatusTone.Plain), RecentProjectRow.StatusOf(AppFixtures.Read(repo)));
    }

    [Fact]
    public void StatusOf_BlockedFixture_IsBlockedWithNeedsYou()
    {
        using var repo = AppFixtures.Blocked();

        Assert.Equal(("012 stuck · 1 needs you", RecentStatusTone.Attention), RecentProjectRow.StatusOf(AppFixtures.Read(repo)));
    }

    [Fact]
    public void StatusOf_NoActiveFeature_IsPlain()
    {
        using var repo = AppFixtures.Base();

        Assert.Equal((ShellText.NoActiveFeature, RecentStatusTone.Plain), RecentProjectRow.StatusOf(AppFixtures.Read(repo)));
    }

    public void Dispose() => TempTree.Delete(_dir);
}
