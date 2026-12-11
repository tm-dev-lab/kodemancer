using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12 review F-04: what comes back after the page moved on, with a UI thread that queues work (not inline).</summary>
public sealed partial class ReviewViewModelTests
{
    /// <summary>
    /// Review F-04, with a UI thread that queues work: an answer that comes back after the page moved to another task is
    /// dropped from the page (no "Accepted" on the other task, no reread of the old one), Show resets the bar at once, and
    /// nothing on the page changes off the UI thread, even while the new task is still being read. The answer is saved in
    /// this project, so the feature still goes on (AnswerSaved, the shell's Kick).
    /// </summary>
    [Fact]
    public async Task Answer_ComingBackAfterAnotherTaskOpened_IsDropped_AndNothingChangesOffTheUiThread()
    {
        using var repo = AppFixtures.ReviewSupervised();
        using var ui = new QueuedDispatcher();
        using var answerGate = new ManualResetEventSlim();
        using var loadGate = new ManualResetEventSlim(true);
        var h = new Harness { Answer = () => { answerGate.Wait(); return null; }, LoadGate = loadGate };
        using var vm = h.Create(ui);
        var saved = 0;
        vm.AnswerSaved += () => saved++;
        await ui.DrainUntil(vm.OpenAsync(repo.Root, T04), "T04 shown");

        var accept = vm.AcceptCommand.ExecuteAsync(null);
        Assert.True(vm.Answering);
        loadGate.Reset(); // T03's read waits: the page has no facts while the answer comes back
        var other = vm.OpenAsync(repo.Root, T03);
        Assert.False(vm.Answering); // Show resets the bar at once
        var offUi = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (!ui.OnUiThread)
                offUi.Add(e.PropertyName);
        };

        answerGate.Set();
        await ui.DrainUntil(accept, "the answer");
        loadGate.Set();
        await ui.DrainUntil(other, "T03 shown");

        Assert.Equal([("T04", "accept", (string?)null)], h.Answers);
        Assert.Empty(offUi);
        Assert.Equal((T03, ReviewState.Content), (vm.Target, vm.State));
        Assert.Equal(string.Empty, vm.AnswerText);
        Assert.False(vm.Answering);
        Assert.Equal(1, saved);
    }

    [Fact]
    public async Task Answer_Saved_SaysSo_AndChangesNothingOffTheUiThread()
    {
        using var repo = AppFixtures.ReviewSupervised();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = h.Create(ui);
        var saved = 0;
        vm.AnswerSaved += () => saved++;
        await ui.DrainUntil(vm.OpenAsync(repo.Root, T04), "T04 shown");

        var accept = vm.AcceptCommand.ExecuteAsync(null);
        var offUi = new List<string?>();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) =>
        {
            changed.Add(e.PropertyName);
            if (!ui.OnUiThread)
                offUi.Add(e.PropertyName);
        };
        await ui.DrainUntil(accept, "the answer and its reread");

        Assert.Empty(offUi);
        Assert.Equal((ReviewText.Accepted, false, 1), (vm.AnswerText, vm.Answering, saved));
        Assert.Contains(nameof(ReviewViewModel.Answering), changed);
        Assert.Equal(ReviewState.Content, vm.State);
    }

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
        using var repo = AppFixtures.ReviewSupervised();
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
