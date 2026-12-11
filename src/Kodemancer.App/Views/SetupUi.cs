using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>M3-11: x:Bind helpers of the host-setup page (display only; every rule is in Presentation).</summary>
public static class SetupUi
{
    /// <summary>Copy's glyph: the copy mark, a tick once copied.</summary>
    public static string CopyGlyph(bool copied) => copied ? "" : "";

    public static string Details(bool open) => open ? HostSetupText.HideDetails : HostSetupText.ShowDetails;

    /// <summary>The chip's tone: success when done, amber when not done yet, quiet otherwise.</summary>
    public static Visibility ChipDone(bool done) => Ui.Show(done);

    public static Visibility ChipWarn(bool warn) => Ui.Show(warn);

    public static Visibility ChipPlain(bool done, bool warn) => Ui.Show(!done && !warn);

    /// <summary>The ways out and the steps' actions are shown until the step is done or gone.</summary>
    public static Visibility Open(bool settled) => Ui.Hide(settled);
}
