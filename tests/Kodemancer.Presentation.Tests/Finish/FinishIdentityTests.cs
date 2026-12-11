using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Session;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>
/// M3-38 (gap3/GitName): the delivery waits for the person's name and email. The form opens on the waiting Delivery page (G1),
/// validates the email (G2), writes only on Save, then the hand-off goes on by itself and G3's bar closes by itself.
/// </summary>
public sealed class FinishIdentityTests
{
    private sealed class Harness
    {
        public ManualTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 10, 17, 0, 0, TimeSpan.Zero));

        public List<(string Name, string Email)> Writes { get; } = [];

        public Result<string, PresentationError>? WriteAnswer { get; set; }

        public int Checks { get; private set; }

        public Func<string, Result<HandoffState, PresentationError>> Check { get; set; } =
            _ => new HandoffState(HandoffCodes.IdentityMissing, "d", null, DateTimeOffset.UnixEpoch);

        public FinishViewModel Create(Kodemancer.Presentation.Session.IUiDispatcher dispatcher) =>
            new(new FinishDeps(dispatcher, Time, new FakeClipboard(), new FakeLauncher(), _ => 15.00m, (root, spec) =>
            {
                Checks++;
                return Check(root);
            }, _ => null)
            {
                SaveIdentity = root => (name, email, ct) =>
                {
                    Writes.Add((name, email));
                    return Task.FromResult(WriteAnswer ?? name.Trim());
                },
            });
    }

    private static async Task<FinishViewModel> Shown(Harness h, QueuedDispatcher ui, FixtureRepo repo)
    {
        var vm = h.Create(ui);
        vm.Shown = FinishPageKind.Delivery;
        vm.Follow(repo.Root, AppFixtures.Read(repo));
        await ui.DrainUntil(() => vm.State == FinishState.Content, "the feature shown");
        return vm;
    }

    [Fact]
    public async Task Waiting_PageIsPuttingWithTheMockupsSteps_AndTheFormOpensByItself()
    {
        using var repo = AppFixtures.FinalIdentity();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);

        Assert.Equal(DeliveryStage.Putting, vm.Delivery!.Stage);
        Assert.True(vm.Delivery.WaitingForIdentity);
        Assert.Equal("Putting Export invoices as CSV into your project", vm.Delivery.Title);
        Assert.Equal("Every task is finished and checked. Nothing is pushed to GitHub or any other server.", vm.Delivery.Body);
        Assert.Equal(3, vm.Delivery.IdentityTiles.Count);
        Assert.False(vm.Delivery.CanCheckAgain);
        Assert.Equal(string.Empty, vm.Delivery.Code); // no code on the main path
        Assert.True(vm.IsIdentityFormOpen);
        Assert.Equal("delivery:identity-form", vm.DeliveryWord);
        Assert.Equal(IdentityText.CancelNoteDelivery, vm.IdentityForm.CancelNote);
    }

    [Fact]
    public async Task Cancel_WritesNothing_WorkWaits_FormCanBeOpenedAgain()
    {
        using var repo = AppFixtures.FinalIdentity();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);
        vm.IdentityForm.Name = "Ana Souza";
        vm.IdentityForm.Email = "ana@invoicer.app";

        vm.IdentityForm.CancelCommand.Execute(null);

        Assert.Empty(h.Writes);
        Assert.Equal(0, h.Checks);
        Assert.False(vm.IsIdentityFormOpen);
        Assert.Equal("delivery:identity-waiting", vm.DeliveryWord);
        vm.Shown = FinishPageKind.Delivery; // shown again: a Cancel is respected
        Assert.False(vm.IsIdentityFormOpen);

        vm.AddIdentityCommand.Execute(null);
        Assert.True(vm.IsIdentityFormOpen);
        Assert.Equal(string.Empty, vm.IdentityForm.Name); // a fresh form
    }

    [Fact]
    public async Task Save_InvalidEmail_TheOneLineError_NothingWritten()
    {
        using var repo = AppFixtures.FinalIdentity();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);
        vm.IdentityForm.Name = "Ana Souza";
        vm.IdentityForm.Email = "ana.invoicer.app";

        await vm.IdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("An email needs an @, like ana@invoicer.app.", vm.IdentityForm.EmailError);
        Assert.Equal(vm.IdentityForm.EmailError, vm.IdentityForm.Announcement);
        Assert.Empty(h.Writes);
        Assert.Equal("delivery:identity-error", vm.DeliveryWord);

        vm.IdentityForm.Email = "ana@invoicer.app"; // fixed: the line clears as it is typed
        Assert.False(vm.IdentityForm.HasEmailError);
    }

    [Fact]
    public async Task Save_Writes_ThenTheHandoffGoesOn_BarClosesByItself()
    {
        using var repo = AppFixtures.FinalIdentity();
        using var ui = new QueuedDispatcher();
        var state = Path.Combine(repo.Root, ".kodemancer", "state", "012.json");
        var h = new Harness();
        h.Check = _ =>
        {
            File.WriteAllText(state, File.ReadAllText(state).Replace("identity_missing", "advanced_checkout", StringComparison.Ordinal));
            return new HandoffState(HandoffCodes.AdvancedCheckout, "d", null, DateTimeOffset.UnixEpoch);
        };
        using var vm = await Shown(h, ui, repo);
        vm.IdentityForm.Name = " Ana Souza ";
        vm.IdentityForm.Email = "ana@invoicer.app";

        await vm.IdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.Equal([(" Ana Souza ", "ana@invoicer.app")], h.Writes);
        Assert.False(vm.IsIdentityFormOpen);
        Assert.True(vm.SavedBarOpen);
        Assert.Equal(" Your work on this computer is signed as Ana Souza.", vm.SavedRest);
        Assert.Equal("Signed as Ana Souza", vm.SignedAs);
        Assert.Equal("Saved. Your work on this computer is signed as Ana Souza.", vm.Announcement);
        Assert.Equal("delivery:saved", vm.DeliveryWord);
        await ui.DrainUntil(() => vm.Delivery?.Stage == DeliveryStage.Delivered, "the delivery goes on by itself");
        Assert.Equal(1, h.Checks);

        h.Time.Advance(FinishViewModel.SavedBarFor);
        await ui.DrainUntil(() => !vm.SavedBarOpen, "the bar closes by itself");
        Assert.Equal("delivery:delivered", vm.DeliveryWord);
    }

    [Fact]
    public async Task SavedBar_CloseButton_ClosesIt()
    {
        using var repo = AppFixtures.FinalIdentity();
        using var ui = new QueuedDispatcher();
        var h = new Harness();
        using var vm = await Shown(h, ui, repo);
        vm.IdentityForm.Name = "Ana Souza";
        vm.IdentityForm.Email = "ana@invoicer.app";
        await vm.IdentityForm.SaveCommand.ExecuteAsync(null);

        vm.CloseSavedBarCommand.Execute(null);

        Assert.False(vm.SavedBarOpen);
    }

    [Theory]
    [InlineData(GitIdentityWriter.SaveFailedCode, IdentityText.SaveFailed)]
    [InlineData(GitIdentityWriter.GitNotFoundCode, IdentityText.GitMissing)]
    public async Task Save_WriteFails_PlainWords_CodeApart_FormStaysOpen_NoHandoff(string code, string words)
    {
        using var repo = AppFixtures.FinalIdentity();
        using var ui = new QueuedDispatcher();
        var h = new Harness { WriteAnswer = new PresentationError(code, "git said no") };
        using var vm = await Shown(h, ui, repo);
        vm.IdentityForm.Name = "Ana Souza";
        vm.IdentityForm.Email = "ana@invoicer.app";

        await vm.IdentityForm.SaveCommand.ExecuteAsync(null);

        Assert.Equal((words, code), (vm.IdentityForm.Problem, vm.IdentityForm.ProblemCode));
        Assert.DoesNotContain(code, vm.IdentityForm.Problem, StringComparison.Ordinal);
        Assert.True(vm.IsIdentityFormOpen);
        Assert.False(vm.SavedBarOpen);
        Assert.Equal(0, h.Checks);
    }

    [Fact]
    public async Task NeedsYou_ListsTheWait_AsDrawn()
    {
        using var repo = AppFixtures.FinalIdentity();
        await Task.CompletedTask;

        var items = NeedsYouList.Build(AppFixtures.Read(repo), []);

        var item = Assert.Single(items, i => i.Kind == WaitKind.Identity);
        Assert.Equal(("Your name and email", "Your name and email · this computer"), (item.Title, item.Nav));
    }

    [Theory]
    [InlineData("ana.invoicer.app", "ana@invoicer.app")]
    [InlineData("ana", IdentityText.ExampleEmail)]
    [InlineData("ana.souza", IdentityText.ExampleEmail)]
    public void Example_FromWhatWasTyped(string typed, string example) => Assert.Equal(example, IdentityFormViewModel.Example(typed));

    [Fact]
    public void Texts_NeverNameAGitCommand()
    {
        var texts = typeof(IdentityText).GetFields().Select(f => f.GetValue(null) as string).OfType<string>()
            .Concat(typeof(FinishText).GetFields().Select(f => f.GetValue(null) as string).OfType<string>())
            .Concat(typeof(ShellText).GetFields().Select(f => f.GetValue(null) as string).OfType<string>());
        Assert.DoesNotContain(texts, t => t.Contains("git config", StringComparison.OrdinalIgnoreCase));
    }
}
