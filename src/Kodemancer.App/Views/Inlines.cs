using Kodemancer.Presentation.Shell;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22i: draws a sentence that mixes words and code (Presentation's <see cref="TextPart"/>s) as inline runs: code in the mono
/// font, strong in semibold. Runs are made here, never bound in XAML (M3-05: no x:Bind on Run).
/// </summary>
internal static class Inlines
{
    public static void Fill(TextBlock block, IReadOnlyList<TextPart> parts)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(parts);
        block.Inlines.Clear();
        foreach (var part in parts)
        {
            var run = new Run { Text = part.Text };
            if (part.Style == TextPartStyle.Code && Application.Current.Resources.TryGetValue("KmMonoFontFamily", out var mono) && mono is FontFamily family)
                run.FontFamily = family; // the app's mono, as KmMonoTextStyle uses
            if (part.Style == TextPartStyle.Strong)
                run.FontWeight = FontWeights.SemiBold;
            block.Inlines.Add(run);
        }
    }
}
