using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class CommandTokenizerTests
{
    private static string[] Tokens(string command)
    {
        var r = CommandTokenizer.Tokenize(command);
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error);
        return [.. r.Value];
    }

    [Fact]
    public void Tokenize_WhitespaceAndQuotes_GroupAndRemoveQuotes_LTP053()
    {
        Assert.Equal(["git", "commit", "-m", "fix the bug"], Tokens("git commit -m \"fix the bug\""));
        Assert.Equal(["echo", "it's"], Tokens("echo \"it's\""));
        Assert.Equal(["echo", "say \"hi\""], Tokens("echo 'say \"hi\"'"));
        Assert.Equal(["a", "b"], Tokens("  a \t\n b  "));
    }

    [Fact]
    public void Tokenize_AdjacentQuotedParts_JoinOneToken_LTP053()
    {
        Assert.Equal(["ab cd"], Tokens("a\"b c\"d"));
        Assert.Equal(["x", ""], Tokens("x \"\""));
        Assert.Equal(["--name=a b"], Tokens("--name='a b'"));
    }

    [Fact]
    public void Tokenize_ShellMetacharacters_ArePassedLiterally_LTP053()
    {
        Assert.Equal(["echo", "a;", "rm", "-rf", "/", "|", "cat", ">", "x", "&&", "$HOME", "`id`", "$(id)", "*"],
            Tokens("echo a; rm -rf / | cat > x && $HOME `id` $(id) *"));
    }

    [Fact]
    public void Tokenize_BackslashIsNotAnEscape_LTP053()
    {
        Assert.Equal(["printf", "a\\nb", "C:\\dir\\"], Tokens("printf a\\nb C:\\dir\\"));
        Assert.Equal(["echo", "a\\", "b"], Tokens("echo \"a\\\" b"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Tokenize_Empty_IsError_LTP053(string? command)
    {
        var r = CommandTokenizer.Tokenize(command);
        Assert.False(r.IsSuccess);
        Assert.Contains("empty", r.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("echo \"unterminated")]
    [InlineData("echo 'unterminated")]
    [InlineData("echo \"a\" 'b")]
    public void Tokenize_UnclosedQuote_IsError_LTP053(string command)
    {
        var r = CommandTokenizer.Tokenize(command);
        Assert.False(r.IsSuccess);
        Assert.Contains("unclosed", r.Error, StringComparison.Ordinal);
    }
}
