using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Delivery.Autonomy;

/// <summary>
/// M3-22a (3), (4) and (5) with the owner's run of 2026-12-11 (Autonomous, Node from winget): the exact question texts, the
/// denials the session saw, the rewrite's facts and the console's code page.
/// </summary>
public sealed class OwnerRunAnswersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 22, 10, 0, TimeSpan.Zero);

    /// <summary>The question of the owner's last session, as the executor submitted it (<c>last_result.question</c>).</summary>
    private static readonly ExecutorQuestion Last = new(
        "A política do modo autônomo continua negando todos os comandos de shell (inclusive 'node -v' e 'npm -v'). Sem isso não é possível gerar o package-lock.json nem rodar as provas npm run build e npm test da T01. Como prosseguir?",
        [
            "Liberar na política, só para esta tarefa e nesta pasta do projeto, os comandos npm install, npm run build e npm test (e node -v / npm -v para verificação); depois eu gero e valido o package-lock.json.",
            "Gerar o package-lock.json fora do modo autônomo (npm install com Node 18+ na pasta do projeto), commitá-lo, e retomar a T01 para rodar as provas.",
            "Aceitar a T01 sem o package-lock.json gerado e tratar o critério 1 e as provas como pendentes.",
        ]);

    /// <summary>The earlier question, as the note quotes it, with the option the app took then.</summary>
    private static readonly ExecutorQuestion Earlier = new(
        "A política do modo autônomo continua negando todos os comandos de shell/npm (\"Command execution denied by user policy\"), mesmo após a sua liberação de npm install, npm run build e npm test. Sem isso não consigo gerar o package-lock.json nem rodar as provas da T01. Como prosseguir?",
        ["Liberar na política, só para esta tarefa e nesta pasta do projeto, os comandos npm install, npm run build e npm test; depois eu gero e valido o package-lock.json."]);

    private static readonly AloneDecision Denied = AloneDecision.Of(DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now,
    [
        "node -v; npm -v; Get-ChildItem -Force | Select-Object Name",
        "`npm -v`: `npm` runs the PowerShell script `C:\\nodejs\\npm.ps1` next to the program on PATH; a script runs arbitrary code; it is never auto-allowed (LTP-070)",
    ]);

    private static ExecutorResult Asked(ExecutorQuestion q) => new([], [], [], "", null, q);

    [Fact]
    public void For_OwnersLastQuestion_NeverChoosesAPolicyChangeOrWorkOutsideTheMode_M3_22a()
    {
        var (decision, note) = CarefulAnswer.For(Asked(Last), Now);

        Assert.Equal(AutonomyCodes.MostCarefulOption, decision.Reason);
        Assert.Equal("chosen: " + Last.Options[2], decision.Details[1]);
        Assert.Contains("not taken: " + Last.Options[0], decision.Details);
        Assert.Contains("not taken: " + Last.Options[1], decision.Details);
        Assert.DoesNotContain("Liberar", note, StringComparison.Ordinal);
    }

    [Fact]
    public void For_OwnersEarlierQuestion_EveryOptionOutOfReach_InventsNoChoice_M3_22a()
    {
        var (decision, note) = CarefulAnswer.For(Asked(Earlier), Now);

        Assert.Equal(AutonomyCodes.OptionsOutOfReach, decision.Reason);
        Assert.DoesNotContain(decision.Details, d => d.StartsWith("chosen:", StringComparison.Ordinal));
        Assert.Contains("no one can carry out", note, StringComparison.Ordinal);
        Assert.Contains("changes the least", note, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Add the allowlist entry for npm", true)]
    [InlineData("Ask the human to change the permission policy", true)]
    [InlineData("Run it outside Autonomous mode", true)]
    [InlineData("Keep the existing rows", false)]
    [InlineData("Write the lock file by hand from package.json", false)]
    public void OutOfReach_OptionsThatNeedPermissionsPolicyOrTheMode_M3_22a(string option, bool expected) =>
        Assert.Equal(expected, CarefulAnswer.OutOfReach(option));

    [Fact]
    public void CommandNeeded_OwnersQuestionAfterADenial_IsAPlainBlockNamingTheCommand_M3_22a()
    {
        foreach (var q in new[] { Last, Earlier })
        {
            var block = CarefulAnswer.CommandNeeded(Asked(q), [Denied])!;

            Assert.Equal(SetupCodes.CommandNeeded, block.Code);
            Assert.Equal(BlockClass.Environmental, block.Class); // no automatic rewrite, no question loop (M3-36's retry is Quality only)
            Assert.Contains("`node -v; npm -v; Get-ChildItem -Force | Select-Object Name`", block.Detail, StringComparison.Ordinal);
            Assert.Contains("npm.ps1", block.Detail, StringComparison.Ordinal);
            Assert.Contains(q.Text, block.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CommandNeeded_NoDenialInTheSession_OrNoQuestion_IsNull_M3_22a()
    {
        Assert.Null(CarefulAnswer.CommandNeeded(Asked(Last), []));
        Assert.Null(CarefulAnswer.CommandNeeded(new ExecutorResult([], [], [], "", new ScopeRequest(["a"], "why"), null), [Denied]));
    }

    [Fact]
    public void Brief_RewriteGetsTheDenialsAndTheSetupAsFacts_M3_22a()
    {
        var task = new TaskState
        {
            TaskId = "T01",
            DecidedAlone = [Denied, Denied],
            LastSetup = new SetupResult(SetupStatus.Failed, "npm ci", 1, "npm ERR! missing lock file\n", null, Now),
        };
        var facts = RewriteRequest.FactsOf(task);
        Assert.Single(facts, f => f.Contains("npm -v", StringComparison.Ordinal)); // the same denial once
        Assert.Contains(facts, f => f.Contains("the setup command `npm ci` failed (exit 1)", StringComparison.Ordinal)
            && f.Contains("missing lock file", StringComparison.Ordinal));
        Assert.Contains(RewriteRequest.FactsOf(new TaskState { TaskId = "T01" }), f => f.Contains("no setup has run", StringComparison.Ordinal));

        var doc = new TaskDocument("T01", "Base", [], ["**"], TaskTier.Normal, [], ["npm run build"], [], "Do it", ["It builds"], []);
        var brief = ModelTaskRewriter.Brief(new RewriteRequest("/r", "001", doc, [], new BlockInfo("tests_failed", BlockClass.Quality, "x"), "tsc missing")
        {
            EnvironmentFacts = facts,
        });
        Assert.Contains("## Environment facts (from the app, not the code)", brief, StringComparison.Ordinal);
        Assert.Contains("never ran", brief, StringComparison.Ordinal);
        Assert.Contains("do not blame the code", ModelTaskRewriter.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_Cp850CmdLineAfterUtf8NpmLines_ReadsBoth_M3_22a()
    {
        var cp850 = ConsoleText.CodePage(850)!;
        var bytes = Encoding.UTF8.GetBytes("> kodemancer-app@1.0.0 build\n> tsc — ok?\n")
            .Concat(cp850.GetBytes("'tsc' não é reconhecido como um comando interno\r\n")).ToArray();

        var text = ConsoleText.Decode(bytes, cp850);

        Assert.Equal("> kodemancer-app@1.0.0 build\n> tsc — ok?\n'tsc' não é reconhecido como um comando interno\r\n", text);
        Assert.DoesNotContain('\uFFFD', text);
        Assert.Contains('\uFFFD', ConsoleText.Decode(cp850.GetBytes("não é reconhecido"), null)); // no code page known: lossy as before
    }

    [Fact]
    public void Capture_Cp850Bytes_DecodedWithTheConsoleCodePageOnWindows_M3_22a()
    {
        var buffer = new HeadTailBuffer();
        var cp850 = ConsoleText.CodePage(850)!;
        buffer.Append(cp850.GetBytes("não é reconhecido\r\n"));
        var text = buffer.ToText();
        if (OperatingSystem.IsWindows() && ConsoleText.Fallback is { CodePage: 850 })
            Assert.Equal("não é reconhecido\r\n", text);
        else
            Assert.Equal(ConsoleText.Decode(cp850.GetBytes("não é reconhecido\r\n")), text);
    }
}
