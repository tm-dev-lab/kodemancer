using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.App.Views;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Kodemancer.App;

/// <summary>
/// M3-05: the shell window. Wires the view model (Presentation) to the views: the page in the host, the navigation's
/// selection and state, the S3b overlay, the motion of each change and the harness's scene report. Chrome (title bar,
/// backdrop, theme, size) is in ShellWindow.Chrome.cs; keys in ShellWindow.Keys.cs.
/// </summary>
public sealed partial class ShellWindow : Window
{
    private readonly LaunchOptions _options;
    private readonly StartView _start;
    private readonly BoardView _board;
    private readonly ConversationView _conversation;
    private readonly Dictionary<ShellPage, FrameworkElement> _pages;
    private readonly CreateGitDialog _dialog;
    private readonly CloseRunningDialog _closeDialog;
    private readonly IdentityDialog _startIdentity;
    private readonly IdentityDialog _deliveryIdentity;
    private readonly IdentityDialog _runIdentity;
    private bool _closeAllowed;
    private readonly SettingsView _settings;
    private readonly NeedsYouView _needsYou;
    private int _needsCount;
    private readonly ReviewView _review;
    private readonly HostSetupView _hostSetup;
    private readonly ProfilePage _profile;
    private bool _syncingNav;
    private readonly MotionGate _motion;
    private string? _chipName;

