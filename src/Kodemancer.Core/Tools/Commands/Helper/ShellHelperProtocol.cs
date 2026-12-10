using System.Security.Cryptography;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.Core.Tools.Commands.Helper;

/// <summary>Why the shell helper refused to run a command (nothing ran).</summary>
public enum ShellHelperRefusal
{
    /// <summary>The helper's own parse of the text differs from the plan the gate approved (or does not parse).</summary>
    PlanMismatch,

    /// <summary>Bad arguments, unreadable command file, or text the helper cannot wrap safely.</summary>
    BadRequest,

    /// <summary>The helper itself failed before or while starting the session.</summary>
    HelperFailure,
}

/// <summary>
/// M1-18c: the contract between <c>run_command</c> and the shell helper (<c>Kodemancer.Shell.exe</c>).
/// <list type="bullet">
/// <item>The command text goes in a UTF-8 file (no BOM) in the command's own temp folder, never through argv quoting;
/// stdin stays the NUL device (LTP-062).</item>
/// <item>argv is exactly <c>--command-file &lt;path&gt; --plan-hash &lt;64 hex&gt; --nonce &lt;32 hex&gt;</c>. The hash is
/// the gate's <see cref="ShellPlanHash"/>; carried in argv, it also catches a file changed after the gate. The nonce is
/// fresh per run (<see cref="NewNonce"/>).</item>
/// <item>The helper re-parses the text with the same parser and refuses on any difference. A refusal exits with one
/// of the reserved codes below AND writes one stderr line <c>kodemancer-shell[&lt;nonce&gt;]: &lt;code&gt;: &lt;message&gt;</c>;
/// the app reports a refusal only when both hold with this run's nonce, so neither a command that happens to exit with a
/// reserved code nor one that prints a look-alike line is ever mistaken for a refusal.</item>
/// <item>Otherwise the exit code is the command's (<see cref="ShellExitStatus"/>), and native stdout/stderr stream
/// through separately, UTF-8.</item>
/// </list>
/// </summary>
public static class ShellHelperProtocol
{
    public const string CommandFileOption = "--command-file";

    public const string PlanHashOption = "--plan-hash";

    public const string NonceOption = "--nonce";

    /// <summary>The command file's name inside the per-command temp folder.</summary>
    public const string CommandFileName = "km-command.ps1.txt";

    /// <summary>Starts the single stderr line of a refusal: <c>kodemancer-shell[&lt;nonce&gt;]: &lt;code&gt;: &lt;message&gt;</c>.</summary>
    public const string StderrMarker = "kodemancer-shell";

    /// <summary>Reserved exit codes ("KM" 0x4B4D in the high word, so no ordinary tool returns them).</summary>
    public const int PlanMismatchExit = 0x4B4D_5301;

    public const int BadRequestExit = 0x4B4D_5302;

    public const int HelperFailureExit = 0x4B4D_5303;

    public static IReadOnlyList<string> Arguments(string commandFile, string planHash, string nonce) =>
        [CommandFileOption, commandFile, PlanHashOption, planHash, NonceOption, nonce];

    /// <summary>A fresh per-run nonce: 128 CSPRNG bits as 32 lowercase hex characters.</summary>
    public static string NewNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public static bool IsWellFormedNonce(string? nonce) =>
        nonce is { Length: 32 } && nonce.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>The nonce argv carries, even when the rest of argv is malformed (so a bad request is still reported).</summary>
    public static string NonceOf(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == NonceOption && IsWellFormedNonce(args[i + 1]))
            {
                return args[i + 1];
            }
        }
        return string.Empty;
    }

    public static int ExitCode(ShellHelperRefusal refusal) => refusal switch
    {
        ShellHelperRefusal.PlanMismatch => PlanMismatchExit,
        ShellHelperRefusal.BadRequest => BadRequestExit,
        _ => HelperFailureExit,
    };

    /// <summary>The stable code a refusal carries on stderr and in the model-facing error.</summary>
    public static string Code(ShellHelperRefusal refusal) => refusal switch
    {
        ShellHelperRefusal.PlanMismatch => "shell_plan_mismatch",
        ShellHelperRefusal.BadRequest => "shell_bad_request",
        _ => "shell_helper_failed",
    };

    /// <summary>The stderr line the helper writes for a refusal.</summary>
    public static string StderrLine(ShellHelperRefusal refusal, string nonce, string message) => $"{Prefix(refusal, nonce)}{message}";

    private static string Prefix(ShellHelperRefusal refusal, string nonce) => $"{StderrMarker}[{nonce}]: {Code(refusal)}: ";

    /// <summary>Parses argv. Error text is for the stderr line.</summary>
    public static Result<(string CommandFile, string PlanHash, string Nonce), string> ParseArguments(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count != 6 || args[0] != CommandFileOption || args[2] != PlanHashOption || args[4] != NonceOption)
        {
            return $"usage: Kodemancer.Shell {CommandFileOption} <file> {PlanHashOption} <hash> {NonceOption} <nonce>";
        }
        if (!ShellPlanHash.IsWellFormed(args[3]))
        {
            return "the plan hash is not 64 lowercase hex characters";
        }
        if (!IsWellFormedNonce(args[5]))
        {
            return "the nonce is not 32 lowercase hex characters";
        }
        return (args[1], args[3], args[5]);
    }

    /// <summary>
    /// The helper's check: the text must parse with <paramref name="parser"/> to a plan whose hash is
    /// <paramref name="expectedHash"/>. Returns the plan to run, or the mismatch message.
    /// </summary>
    public static Result<ShellPlan, string> Verify(string text, string expectedHash, IShellParser parser)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(parser);
        var parsed = parser.Parse(text);
        if (!parsed.TryGetValue(out var plan))
        {
            return $"the helper could not parse the approved command ({parsed.Error.Message}); nothing ran";
        }
        var actual = ShellPlanHash.Compute(plan);
        return string.Equals(actual, expectedHash, StringComparison.Ordinal)
            ? plan
            : "the helper's plan of the command differs from the approved plan; nothing ran";
    }

    /// <summary>The refusal a finished helper run reports, or null when the result is the command's own.</summary>
    public static (ShellHelperRefusal Refusal, string Message)? RefusalOf(CommandResult result, string nonce)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!IsWellFormedNonce(nonce))
        {
            return null;
        }
        if (result.Termination != CommandTermination.Exited || result.ExitCode is not { } code)
        {
            return null;
        }
        ShellHelperRefusal? refusal = code switch
        {
            PlanMismatchExit => ShellHelperRefusal.PlanMismatch,
            BadRequestExit => ShellHelperRefusal.BadRequest,
            HelperFailureExit => ShellHelperRefusal.HelperFailure,
            _ => null,
        };
        if (refusal is not { } r)
        {
            return null;
        }
        var prefix = Prefix(r, nonce);
        var line = result.Stderr.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        return line is null ? null : (r, line[prefix.Length..]);
    }
}
