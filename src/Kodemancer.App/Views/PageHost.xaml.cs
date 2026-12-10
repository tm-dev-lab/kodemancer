using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

public sealed partial class PageHost : UserControl
{
    public PageHost(string title)
    {
        InitializeComponent();
        TitleText.Text = title;
    }
}