    public ShellWindow(LaunchOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _motion = new MotionGate(options.Screenshot, options.LiveMotion);
        Activated += (_, e) => _motion.InFront = e.WindowActivationState != WindowActivationState.Deactivated; // M3-22j
        var dataDir = AppData.Directory(options.DataDir);
        TimeProvider time = options.Now is { } now ? new FixedClock(now) : TimeProvider.System;
        var runs = RunsHost(options, dataDir);
        // M3-15: Settings with Windows Credential Manager and the live catalog; a UI scene's --settings-scene word gives
        // keys in memory, an offline catalog and canned tests (no store, no network, no provider). M3-28: a simulated run's
        // scene reads its AI services the same way.
        var settings = (options.SettingsScene ?? (Simulated(options) ? "ok" : null)) is { } answer
            ? Presentation.Settings.SettingsServices.ForScene(answer, dataDir, Environment.GetEnvironmentVariable)
            : RealSettings();
        var endings = EndingSeams(options, time); // M3-22h
        var services = new ShellServices(
            new DispatcherQueueDispatcher(DispatcherQueue),
            new SystemFolderPicker(() => AppWindow),
            new SystemClipboard(),
            new ExplorerLauncher(),
            new ConfigFileConnections(new HostContext { GetEnv = Environment.GetEnvironmentVariable }),
            new SystemProcessRunner(),
            time,
            dataDir,
            ShellServices.RealFeed)
        {
            // M3-14: the planner in-process; a UI scene's --planner word scripts it (no model is called). M3-28: it reads the
            // app's live catalog, as the runs do.
            Planner = options.PlannerScript is { } script
                ? new ScriptedPlanner(script, Simulated(options) ? runs : null)
                : new HostedPlanner(HostContext.System(), catalog: settings.Catalog.Prime),
            // M3-33: Plan the fix, the same way; a screenshot run scripts it too (a scene's proposal is a fixture file).
            FixPlanner = (options.PlannerScript ?? (options.Screenshot ? ScriptedPlanner.Hold : null)) is { } fixScript
                ? new Presentation.Fix.ScriptedFixPlanner(fixScript, Simulated(options) ? runs : null)
                : new Presentation.Fix.HostedFixPlanner(HostContext.System(), catalog: settings.Catalog.Prime),
            Settings = settings,
            Window = endings.Window,
            Notices = endings.Notices,
            AskForIdentity = true, // M3-38: the delivery waits for the name and email form, never DLV-084's fallback
            // M3-28: the project's run in the app; --runs off (every screenshot run by default) hosts none, --runs hold the held model.
            Runs = runs,
            FileOpener = new ShellFileOpener(), // M3-12: Open in editor
            // M3-11: the elevated Windows PowerShell through UAC; a screenshot or scene run opens nothing (a runner cannot answer UAC).
            AdminTerminal = options.Screenshot || Simulated(options) ? new SceneAdminTerminal()
                : new AdminTerminal(() => WinRT.Interop.WindowNative.GetWindowHandle(this)),
            // M3-23: the project analysis in-process (the Deep model, read-only, capped); a scene's --intake word (every screenshot
            // run by default) scripts it with a fixed price list, so no scene calls a model.
            Intake = options.IntakeInForce is { } intake
                ? new Presentation.Intake.ScriptedIntake(intake)
                : new Presentation.Intake.HostedIntake(HostContext.System(), catalog: settings.Catalog.Prime, projectCap: Presentation.Intake.HostedIntake.ProjectLimit(settings.Host)),
        };
        ViewModel = new ShellViewModel(services, options, AppPreferences.Load(dataDir));
        InitializeComponent();

        _start = new StartView(ViewModel.Start);
        _board = new BoardView(ViewModel.Board, ViewModel.NewFeature, ViewModel.Waits.Lane, ViewModel.Intake, _motion);
        _conversation = new ConversationView(ViewModel.Conversation, _motion);
        _dialog = new CreateGitDialog(ViewModel.Start);
        _closeDialog = new CloseRunningDialog(ViewModel.CloseRunning);
        _startIdentity = new IdentityDialog(ViewModel.Start.IdentityForm); // M3-38
        _deliveryIdentity = new IdentityDialog(ViewModel.Finish.IdentityForm);
        _runIdentity = new IdentityDialog(ViewModel.RunIdentityForm); // M3-38: before the work starts
        _settings = new SettingsView(ViewModel.Settings, _motion);
        _needsYou = new NeedsYouView(ViewModel.Waits, _motion);
        _review = new ReviewView(ViewModel.Review, _motion);
        _hostSetup = new HostSetupView(ViewModel, _motion);
        _profile = new ProfilePage(ViewModel.Profile, _motion); // M3-23
        _pages = new()
        {
            [ShellPage.Start] = _start,
            [ShellPage.Board] = _board,
            [ShellPage.Conversation] = _conversation,
            [ShellPage.Review] = _review,
            [ShellPage.Settings] = _settings,
            [ShellPage.NeedsYou] = _needsYou,
            [ShellPage.HostSetup] = _hostSetup, // M3-11
            [ShellPage.Profile] = _profile, // M3-23
        };
        AddFinishPages();
        AddFixPage(); // M3-33

        SetUpChrome();
        SetUpKeys();
        SetUpEndings(); // M3-22h
        ViewModel.PropertyChanged += OnViewModelChanged;
        ViewModel.Start.PropertyChanged += OnStartChanged;
        ViewModel.Board.PropertyChanged += OnBoardChanged;
        ViewModel.CloseRunning.PropertyChanged += OnCloseRunningChanged;
        ViewModel.Finish.PropertyChanged += OnFinishIdentityChanged;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ShellViewModel.IsRunIdentityOpen))
                ShowOverlay(ViewModel.IsRunIdentityOpen ? _runIdentity : null, _runIdentity.FocusPrimary);
        };
        ViewModel.WindowCanClose += CloseWhenSafe;
        ViewModel.Waits.Arrived += AnnounceArrival;
        AppWindow.Closing += OnClosing;
        Closed += (_, _) => ViewModel.Dispose();
        ShowPage(ViewModel.Page, animate: false);
        UpdatePaneParts();
        Nav.Loaded += (_, _) => StylePane(); // M3-22d: the template is there now (the menu button's name, the overlay surface)
        Root.Loaded += OnRootLoaded;
    }

    public ShellViewModel ViewModel { get; }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        Appear(PageSlot, MotionMoment.FirstRunAppear);
        WriteReport();
        try
        {
            await ViewModel.InitializeAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write("initialize", ex); // the start screen stays; the path the app was given did not open
        }
        FocusPrimary();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.Page):
                ShowPage(ViewModel.Page, animate: true);
                break;
            case nameof(ShellViewModel.NeedsYou):
                CrossFadeCount();
                break;
            case nameof(ShellViewModel.Chip):
                if (AnnounceChip())
                    Appear(Chip, MotionMoment.TitleBarChip); // M3-09: a spend tick redraws the figures without replaying the chip
                break;
            case nameof(ShellViewModel.Pause):
                WriteReport();
                break;
            case nameof(ShellViewModel.Preferences):
                ApplyTheme();
                _motion.Reduced = MotionCatalog.IsReduced(Motion.SystemAnimationsEnabled, ViewModel.Preferences.ReducedMotion);
                WriteReport();
                break;
            case nameof(ShellViewModel.SceneState):
            case nameof(ShellViewModel.RunWord):
                WriteReport();
                break;
        }
    }

    private void OnStartChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StartViewModel.IsCreateGitOpen) or nameof(StartViewModel.IdentityMissing))
            ShowOverlay(ViewModel.Start.IsCreateGitOpen);
        if (e.PropertyName is nameof(StartViewModel.IsCreateGitOpen) or nameof(StartViewModel.IdentityMissing)
            or nameof(StartViewModel.CommitPending) or nameof(StartViewModel.Failure) or nameof(StartViewModel.RecentLoaded))
        {
            if (e.PropertyName is nameof(StartViewModel.Failure) && ViewModel.Start.Failure is not null)
                Appear(_start, MotionMoment.EmptyOrErrorState);
            WriteReport();
        }
    }

    private void OnBoardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BoardHostViewModel.State))
            Appear(_board, MotionMoment.LoadingToContent);
        if (e.PropertyName is nameof(BoardHostViewModel.Digest) or nameof(BoardHostViewModel.IsAutonomous)
            or nameof(BoardHostViewModel.Notice) or nameof(BoardHostViewModel.Parked))
            WriteReport(); // the harness waits for a reload (a card moved), the switch's mode, the notice or the stopped rows
    }

    /// <summary>
    /// The chip's state word is a polite live region (Pausing… to Paused, Building to Waiting for you): raised only when what
    /// Narrator reads really changed, not on every reload that rebuilds the same chip. True when the chip really changed.
    /// </summary>
    private bool AnnounceChip()
    {
        var name = ViewModel.Chip.AnnounceKey; // M3-09: the state, the mode and a model with no price, not every cent (80% is the lane's to say)
        if (string.Equals(name, _chipName, StringComparison.Ordinal))
            return false;
        var first = _chipName is null;
        _chipName = name;
        if (first)
            return true;
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(ChipState)
                   ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(ChipState);
        peer?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
        return true;
    }

    /// <summary>Puts the page in the host, selects its navigation item and plays the page motion (premium bar 6).</summary>
    private void ShowPage(ShellPage page, bool animate)
    {
        var view = ViewFor(page);
        if (PageSlot.Children.Count != 1 || PageSlot.Children[0] != view)
        {
            PageSlot.Children.Clear();
            PageSlot.Children.Add(view);
            if (page == ShellPage.Review && ViewModel.OpenedCard is not null)
                _review.ArriveFromCard(); // M3-12: the card travels to the header instead of the page fading in
            else if (animate)
                Appear(view, MotionMoment.PageNavigation);
        }
        _syncingNav = true;
        Nav.SelectedItem = page switch
        {
            ShellPage.Conversation => ConversationItem,
            // M3-11: the step belongs to the Board's work (gap1/HostSetupCopy); M3-23: so does the project summary.
            ShellPage.Board or ShellPage.HostSetup or ShellPage.Profile => BoardItem,
            ShellPage.Review => ReviewItem,
            ShellPage.Settings => SettingsItem,
            _ => null, // M3-13: the finish pages select no item (ShellWindow.Finish.cs)
        };
        _syncingNav = false;
        MarkSelected();
        if (animate)
            FocusPrimary();
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingNav)
            return;
        if (args.SelectedItemContainer?.Tag is string tag && Enum.TryParse<ShellPage>(tag, out var page))
            ViewModel.Navigate(page);
        MarkSelected();
    }

    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == NeedsYouRailItem)
            ViewModel.GoToNeedsYouCommand.Execute(null);
        else if (args.InvokedItemContainer == BoardItem && ViewModel.Page is ShellPage.HostSetup or ShellPage.Profile)
            ViewModel.Navigate(ShellPage.Board); // M3-11: Board is drawn selected on the step's page, so selection does not change
    }

    /// <summary>The selected item is semibold (frame 2); NavigationView has no setting for it.</summary>
    private void MarkSelected()
    {
        foreach (var item in new[] { ConversationItem, ReviewItem, SettingsItem })
            item.FontWeight = ReferenceEquals(item, Nav.SelectedItem) ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        BoardItemText.FontWeight = ReferenceEquals(Nav.SelectedItem, BoardItem) ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void OnNavDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) => UpdatePaneParts();

    private void OnPaneChanged(NavigationView sender, object args) => UpdatePaneParts();

    /// <summary>Expanded pane: the Needs-you card. Rail (S9): the card becomes a button with a badge.</summary>
    private void UpdatePaneParts()
    {
        var expanded = Nav.IsPaneOpen && Nav.DisplayMode == NavigationViewDisplayMode.Expanded;
        NeedsYouCard.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        NeedsYouRailItem.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        StylePane(); // M3-22d: the overlay pane's own surface
        WriteReport();
    }

    /// <summary>S3b, or (M3-38) the name and email form when Git has none.</summary>
    private void ShowOverlay(bool open)
    {
        if (open && ViewModel.Start.IdentityMissing)
            ShowOverlay(_startIdentity, _startIdentity.FocusPrimary);
        else
            ShowOverlay(open ? _dialog : null, _dialog.FocusPrimary);
    }

    /// <summary>M3-38 (gap3/GitName G1): the delivery's name and email form in the overlay.</summary>
    private void OnFinishIdentityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FinishViewModel.IsIdentityFormOpen))
            ShowOverlay(ViewModel.Finish.IsIdentityFormOpen ? _deliveryIdentity : null, _deliveryIdentity.FocusPrimary);
    }

    /// <summary>The modal layer with <paramref name="dialog"/> in it, or closed (null).</summary>
    private void ShowOverlay(UserControl? dialog, Action? focus = null)
    {
        if (dialog is not null)
        {
            DialogHost.Content = dialog;
            Overlay.Visibility = Visibility.Visible;
            Appear(dialog, MotionMoment.EmptyOrErrorState);
            // After layout: the dialog's buttons are not loaded yet in this call, so focus would stay behind the overlay.
            // M3-16 (CI walk, create-git-confirm): when the dialog's own call does not land (its button not ready yet), the
            // first element of the dialog takes the focus, so Enter and Tab never act on the page behind.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                focus?.Invoke();
                if (Root.XamlRoot is { } root && (FocusManager.GetFocusedElement(root) is not DependencyObject now || !Under(now, Overlay)))
                    (FocusManager.FindFirstFocusableElement(DialogHost) as Control)?.Focus(FocusState.Programmatic);
            });
        }
        else
        {
            Overlay.Visibility = Visibility.Collapsed;
            DialogHost.Content = null;
            FocusPrimary();
        }
    }

    /// <summary>Focus on the page's primary action, once the page is laid out (a page just put in the host is not).</summary>
    private void FocusPrimary() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (ViewModel.IsModalOpen)
            return;
        if (ViewModel.Page == ShellPage.Start)
            _start.FocusPrimary();
        else if (ViewModel.Page == ShellPage.Board)
            _board.FocusPrimary();
        else if (ViewModel.Page == ShellPage.Conversation)
            FocusConversation();
        else if (ViewModel.Page == ShellPage.Settings)
            _settings.FocusPrimary();
        else if (ViewModel.Page == ShellPage.NeedsYou)
            _needsYou.FocusInitial();
        else if (ViewModel.Page == ShellPage.Review)
            _review.FocusPrimary();
        else if (ViewModel.Page == ShellPage.HostSetup)
            _hostSetup.FocusPrimary();
        else if (ViewModel.Page == ShellPage.Profile)
            _profile.FocusPrimary();
        else
            FocusFinish(ViewModel.Page);
    });

    /// <summary>
    /// M3-10: a new item in Needs you is said at once, wherever the user is (an assertive live region in the window, premium bar
    /// 7); raised only when an item really arrived, never on a reload or a tick.
    /// </summary>
    private void AnnounceArrival(string words)
    {
        Announcer.Text = words;
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(Announcer)
                   ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(Announcer);
        peer?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    /// <summary>M3-10: the badges' count cross-fades when it changes (120 ms linear), never counts up or down.</summary>
    private void CrossFadeCount()
    {
        var count = ViewModel.NeedsYou.Count;
        if (count == _needsCount)
            return;
        _needsCount = count;
        Appear(BoardBadge, MotionMoment.NeedsYouCount);
        Appear(CardCount, MotionMoment.NeedsYouCount);
    }

    /// <summary>
    /// M3-28: the host of the project's run. <c>off</c> (and any screenshot run that does not ask): none, the Board follows the
    /// files only. <c>hold</c>, <c>ask</c>, <c>ask-composite</c>: the simulated model, everything in the scene's data folder. Otherwise the real one.
    /// </summary>
    private static HostContext? RunsHost(LaunchOptions options, string dataDir) => options.RunsInForce switch
    {
        Presentation.Session.SimulatedRuns.Off => null,
        var word when Presentation.Session.SimulatedRuns.IsSimulated(word) =>
            Presentation.Session.SimulatedRuns.Host(Environment.GetEnvironmentVariable, dataDir, word!),
        _ => HostContext.System(),
    };

    private static bool Simulated(LaunchOptions options) => Presentation.Session.SimulatedRuns.IsSimulated(options.RunsInForce);

    private static Presentation.Settings.SettingsServices RealSettings()
    {
        var host = HostContext.System();
        return new(host, new Presentation.Settings.AppCatalog(Hosting.Catalog.CatalogService.For(host)),
            Presentation.Settings.SettingsServices.RealTester(host));
    }

    /// <summary>
    /// Plays a moment of the motion catalog. Screenshot runs show settled states only (M3-01 f), so they skip motion
    /// rather than wait for it.
    /// </summary>
    private void Appear(UIElement element, MotionMoment moment)
    {
        if (_motion.Animates)
            Motion.Appear(element, moment, _motion.Reduced);
    }
}
