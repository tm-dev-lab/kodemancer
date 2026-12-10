using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery.Executor;

namespace Kodemancer.Core.Tests.Delivery.Executor;

/// <summary>RPL-060: short, calm, generic; the session's own tools are the only names it uses.</summary>
public sealed partial class ExecutorPromptTests
{
    [Fact]
    public void Text_StaysUnderTheLineBudget_RPL060()
    {
        Assert.InRange(ExecutorPrompt.Text.Split('\n').Length, 10, ExecutorPrompt.MaxLines);
    }

    [Fact]
    public void Text_HasNoAllCapsEmphasis_RPL060()
    {
        Assert.Empty(Shouting().Matches(ExecutorPrompt.Text));
    }

    [Theory]
    [InlineData("npm")]
    [InlineData("dotnet")]
    [InlineData("pytest")]
    [InlineData("cargo")]
    [InlineData("gradle")]
    [InlineData("python")]
    [InlineData("java")]
    [InlineData("powershell")]
    [InlineData("bash")]
    [InlineData("git")]
    [InlineData("claude")]
    [InlineData("gpt")]
    [InlineData("gemini")]
    [InlineData("anthropic")]
    [InlineData("openai")]
    [InlineData("ask_architect")]
    public void Text_NamesNoStackToolOrModel_RPL060(string name)
    {
        Assert.DoesNotMatch(new Regex($@"\b{Regex.Escape(name)}\b", RegexOptions.IgnoreCase), ExecutorPrompt.Text);
    }

    [Fact]
    public void Text_ExplainsTheResultContract_RPL004()
    {
        foreach (var word in new[] { "submit_result", "needs_scope", "question", "met, partial or not_met", "fixed", "test_added", "contested", "warnings" })
            Assert.Contains(word, ExecutorPrompt.Text, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\b[A-Z]{4,}\b")]
    private static partial Regex Shouting();
}
