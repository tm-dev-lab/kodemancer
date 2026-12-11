using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Intake;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-23: the result page (gap2/IntakeResult). Motion from the catalog: the conversation Appears beside the profile when Ask
/// for changes opens it. The problem line and the conversation's status are polite live regions, raised once per real change
/// (premium bar 7). Show details and Show the commands open in place. No rule lives here.
/// </summary>
public sealed partial class ProfilePage : UserControl
{
    private readonly MotionGate _motion;
    private readonly LiveAnnouncer _live = new();

    internal ProfilePage(ProfileViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnViewModelChanged;
            ViewModel.PropertyChanged += OnViewModelChanged;
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    public ProfileViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ProfileViewModel.ProblemText):
                _live.Announce(ProblemLine, ViewModel.ProblemText);
                break;
            case nameof(ProfileViewModel.ChangeStatus):
                _live.Announce(ChangeStatusText, ViewModel.ChangeStatus);
                break;
            case nameof(ProfileViewModel.IsChatOpen) when ViewModel.IsChatOpen:
                if (_motion.Animates)
                    Motion.Appear(ChatCard, MotionMoment.EmptyOrErrorState, _motion.Reduced);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ChangeBox.Focus(FocusState.Programmatic));
                break;
        }
    }

    /// <summary>The page's one primary: Looks right, or the way back when the file cannot be read.</summary>
    internal void FocusPrimary()
    {
        if (ViewModel.HasProfile)
            LooksRightButton.Focus(FocusState.Programmatic);
        else
            BackButton.Focus(FocusState.Programmatic);
    }

    private void OnOptionChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { DataContext: ProfileOption option } && option.Index != ViewModel.Answer)
            ViewModel.Answer = option.Index;
    }

    private void OnFileDetails(object sender, RoutedEventArgs e) => Toggle(FileDetails, FileChevron);

    private void OnShowCommands(object sender, RoutedEventArgs e) => Toggle(CommandsList, CommandsChevron);

    private void Toggle(FrameworkElement details, FontIcon chevron)
    {
        var open = details.Visibility != Visibility.Visible;
        details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        chevron.Glyph = IntakeUi.Chevron(open);
        if (open && _motion.Animates)
            Motion.Appear(details, MotionMoment.EmptyOrErrorState, _motion.Reduced);
    }
}
