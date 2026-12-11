using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12 review F-04: what comes back after the page moved on, with a UI thread that queues work (not inline). M3-37: the
/// Supervised bar's answers left v1 with it.</summary>
public sealed partial class ReviewViewModelTests
{
    [Fact]
    public async Task OpenInEditor_FolderCannotBeChecked_SaysSo_WithItsCodeBehindDetails_AndOpensNothing()
    {
        using var repo = AppFixtures.Review();
        var h = new Harness();
        using var vm = h.Create();
        await vm.OpenAsync(repo.Root, T03);
        repo.Write(vm.Files[0].Path, "anything");
        Directory.Move(Path.Combine(repo.Root, ".git"), Path.Combine(repo.Root, ".git-moved")); // Git can no longer open it

        await vm.OpenInEditorCommand.ExecuteAsync(null);

        Assert.Equal(ReviewText.CouldNotCheck, vm.EditorNote);
        Assert.Equal(ReviewCodes.GitFailed, vm.EditorProblem?.Code);
        Assert.Empty(h.Opened);
    }

    [Fact]
    public async Task OpenInEditor_ComingBackAfterAnotherTaskOpened_IsDropped()
    {
        using var repo = AppFixtures.ReviewApproved();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = h.Create(ui);
        await ui.DrainUntil(vm.OpenAsync(repo.Root, T03), "T03 shown");

        var open = vm.OpenInEditorCommand.ExecuteAsync(null); // T03's file is not in the folder: it would say so
        var other = vm.OpenAsync(repo.Root, T04);
        await ui.DrainUntil(Task.WhenAll(open, other), "both");

        Assert.Equal(T04, vm.Target);
        Assert.Equal(string.Empty, vm.EditorNote);
        Assert.Empty(h.Opened);
    }
}
