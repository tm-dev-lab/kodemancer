namespace Kodemancer.Presentation.Tests.Session;

/// <summary>
/// The test UI thread behaves as the app's: work begun on it that awaits something off it resumes on it, through a post. CI
/// M3-39b and the M3-16 gate: <c>ProjectRuns.OpenAsync</c> (the fresh session after Keep working) awaits the session's creation
/// with <c>ConfigureAwait(true)</c>; in the app that resumes on the UI thread, while the test resumed it on a pool thread that
/// posted nothing, so a wait for the fresh session hung whenever the Board's reload had already been drawn.
/// </summary>
public sealed class QueuedDispatcherTests
{
    [Fact]
    public async Task AwaitBegunInADrain_ResumesThroughAPost_OnTheDrainingThread()
    {
        using var ui = new QueuedDispatcher();
        using var release = new ManualResetEventSlim();
        var resumedOnUi = false;
        var done = false;
        Task? opening = null;
        ui.Post(() => opening = OpenAsync());
        ui.Drain();
        Assert.NotNull(opening);

        // Released from the wait's first check, after its drain: only the resumed await itself can wake the wait.
        await ui.DrainUntil(() =>
        {
            release.Set();
            return Volatile.Read(ref done);
        }, "the await resumed");
        await opening!;

        Assert.True(resumedOnUi);

        async Task OpenAsync()
        {
            await Task.Run(() => release.Wait(TimeSpan.FromSeconds(30))).ConfigureAwait(true);
            resumedOnUi = ui.OnUiThread;
            Volatile.Write(ref done, true);
        }
    }

    [Fact]
    public void Drain_RestoresTheCallersContext_TheTestsOwnAwaitsNeverLandInTheQueue()
    {
        using var ui = new QueuedDispatcher();
        var before = SynchronizationContext.Current;
        ui.Post(() => { });

        ui.Drain();

        Assert.Same(before, SynchronizationContext.Current);
        Assert.Equal(0, ui.Queued);
    }

    [Fact]
    public void Refuse_DoesNotRefuseTheContextsResumptions()
    {
        using var ui = new QueuedDispatcher();
        SynchronizationContext? captured = null;
        ui.Post(() => captured = SynchronizationContext.Current);
        ui.Drain();
        ui.Refuse = true;
        var ran = false;

        captured!.Post(_ => ran = true, null);
        ui.Drain();

        Assert.True(ran);
    }
}
