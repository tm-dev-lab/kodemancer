using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>M3-24 UI part B: the raise-the-limit panel. Enter in the field is the primary; Esc closes the flyout. No rule lives here.</summary>
public sealed partial class RaiseLimitPanel : UserControl
{
    public RaiseLimitPanel(RaiseLimitViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
    }

    public RaiseLimitViewModel ViewModel { get; }

    /// <summary>Focus in the field, the amount selected, so typing replaces it.</summary>
    public void FocusInitial()
    {
        LimitBox.Focus(FocusState.Programmatic);
        LimitBox.SelectAll();
    }

    private void OnLimitKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        if (ViewModel.RaiseCommand.CanExecute(null))
            ViewModel.RaiseCommand.Execute(null);
    }
}

/// <summary>
/// The one flyout of <see cref="RaiseLimitPanel"/>, shared by the 80% notice and the stopped rows: shown at the button that
/// opened the view model, hidden when the view model closes (a raise saved, or Cancel), and a light dismiss cancels. No open
/// or close animation in screenshot runs (settled states only, M3-01 f).
/// </summary>
internal sealed class RaiseLimitFlyout
{
    private readonly RaiseLimitViewModel _viewModel;
    private readonly RaiseLimitPanel _panel;
    private readonly Flyout _flyout;

    public RaiseLimitFlyout(RaiseLimitViewModel viewModel, MotionGate motion)
    {
        ArgumentNullException.ThrowIfNull(motion);
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _panel = new RaiseLimitPanel(viewModel);
        // The panel draws its own surface; the presenter adds none.
        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenter.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 480.0));
        _flyout = new Flyout
        {
            Content = _panel,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = presenter,
            AreOpenCloseAnimationsEnabled = motion.Animates,
        };
        _flyout.Opened += (_, _) => _panel.FocusInitial();
        _flyout.Closed += (_, _) =>
        {
            if (_viewModel.IsOpen)
                _viewModel.Cancel(); // light dismiss or Esc
        };
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    /// <summary>Shows the flyout at <paramref name="anchor"/> once the view model is open (its command ran just before).</summary>
    public void ShowAt(FrameworkElement anchor)
    {
        if (_viewModel.IsOpen)
            _flyout.ShowAt(anchor);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RaiseLimitViewModel.IsOpen) && !_viewModel.IsOpen && _flyout.IsOpen)
            _flyout.Hide();
    }
}
