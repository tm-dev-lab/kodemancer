using Kodemancer.Core.Catalog;

namespace Kodemancer.Core.Tests.Catalog;

/// <summary>M3-22d: the catalog's display name ("Haiku 5.5"), shown on the stuck panel's tries in place of the model id.</summary>
public sealed class ModelDisplayNameTests
{
    private static ModelCatalog Load() => ModelCatalog.Parse("""
        {"r":{"models":{
          "m-1":{"tool_call":true,"name":"  Model One  "},
          "m-2":{"tool_call":true},
          "m-3":{"tool_call":true,"name":"bad\u0007name"}}}}
        """).Value;

    [Fact]
    public void Parse_Name_TrimmedAndKept_M3_22d()
    {
        var catalog = Load();

        Assert.Equal("Model One", catalog.Find("r", "m-1")!.Name);
        Assert.Equal("Model One", catalog.NameOf("m-1"));
    }

    [Fact]
    public void Parse_NoNameOrControlCharacters_IsNull_M3_22d()
    {
        var catalog = Load();

        Assert.Null(catalog.Find("r", "m-2")!.Name);
        Assert.Null(catalog.Find("r", "m-3")!.Name);
        Assert.Null(catalog.NameOf("unknown"));
    }
}
