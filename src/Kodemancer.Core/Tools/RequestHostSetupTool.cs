using System.Text.Json;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tools;

/// <summary>
/// Elevation guidance (Decision Log Q2, LTP-058 Kodemancer override). The agent never runs elevated; it tries a
/// per-user install first and otherwise asks the user through <c>request_host_setup</c>. No installer is named
/// anywhere (BLUEPRINT principle 8). None of these messages is a denial under LTP-018.
/// </summary>
public static class ElevationGuidance
{
    /// <summary>Windows ERROR_ELEVATION_REQUIRED.</summary>
    public const int ErrorElevationRequired = 740;

    public const string Text =
        "First try a per-user install that needs no administrator rights (a user-scope option of the installer, or a tool "
        + "kept in the workspace or the user profile). If administrator rights are truly required, call request_host_setup "
        + "with what is needed, why, the exact commands, the scope and a verify command; the user performs it and the task "
        + "resumes. This is not a denial";

    /// <summary>LTP-058: the privilege refusal.</summary>
    public const string PrivilegeRefusal = "privilege escalation is never run by the agent. " + Text;

    /// <summary>LTP-059 addition: a timeout with no output at all may be a hidden elevation (UAC) prompt.</summary>
    public const string SilentTimeoutHint =
        "[the command printed nothing before the limit: it may be waiting for input or for a hidden administrator (elevation) "
        + "prompt. " + Text + "]";

    /// <summary>The model-facing start failure; error 740 maps to the elevation guidance.</summary>
    public static string StartFailure(string program, string message, int nativeErrorCode) =>
        nativeErrorCode == ErrorElevationRequired
            ? $"could not start `{program}`: it requires administrator rights (error 740). {Text}"
            : $"could not start `{program}`: {message} (error {nativeErrorCode})";
}

/// <summary>
/// <c>request_host_setup</c> (Developer only, LTP-039 matrix): validates the request and hands it to the loop,
/// which ends the run as <see cref="LoopOutcome.HostSetupNeeded"/>. The commands are never run here. M2-15 review F-01:
/// the verify command must be one <c>setup-done</c> can run as a proof entry (<see cref="ProofEntryCheck.Refusal"/>,
/// with the project policy from <paramref name="policy"/>) and hold no secret, or the wait could never be verified.
/// </summary>
public sealed class RequestHostSetupTool(Func<CommandPolicy>? policy = null) : ITool
{
    public const string ToolName = "request_host_setup";

    /// <summary>Field caps: the request is shown to a human, not a script.</summary>
    public const int MaxTextChars = 2000;

    public const int MaxCommands = 20;

    public string Name => ToolName;

    /// <summary>It changes nothing in the workspace.</summary>
    public bool IsReadOnly => true;

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Ask the user to make a host change you cannot make without administrator rights (for example a machine-wide "
        + "install). Try a per-user install first. This ends your session; the user runs the commands, the app runs the "
        + "verify command without elevation and the task resumes. It is not a failure. "
        + "Write the commands for Windows PowerShell 5.1: the user pastes and runs them there, one at a time, as administrator.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["what","why","origin","commands","scope","verify_command"],"properties":{
          "what":{"type":"string","description":"What is needed, in a short phrase."},
          "why":{"type":"string","description":"Why the task needs it."},
          "origin":{"type":"string","description":"Where the need came from: the file, command output or reason that showed it."},
          "commands":{"type":"array","items":{"type":"string"},"minItems":1,"description":"Exact commands for the user to run, in order."},
          "scope":{"type":"string","enum":["user","machine"],"description":"Who the change applies to."},
          "verify_command":{"type":"string","description":"A command that succeeds without elevation once the setup is done."}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var parsed = Parse(args, ctx.Sandbox.Root, policy?.Invoke());
        return Task.FromResult(parsed.TryGetValue(out var request)
            ? ToolOutput.Ok($"host setup requested: {request.What}. The session ends here; the user will perform it.") with { HostSetup = request }
            : ToolOutput.Error(parsed.Error));
    }

    /// <summary>Validates the arguments; failures are model-facing (LTP-008) and let the run continue.</summary>
    /// <param name="root">Canonical workspace root the verify command will run in.</param>
    /// <param name="policy">The project's command policy (its denied patterns refuse a verify too).</param>
    public static Result<HostSetupRequest, string> Parse(JsonElement args, string root, CommandPolicy? policy = null)
    {
        var what = Field(args, "what", out var err);
        var why = err is null ? Field(args, "why", out err) : null;
        var origin = err is null ? Field(args, "origin", out err) : null;
        var verify = err is null ? Field(args, "verify_command", out err) : null;
        var scopeText = err is null ? Field(args, "scope", out err) : null;
        if (err is not null)
        {
            return Fail(err);
        }
        if (VerifyProblem(verify!, root, policy) is { } verifyError)
        {
            return Fail(verifyError);
        }
        HostSetupScope scope;
        switch (scopeText)
        {
            case "user":
                scope = HostSetupScope.User;
                break;
            case "machine":
                scope = HostSetupScope.Machine;
                break;
            default:
                return Fail("`scope` must be \"user\" or \"machine\"");
        }
        if (!args.TryGetProperty("commands", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return Fail("field `commands` (array of strings) is required");
        }
        var commands = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !ToolArgs.TryGetString(item, out var c) || string.IsNullOrWhiteSpace(c))
            {
                return Fail("every entry of `commands` must be a non-empty string");
            }
            if (c.Length > MaxTextChars)
            {
                return Fail($"a command is longer than {MaxTextChars} characters");
            }
            commands.Add(c.Trim());
        }
        if (commands.Count is 0 or > MaxCommands)
        {
            return Fail($"`commands` must hold 1 to {MaxCommands} commands");
        }
        return new HostSetupRequest(what!, why!, origin!, commands, scope, verify!);
    }

    /// <summary>
    /// M2-15 review F-01/F-03: why <c>setup-done</c> could never run <paramref name="verify"/>, or null. A missing program
    /// is fine: the setup is what installs it.
    /// </summary>
    private static string? VerifyProblem(string verify, string root, CommandPolicy? policy)
    {
        if (ProofEntryCheck.Refusal(verify, root, policy, OperatingSystem.IsWindows()) is { } refusal)
        {
            return $"`verify_command` cannot be run by the app ({refusal.Code}): "
                + ProofRunner.RedactOrWithhold(SecretRedactor.Redact, refusal.Detail)
                + ". Give one program with its arguments, run directly: no shell operators, no shell or script wrapper, "
                + "no path outside the workspace (for example `tool --version`)";
        }
        return ProofRunner.RedactOrWithhold(SecretRedactor.Redact, verify) == verify
            ? null
            : "`verify_command` must not hold a secret (a key, token or password): it is stored and shown to the user";
    }

    private static string? Field(JsonElement args, string key, out string? error)
    {
        var text = ToolArgs.Text(args, key, required: true, out error);
        if (error is not null)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            error = $"field `{key}` must not be empty";
            return null;
        }
        if (text.Length > MaxTextChars)
        {
            error = $"field `{key}` is longer than {MaxTextChars} characters";
            return null;
        }
        return text.Trim();
    }

    private static Result<HostSetupRequest, string> Fail(string message) => Result.Fail<HostSetupRequest, string>(message);
}
