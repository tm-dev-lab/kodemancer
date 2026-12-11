using System.Xml.Linq;

namespace Kodemancer.Shell.Tests;

/// <summary>
/// M3-30: <c>ShellHelper.targets</c> reaches the helper with the importer's own Configuration and Platform, so the helper and
/// its references (Kodemancer.PowerShell, Kodemancer.Core) are one project instance each. A removed, added or different
/// global property makes a second instance that builds the same obj/ folder in parallel (CS2012 on Windows, MSB4018 on
/// Linux). These are static checks of the file; the binlog evidence is in the M3 plan's Decision Log. Runs on every OS.
/// </summary>
public sealed class ShellHelperTargetsTests
{
    private const string PlatformPin = "Platform=AnyCPU";
    private const string NotAnyCpu = "'$(Platform)' != '' and '$(Platform)' != 'AnyCPU'";

    private static readonly XDocument Targets = XDocument.Load(TargetsPath());

    [Theory]
    [InlineData("Platform")]
    [InlineData("Configuration")]
    public void Targets_NeverRemovePlatformOrConfiguration_M3_30(string property)
    {
        var lists = Targets.Descendants()
            .SelectMany(e => new[] { e.Attribute("GlobalPropertiesToRemove")?.Value, e.Attribute("RemoveProperties")?.Value })
            .Concat(Targets.Descendants("GlobalPropertiesToRemove").Select(e => e.Value))
            .OfType<string>()
            .ToList();

        Assert.NotEmpty(lists);
        Assert.DoesNotContain(lists, l => l.Split(';').Any(p => p.Trim().Equals(property, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>An AnyCPU importer passes its Platform through (nothing added); only an x64/ARM64 importer (the app) pins AnyCPU.</summary>
    [Fact]
    public void Targets_PinPlatformOnlyForANonAnyCpuImporter_M3_30()
    {
        var reference = Assert.Single(Targets.Descendants("ProjectReference"));
        Assert.Null(reference.Attribute("SetPlatform"));
        Assert.Null(reference.Attribute("SetConfiguration"));
        Assert.Null(reference.Element("SetConfiguration"));
        var setPlatform = Assert.Single(reference.Elements("SetPlatform"));
        Assert.Equal(PlatformPin, setPlatform.Value);
        Assert.Equal(NotAnyCpu, setPlatform.Attribute("Condition")?.Value);

        var pin = Assert.Single(Targets.Descendants("_KmShellPlatformPin"));
        Assert.Equal(PlatformPin, pin.Value);
        Assert.Equal(NotAnyCpu, pin.Attribute("Condition")?.Value);
    }

    /// <summary>The copy and publish calls add exactly what the reference adds: the Platform pin, never a fixed Platform.</summary>
    [Fact]
    public void Targets_CallsAddOnlyThePlatformPin_M3_30()
    {
        var calls = Targets.Descendants("MSBuild").ToList();
        Assert.Equal(3, calls.Count); // GetTargetPath (copy), Restore and Publish (publish)
        var copyProps = Targets.Descendants("_KmShellCopyProps").Select(e => e.Value).ToList();
        var publishProps = Targets.Descendants("_KmShellPublishProps").Single().Value;
        Assert.All(copyProps, p => Assert.Contains("$(_KmShellPlatformPin)", p, StringComparison.Ordinal));
        Assert.Contains("$(_KmShellPlatformPin)", publishProps, StringComparison.Ordinal);
        foreach (var value in calls.Select(c => c.Attribute("Properties")?.Value ?? string.Empty).Concat(copyProps).Append(publishProps))
            Assert.DoesNotContain(PlatformPin, value, StringComparison.Ordinal);
    }

    /// <summary>
    /// Only a solution that does not list the helper (AssignProjectConfiguration then unsets Configuration;Platform) gets the
    /// importer's Configuration back, and the copy step asks for it only then.
    /// </summary>
    [Fact]
    public void Targets_RestoreTheConfigurationOnlyWhenTheSolutionUnsetIt_M3_30()
    {
        var pin = Targets.Descendants("Target").Single(t => t.Attribute("Name")?.Value == "KmPinShellHelperReference");
        Assert.Equal("AssignProjectConfiguration", pin.Attribute("AfterTargets")?.Value);
        Assert.Contains("Contains('Configuration')", pin.Descendants("_KmShellPinConfiguration").Single().Attribute("Condition")?.Value, StringComparison.Ordinal);
        var updates = Assert.Single(pin.Elements("ItemGroup"));
        Assert.Equal("'$(_KmShellPinConfiguration)' == 'true'", updates.Attribute("Condition")?.Value);
        foreach (var item in new[] { "ProjectReferenceWithConfiguration", "_ProjectReferenceWithConfiguration" })
        {
            var update = Assert.Single(updates.Elements(item));
            Assert.Equal("Configuration=$(Configuration)", update.Element("SetConfiguration")?.Value);
            Assert.NotNull(update.Element("GlobalPropertiesToRemove"));
        }

        var copy = Targets.Descendants("_KmShellCopyProps").ToList();
        Assert.Equal(2, copy.Count);
        Assert.DoesNotContain("Configuration", copy[0].Value, StringComparison.Ordinal);
        Assert.Equal("'$(_KmShellPinConfiguration)' == 'true'", copy[1].Attribute("Condition")?.Value);
        Assert.StartsWith("Configuration=$(Configuration);", copy[1].Value, StringComparison.Ordinal);
    }

    private static string TargetsPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kodemancer.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "src", "Kodemancer.Shell", "ShellHelper.targets");
    }
}
