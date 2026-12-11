using System.Text;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

/// <summary>Front matter of agent-written files is untrusted: hostile YAML is a coded result, promptly, never a crash.</summary>
public sealed class FrontMatterTests
{
    private const string Body = "\n## Objective\nx\n\n## Acceptance Criteria\n1. y\n";

    private const string Head = "id: T1\ntitle: t\ntier: simple\nproof: [ls]\n";

    private static string File(string frontMatter) => "---\n" + frontMatter + "---\n" + Body;

    private static string Code(string frontMatter) => TaskDocument.Parse(File(frontMatter)).Error.Code;

    /// <summary>
    /// Parses on its own thread with a deadline, so a hang fails the test instead of stalling the run. M3-40: on a loaded
    /// 2-core runner a parse that takes milliseconds missed a 5 s deadline (a starved pool or a slow cold start, not told
    /// apart): a dedicated thread, not the pool, and a generous bound; an expanded bomb would take far longer, and the
    /// detail asserts where the parse stopped.
    /// </summary>
    private static async Task<DeliveryError> ErrorWithin(string frontMatter) =>
        (await System.Threading.Tasks.Task.Factory.StartNew(() => TaskDocument.Parse(File(frontMatter)), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(TimeSpan.FromSeconds(30))).Error;

    [Fact]
    public void Parse_SelfRecursiveAliasKey_IsInvalidYaml_NoStackOverflow() =>
        Assert.Equal(DeliveryCodes.InvalidYaml, Code(Head + "? &k [*k]\n: v\n"));

    [Fact]
    public async Task Parse_AliasBombAsKey_IsInvalidYamlPromptly()
    {
        var yaml = new StringBuilder(Head).Append("a: &a [x,x,x,x,x,x,x,x,x]\n");
        for (var c = 'b'; c <= 'k'; c++)
        {
            var prev = (char)(c - 1);
            yaml.Append(c).Append(": &").Append(c).Append(" [").AppendJoin(',', Enumerable.Repeat("*" + prev, 9)).Append("]\n");
        }
        yaml.Append("? *k\n: v\n");
        var error = await ErrorWithin(yaml.ToString());
        Assert.Equal(DeliveryCodes.InvalidYaml, error.Code);
        Assert.Contains("anchors", error.Detail, StringComparison.Ordinal); // Stopped at the first anchor, not by a parser limit.
    }

    [Fact]
    public async Task Parse_DeepNesting_IsInvalidYaml()
    {
        var deep = "z: " + new string('[', 2000) + new string(']', 2000) + "\n";
        var error = await ErrorWithin(Head + deep);
        Assert.Equal(DeliveryCodes.InvalidYaml, error.Code);
        Assert.Contains("deeper than 2", error.Detail, StringComparison.Ordinal); // Our limit fires before YamlDotNet's.
    }

    [Theory]
    [InlineData("scope: [[a]]\n")]
    [InlineData("scope:\n  a: [b]\n")]
    [InlineData("? [a]\n: v\n")]
    [InlineData("? {a: b}\n: v\n")]
    public void Parse_DeeperThanTwoOrNonScalarKey_IsInvalidYaml(string extra) =>
        Assert.Equal(DeliveryCodes.InvalidYaml, Code(Head + extra));

    [Theory]
    [InlineData("scope: &s [a]\n")]
    [InlineData("x: &v a\ny: *v\n")]
    [InlineData("scope: !!seq [a]\n")]
    [InlineData("x: !custom a\n")]
    public void Parse_AnchorAliasOrTag_IsInvalidYaml(string extra) =>
        Assert.Equal(DeliveryCodes.InvalidYaml, Code(Head + extra));

    [Fact]
    public void Parse_DuplicateKey_IsInvalidYaml() => Assert.Equal(DeliveryCodes.InvalidYaml, Code(Head + "title: again\n"));

    [Fact]
    public void Parse_SyntaxError_IsInvalidYaml() => Assert.Equal(DeliveryCodes.InvalidYaml, Code(Head + "scope: [a\n"));

    [Fact]
    public void Parse_RootNotMapping_IsInvalidYaml() => Assert.Equal(DeliveryCodes.InvalidYaml, Code("- a\n- b\n"));

    [Theory]
    [InlineData("null")]
    [InlineData("~")]
    [InlineData("NULL")]
    [InlineData("")]
    public void Parse_NullRequiredScalar_IsMissingField(string value) =>
        Assert.Equal(DeliveryCodes.MissingField, Code(Head.Replace("id: T1", "id: " + value, StringComparison.Ordinal)));

    [Fact]
    public void Parse_QuotedNull_IsText() =>
        Assert.Equal("null", TaskDocument.Parse(File(Head.Replace("title: t", "title: 'null'", StringComparison.Ordinal))).Value.Title);

    [Theory]
    [InlineData("depends_on: ~\n")]
    [InlineData("depends_on: null\n")]
    [InlineData("depends_on:\n")]
    [InlineData("depends_on: []\n")]
    public void Parse_NullOrEmptyOptionalList_IsEmpty(string extra) =>
        Assert.Empty(TaskDocument.Parse(File(Head + extra)).Value.DependsOn);

    [Fact]
    public void Parse_NullListItem_FailsTheFieldCheck()
    {
        Assert.Equal(DeliveryCodes.InvalidId, Code(Head + "depends_on: [~]\n"));
        Assert.Equal(DeliveryCodes.EmptyProof, Code(Head.Replace("proof: [ls]", "proof: [ls, null]", StringComparison.Ordinal)));
    }

    [Fact]
    public void Parse_EmptyFrontMatterAndComments_IsMissingField() => Assert.Equal(DeliveryCodes.MissingField, Code("# only a comment\n"));
}
