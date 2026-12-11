using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell.Tests;

public sealed class ShellParserTests
{
    private static ShellPlan Plan(string text)
    {
        var r = ShellParser.Parse(text);
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error.Message);
        return r.Value;
    }

    private static ShellPart Single(string text)
    {
        var plan = Plan(text);
        Assert.Empty(plan.Unknowns);
        return Assert.Single(plan.Parts);
    }

    [Fact]
    public void Parse_Chain_KeepsOperatorsAndNativeTokens()
    {
        var plan = Plan("git status && git diff || git log");
        var links = Assert.Single(plan.Statements).Links;
        Assert.Equal([ChainOperator.None, ChainOperator.And, ChainOperator.Or], links.Select(l => l.Operator));
        Assert.Equal(["git", "status"], links[0].Pipeline.Parts[0].Tokens);
        Assert.All(plan.Parts, p => Assert.Equal(ShellPartKind.Native, p.Kind));
    }

    [Fact]
    public void Parse_SemicolonsAndNewlines_SplitStatements()
    {
        Assert.Equal(3, Plan("cd src; dotnet build\ngit status").Statements.Count);
        Assert.Equal(2, Plan("git status\r\ngit diff").Statements.Count);
    }

    [Fact]
    public void Parse_Pipeline_ResolvesAliasesAndKeepsPositions()
    {
        var plan = Plan("ls -la | head");
        var parts = plan.Parts.ToList();
        Assert.Equal(ShellPartKind.Cmdlet, parts[0].Kind);
        Assert.Equal("ls", parts[0].Name);
        Assert.Equal("Get-ChildItem", parts[0].CanonicalName);
        var la = Assert.Single(parts[0].Arguments);
        Assert.Equal(("la", "-la"), (la.Parameter, la.Value));
        Assert.Equal((ShellPartKind.Native, 1), (parts[1].Kind, parts[1].Position));
    }

    [Fact]
    public void Parse_Redirects_FileNullAndMerge()
    {
        var part = Single("dotnet test 2>&1 > out.txt 3>> w.txt");
        Assert.Equal(3, part.Redirects.Count);
        Assert.Contains(part.Redirects, r => (r.From, r.Kind, r.To) == (OutputChannel.Error, ShellRedirectKind.Merge, OutputChannel.Output));
        Assert.Contains(part.Redirects, r => (r.From, r.Kind, r.Path, r.Append) == (OutputChannel.Output, ShellRedirectKind.File, "out.txt", false));
        Assert.Contains(part.Redirects, r => (r.From, r.Path, r.Append) == (OutputChannel.Warning, "w.txt", true));
        Assert.Equal(ShellRedirectKind.Null, Single("git status > $null").Redirects[0].Kind);
    }

    [Fact]
    public void Parse_QuotedForms_AreResolved()
    {
        Assert.Equal(["Write-Output", "hi", "there", "a b"], Single("echo “hi” ‘there’ \"a b\"").CanonicalTokens);
        Assert.Equal("a\tb", Single("echo a`tb").Arguments[0].Value);
        Assert.Equal("$HOME", Single("echo `$HOME").Arguments[0].Value);
        Assert.Equal("hello", Single("echo @'\nhello\n'@").Arguments[0].Value);
        Assert.Equal("x", Single("echo @\"\nx\n\"@").Arguments[0].Value);
        Assert.True(Single("echo 'q'").Arguments[0].Quoted);
    }

    [Fact]
    public void Parse_Parameters_DashFormsAttachedValuesAndDoubleDash()
    {
        var part = Single("Remove-Item –Recurse —Force -Path:x -n:5");
        Assert.Equal(["-Recurse", "-Force", "-Path:x", "-n:5"], part.Arguments.Select(a => a.Value));
        Assert.Equal("x", part.Arguments[2].Attached);
        Assert.Equal(["git", "log", "--oneline", "-5", "--", "src"], Single("git log --oneline -5 -- src").Tokens);
        Assert.Equal(["git", "-c", "core.pager=x", "status"], Single("git -c core.pager=x status").Tokens);
    }

    [Fact]
    public void Parse_Numbers_DecimalOnly()
    {
        Assert.Equal(["x", "1.5", "-5", "10"], Single("x 1.5 -5 10").Tokens);
        Assert.Contains(Plan("x 0x10").Unknowns, u => u.Extent.Text == "0x10");
    }

    [Fact]
    public void Parse_Comment_IsIgnored()
    {
        Assert.Equal(["git", "status"], Single("git status # note: rm -rf /").Tokens);
    }

    [Fact]
    public void Parse_CallOperator_ConstantTargetIsAPart()
    {
        var part = Single("& 'C:\\tools\\x.exe' a");
        Assert.True(part.CallOperator);
        Assert.Equal(["C:\\tools\\x.exe", "a"], part.Tokens);
        Assert.Equal(ShellPartKind.Native, part.Kind);
    }

    [Theory]
    [InlineData("$(evil)", "$(evil)", "subexpression")]
    [InlineData("& $x a", "& $x a", "computed")]
    [InlineData("git @args", "@args", "splatting")]
    [InlineData("Get-Content $env:USERPROFILE", "$env:USERPROFILE", "variable")]
    [InlineData("echo \"$HOME\"", "\"$HOME\"", "expanded")]
    [InlineData("$x = 1", "$x = 1", "assignment")]
    [InlineData(". ./x.ps1", ". ./x.ps1", "dot-sourcing")]
    [InlineData("a | b &", "a | b", "background")]
    [InlineData("git status && git diff &", "git status && git diff", "background")]
    [InlineData("function f { rm x }", "function f { rm x }", "function")]
    [InlineData("if ($true) { git status }", "if ($true) { git status }", "control flow")]
    [InlineData("ForEach-Object { rm x }", "{ rm x }", "script block")]
    [InlineData("Get-Item (Get-Location)", "(Get-Location)", "( )")]
    [InlineData("[IO.File]::Delete('x')", "[IO.File]::Delete('x')", "method call")]
    [InlineData("ls a,b.txt", "a,b.txt", "comma")]
    [InlineData("x @{a=1}", "@{a=1}", "hashtable")]
    [InlineData("using namespace System", "using namespace System", "using")]
    [InlineData("'text' | Out-File a", "'text'", "expression")]
    [InlineData("x > $out", "> $out", "redirect target")]
    [InlineData("x -Path:$p", "-Path:$p", "parameter value")]
    [InlineData("git -C:'a b'", "-C:'a b'", "quoted value")]
    public void Parse_NonConstantSyntax_IsAnUnknownFragment(string text, string fragment, string reason)
    {
        var plan = Plan(text);
        Assert.Contains(plan.Unknowns, u => u.Extent.Text == fragment && u.Reason.Contains(reason, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Parse_StopParsing_RestOfTheLineIsUnknown()
    {
        var plan = Plan("cmd --% /c dir & echo");
        var unknown = Assert.Single(plan.Unknowns);
        Assert.Equal("--% /c dir & echo", unknown.Extent.Text);
        var part = Assert.Single(plan.Parts);
        Assert.True(part.HasUnknown);
        Assert.Equal(["cmd"], part.Tokens);
        // A quoted '--%' is a plain argument.
        Assert.Empty(Plan("git log '--%'").Unknowns);
    }

    [Fact]
    public void Parse_UnknownFragments_CarryNestedCommandsForHardDenials()
    {
        var plan = Plan("if ($true) { sudo make -j 2 }; $(rm -rf /)");
        var nested = plan.Unknowns.SelectMany(u => u.Nested).Select(n => string.Join(' ', n)).ToList();
        Assert.Contains("sudo make -j 2", nested);
        Assert.Contains("Remove-Item -rf /", nested);
    }

    [Fact]
    public void Parse_PartWithAnUnknownArgument_IsFlagged()
    {
        var plan = Plan("Remove-Item $target -Recurse");
        var part = Assert.Single(plan.Parts);
        Assert.True(part.HasUnknown);
        Assert.Equal(["-Recurse"], part.Arguments.Select(a => a.Value));
    }

    [Theory]
    [InlineData("echo \"unclosed")]
    [InlineData("git status &&")]
    [InlineData("a | | b")]
    public void Parse_InvalidSyntax_IsATypedError(string text)
    {
        var r = ShellParser.Parse(text);
        Assert.False(r.IsSuccess);
        Assert.StartsWith("the command is not valid PowerShell 7 syntax", r.Error.Message, StringComparison.Ordinal);
        Assert.NotEmpty(r.Error.Errors);
    }

    [Theory]
    [InlineData("dotnet test || exit 1")]
    [InlineData("git status && return")]
    [InlineData("git status | throw")]
    public void Parse_KeywordAfterAChainOperator_IsATypedError_M1_18a(string text)
    {
        // The spike: `cmd || exit 1` parses in 7.6 but `exit` is then looked up as a command and fails.
        var r = ShellParser.Parse(text);
        Assert.False(r.IsSuccess);
        Assert.Contains("is a PowerShell keyword", r.Error.Message, StringComparison.Ordinal);
        Assert.Contains("if (-not $?) { exit 1 }", r.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_IsAvailableThroughTheCoreSeam()
    {
        IShellParser parser = ShellParser.Instance;
        Assert.True(parser.Parse("git status").IsSuccess);
    }
}
