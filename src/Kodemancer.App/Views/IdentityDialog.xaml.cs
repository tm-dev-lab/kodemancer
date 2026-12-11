using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>M3-38: the form in the overlay's card (the delivery's wait, and a repository being created).</summary>
public sealed partial class IdentityDialog : UserControl
{
    private readonly IdentityForm _form;

    public IdentityDialog(IdentityFormViewModel viewModel)
    {
        InitializeComponent();
        _form = new IdentityForm(viewModel);
        Card.Child = _form;
    }

    /// <summary>Focus starts in "Your name".</summary>
    public void FocusPrimary() => _form.FocusFirst();
}
