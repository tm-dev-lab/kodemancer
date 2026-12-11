using CommunityToolkit.Mvvm.ComponentModel;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-11: the host-setup page behind the shell. It opens from the step's Needs-you panel ("Set up your computer", on the page
/// and under the lane) and from a stopped feature's row; it follows every reload (a failed check's output arrives with the
/// reread; a step answered elsewhere, by the CLI's <c>setup-done</c> for one, shows as gone). A pass, or a retry with a note,
/// starts what can run, as Needs you's answers do.
/// </summary>
public sealed partial class ShellViewModel
{
    /// <summary>The page's view model; null until a step is opened (and after its project closed).</summary>
    [ObservableProperty]
    public partial HostSetupViewModel? HostSetup { get; private set; }

    private void SetUpHostSetup()
    {
        Waits.OpenHostSetup = OpenHostSetup;
        Board.OpenHostSetup = specId =>
        {
            if (Waits.Items.FirstOrDefault(i => i.SpecId == specId && i.Kind == WaitKind.HostSetup) is { } item)
                OpenHostSetup(item.Key);
        };
    }

    /// <summary>Opens the page on the waiting item with this key (a host-setup step); anything else changes nothing.</summary>
    public void OpenHostSetup(string key)
    {
        if (Project is not { } project || Waits.Items.FirstOrDefault(i => i.Key == key && i.Kind == WaitKind.HostSetup) is not { } item)
            return;
        if (HostSetup?.Key != key || HostSetup.IsSettled)
        {
            var page = new HostSetupViewModel(item, project.Root, new HostSetupServices(_services.Clipboard, _services.AdminTerminal,
                _services.CheckSetup, _services.AnswerWait, _services.Launcher, _services.Time))
            {
                Leave = () => Navigate(ShellPage.Board),
            };
            page.Resumed += _ =>
            {
                StartWithIdentity(_runs.Kick); // M3-38; the same attempt goes on (nothing starts while paused or while the command line holds the run)
                ReloadSoon();
            };
            page.Changed += _ => ReloadSoon();
            page.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(HostSetupViewModel.Word) && Page == ShellPage.HostSetup)
                    OnPropertyChanged(nameof(SceneState));
            };
            HostSetup?.Dispose();
            HostSetup = page;
        }
        Navigate(ShellPage.HostSetup);
        OnPropertyChanged(nameof(SceneState));
    }

    /// <summary>Every reload: the page follows its item; a closed project drops it.</summary>
    private void FollowHostSetup()
    {
        if (HostSetup is not { } page)
            return;
        if (Project is null || Project.Root != page.Root)
        {
            page.Dispose();
            HostSetup = null;
            return;
        }
        page.Follow(Waits.Items.FirstOrDefault(i => i.Key == page.Key));
    }
}
