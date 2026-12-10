using System.Management.Automation.Language;

namespace Kodemancer.PowerShell.Tests;

public sealed class AstCatalogTests
{
    private static IEnumerable<Type> ConcreteAstTypes() =>
        typeof(Ast).Assembly.GetTypes().Where(t => typeof(Ast).IsAssignableFrom(t) && !t.IsAbstract);

    [Fact]
    public void Types_EveryConcreteAstTypeOfTheSdk_IsClassified_FailClosed()
    {
        // M1-18b: an SDK upgrade that adds syntax must break here until the new node type is classified.
        var missing = ConcreteAstTypes().Select(t => t.FullName!).Where(n => !AstCatalog.Types.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Types_HasNoStaleEntries()
    {
        var real = ConcreteAstTypes().Select(t => t.FullName!).ToHashSet(StringComparer.Ordinal);
        var stale = AstCatalog.Types.Keys.Where(k => !real.Contains(k)).ToList();
        Assert.Empty(stale);
    }

    [Fact]
    public void Types_UnderstoodSet_IsTheSmallPipelineGrammar()
    {
        var understood = AstCatalog.Types.Where(kv => kv.Value.Length == 0).Select(kv => kv.Key.Split('.')[^1]).Order(StringComparer.Ordinal);
        Assert.Equal(
            ["CommandAst", "CommandParameterAst", "ConstantExpressionAst", "FileRedirectionAst", "MergingRedirectionAst", "NamedBlockAst",
             "PipelineAst", "PipelineChainAst", "ScriptBlockAst", "StringConstantExpressionAst", "VariableExpressionAst"],
            understood);
    }

    [Fact]
    public void UnknownReason_TypeMissingFromTheCatalog_IsUnknown()
    {
        Assert.StartsWith("unclassified syntax", AstCatalog.UnknownReason(typeof(string)), StringComparison.Ordinal);
        Assert.Null(AstCatalog.UnknownReason(typeof(CommandAst)));
        Assert.NotNull(AstCatalog.UnknownReason(typeof(SubExpressionAst)));
    }

    [Fact]
    public void Sdk_IsThePinnedVersion()
    {
        // Decision Log, M1-18a: Microsoft.PowerShell.SDK 7.6.11; parser and executor must be the same engine.
        var version = typeof(Ast).Assembly.GetName().Version!;
        Assert.Equal((7, 6), (version.Major, version.Minor));
    }
}
