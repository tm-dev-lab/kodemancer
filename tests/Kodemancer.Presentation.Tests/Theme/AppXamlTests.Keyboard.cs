using System.Xml.Linq;

namespace Kodemancer.Presentation.Tests.Theme;

/// <summary>M3-16: keyboard rules a Windows build would not catch.</summary>
public sealed partial class AppXamlTests
{
    /// <summary>
    /// An ItemsControl is a Control, so it is a Tab stop unless told otherwise: an empty, unnamed stop that Narrator reads as
    /// "pane" (CI walk of M3-16: the Needs-you card's lines, between the card and Settings, on 24 scenes). Its items carry
    /// their own stops.
    /// </summary>
    [Fact]
    public void ItemsControls_AreNotTabStops()
    {
        foreach (var file in XamlFiles())
        {
            var missing = XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "ItemsControl" && (string?)e.Attribute("IsTabStop") != "False");
            Assert.True(!missing.Any(), $"{Path.GetFileName(file)}: an ItemsControl without IsTabStop=\"False\"");
        }
    }
}
