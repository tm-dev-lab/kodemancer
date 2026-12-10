using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>The start screen (S1-S2): the checklist's model step and the recent list.</summary>
public sealed class StartViewModelTests : IDisposable
{
    private readonly ShellHarness _h = new();

    [Fact]
    public async Task Refresh_NoConnection_PlanningIsBlockedWithTheCode()
    {
        using var shell = _h.Shell();

        await shell.Start.RefreshAsync();

        Assert.False(shell.Start.HasConnections);
        Assert.False(shell.Start.CanPlan);
        Assert.Equal(StartViewModel.NoModelConnection, shell.Start.PlanBlockedCode);
    }

    /// <summary>Owner, 2026-12-10: opening a project and reading its Board never need a model.</summary>
    [Fact]
    public async Task OpenProject_NoConnection_StillOpens()
    {
        using var repo = AppFixtures.Live();
        using var shell = _h.Shell();
        await shell.Start.RefreshAsync();

        await shell.OpenPathAsync(repo.Root);

        Assert.Equal("board:content", shell.SceneState);
    }

    [Fact]
    public async Task Refresh_ThreeConnections_IsConnectedAndCanPlan()
    {
        _h.Connections.Value = 3;
        using var shell = _h.Shell();

        await shell.Start.RefreshAsync();

        Assert.Equal(("Connected · 3", true, null), (shell.Start.ConnectedText, shell.Start.CanPlan, shell.Start.PlanBlockedCode));
    }

    [Fact]
    public async Task Refresh_RecentProjects_ShowsEachFolderState()
    {
        using var live = AppFixtures.Live();
        using var plain = AppFixtures.Base();
        var store = new RecentProjectsStore(_h.DataDir);
        store.Add(Path.Combine(_h.DataDir, "docs-site"), ShellHarness.Now.AddDays(-3));
        store.Add(plain.Root, ShellHarness.Now.AddDays(-2));
        store.Add(live.Root, ShellHarness.Now.AddMinutes(-3));
        using var shell = _h.Shell();

        await shell.Start.RefreshAsync();

        Assert.True(shell.Start.RecentLoaded);
        Assert.Equal(3, shell.Start.RecentCount);
        Assert.Equal(("invoicer", "Today 14:02", RecentStatusTone.Attention), (shell.Start.Recent[0].Name, shell.Start.Recent[0].When, shell.Start.Recent[0].Tone));
        Assert.Equal(ShellText.NoActiveFeature, shell.Start.Recent[1].Status);
        Assert.Equal((ShellText.FolderNotFound, "7 Dec"), (shell.Start.Recent[2].Status, shell.Start.Recent[2].When));
    }

    [Fact]
    public async Task RemoveRecent_DropsTheRowAndTheEntry()
    {
        new RecentProjectsStore(_h.DataDir).Add(Path.Combine(_h.DataDir, "docs-site"), ShellHarness.Now);
        using var shell = _h.Shell();
        await shell.Start.RefreshAsync();

        shell.Start.RemoveRecentCommand.Execute(shell.Start.Recent[0]);

        Assert.Equal((0, false), (shell.Start.RecentCount, shell.Start.HasRecent));
        Assert.Empty(new RecentProjectsStore(_h.DataDir).Load());
    }

    [Fact]
    public async Task OpenProject_PickerCancelled_ChangesNothing()
    {
        using var shell = _h.Shell();
        await shell.InitializeAsync();

        await shell.Start.OpenProjectCommand.ExecuteAsync(null);

        Assert.Equal((1, "start"), (_h.Picker.Opened, shell.SceneState));
    }

    [Fact]
    public async Task OpenProject_PickedRepository_Opens()
    {
        using var repo = AppFixtures.Base();
        _h.Picker.Next = repo.Root;
        using var shell = _h.Shell();

        await shell.Start.OpenProjectCommand.ExecuteAsync(null);

        Assert.Equal(ShellPage.Board, shell.Page);
    }

    public void Dispose() => _h.Dispose();
}
