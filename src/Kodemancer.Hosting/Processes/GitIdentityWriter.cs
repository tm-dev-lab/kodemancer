using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting.Processes;

/// <summary>What is wrong with a name or email the person typed (M3-38, frame GitName-2).</summary>
public enum IdentityProblem
{
    None,
    NameEmpty,
    NameInvalid,
    NameTooLong,
    EmailEmpty,
    EmailNoAt,
    EmailInvalid,
    EmailTooLong,
}

/// <summary>
/// M3-38 (owner, 2026-12-11): the person's name and email are written to Git's global settings only when they click Save in the
/// app's form, never silently and never by the CLI. Two runs of <c>git config --global</c> through the app's process runner,
/// each value its own argument (no shell, no quoting). Failures are coded; the app says them in plain words.
/// </summary>
public static class GitIdentityWriter
{
    public const string Git = "git";

    public const string NameInvalidCode = "identity_name_invalid";
    public const string EmailInvalidCode = "identity_email_invalid";
    public const string GitNotFoundCode = "git_not_found";
    public const string SaveFailedCode = "identity_save_failed";
    public const string CanceledCode = "identity_save_canceled";
    /// <summary>The email could not be written and the name written just before it could not be put back either.</summary>
    public const string PartlySavedCode = "identity_save_partial";

    /// <summary>The longest name or email the form takes (review M3-38).</summary>
    public const int MaxLength = 256;

    /// <summary>Read-only queries: Git's effective name and email in a folder, as a commit there would see them.</summary>
    public static readonly IReadOnlyList<IReadOnlyList<string>> Queries =
    [
        ["config", "--get", "user.name"],
        ["config", "--get", "user.email"],
    ];

    /// <summary>
    /// M3-38: whether the hand-off must wait for a name and email: either query finds nothing. Git that cannot run, or a read
    /// that was stopped, is not "missing" (the hand-off then goes on with DLV-084's fallback, as before).
    /// </summary>
    public static async Task<bool> IsMissingAsync(IProcessRunner runner, string folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        foreach (var query in Queries)
        {
            var read = await runner.RunAsync(Git, query, folder, ct).ConfigureAwait(false);
            if (read is null || read.End != ProcessEnd.Exited)
                return false;
            if (read.ExitCode != 0 || string.IsNullOrWhiteSpace(read.Output))
                return true;
        }
        return false;
    }

    /// <summary>The argument list that sets <paramref name="key"/> to <paramref name="value"/>, the value one argument as typed.</summary>
    /// <remarks>M3-38 review F-03: <c>--</c> ends Git's options, so a value such as <c>-n</c> or <c>--unset</c> is stored as typed.</remarks>
    public static IReadOnlyList<string> SetArgs(string key, string value) => ["config", "--global", "--", key, value];

    /// <summary>Reads <paramref name="key"/> from Git's global settings only (to put it back if the save stops half-way).</summary>
    public static IReadOnlyList<string> GetGlobalArgs(string key) => ["config", "--global", "--get", key];

    /// <summary>Removes <paramref name="key"/> from Git's global settings.</summary>
    public static IReadOnlyList<string> UnsetArgs(string key) => ["config", "--global", "--unset", key];

    /// <summary>The name's problem first, then the email's; trimmed values are what is saved.</summary>
    public static IdentityProblem Check(string? name, string? email)
    {
        var n = name?.Trim() ?? string.Empty;
        var e = email?.Trim() ?? string.Empty;
        if (n.Length == 0)
            return IdentityProblem.NameEmpty;
        if (n.Length > MaxLength)
            return IdentityProblem.NameTooLong;
        if (n.Any(char.IsControl) || n.IndexOfAny(['<', '>']) >= 0)
            return IdentityProblem.NameInvalid;
        return CheckEmail(e);
    }

    /// <summary>An email has one @ with text on both sides, a dot after it, and no spaces, angle brackets or control characters.</summary>
    public static IdentityProblem CheckEmail(string? email)
    {
        var e = email?.Trim() ?? string.Empty;
        if (e.Length == 0)
            return IdentityProblem.EmailEmpty;
        if (e.Length > MaxLength)
            return IdentityProblem.EmailTooLong;
        var at = e.IndexOf('@', StringComparison.Ordinal);
        if (at < 0)
            return IdentityProblem.EmailNoAt;
        var domain = e[(at + 1)..];
        if (at == 0 || domain.Length == 0 || domain.Contains('@', StringComparison.Ordinal) || !domain.Contains('.', StringComparison.Ordinal)
            || domain.StartsWith('.') || domain.EndsWith('.') || e.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>'))
            return IdentityProblem.EmailInvalid;
        return IdentityProblem.None;
    }

    /// <summary>
    /// Writes <c>user.name</c> then <c>user.email</c> to Git's global settings, in <paramref name="workingDirectory"/> (any existing
    /// folder; the global file does not depend on it). Invalid values are refused before Git runs. Returns the saved name.
    /// Outer spaces are trimmed; spaces inside a value are kept. If the email cannot be written, the global name is put back as it
    /// was (or removed if there was none); if that fails too, the error is <see cref="PartlySavedCode"/>.
    /// </summary>
    public static async Task<Result<string, HostingError>> SaveAsync(IProcessRunner runner, string name, string email, string workingDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentException.ThrowIfNullOrEmpty(workingDirectory);
        switch (Check(name, email))
        {
            case IdentityProblem.None:
                break;
            case IdentityProblem.NameEmpty or IdentityProblem.NameInvalid or IdentityProblem.NameTooLong:
                return new HostingError(NameInvalidCode, "the name is empty or has characters Git does not keep");
            default:
                return new HostingError(EmailInvalidCode, "the email is not valid");
        }
        var (n, e) = (name.Trim(), email.Trim());
        var before = await runner.RunAsync(Git, GetGlobalArgs("user.name"), workingDirectory, ct).ConfigureAwait(false);
        if (before is null)
            return new HostingError(GitNotFoundCode, "git could not be started");
        if (before.End == ProcessEnd.Canceled)
            return new HostingError(CanceledCode, "reading user.name was cancelled");
        // Exit 1 is "not set"; any other failure means the old name is unknown, so nothing is written.
        if (before.ExitCode is not (0 or 1))
            return new HostingError(SaveFailedCode, $"git config --global --get user.name failed: {before.Output.Trim()}");
        var oldName = before.ExitCode == 0 ? (before.StandardOutput ?? before.Output).TrimEnd('\r', '\n') : null;

        if (Failed(await runner.RunAsync(Git, SetArgs("user.name", n), workingDirectory, ct).ConfigureAwait(false), "user.name") is { } nameFailed)
            return nameFailed;
        if (Failed(await runner.RunAsync(Git, SetArgs("user.email", e), workingDirectory, ct).ConfigureAwait(false), "user.email") is not { } emailFailed)
            return n;

        // Put the name back as it was, so a failed save changes nothing; not cancellable, it must finish.
        var undo = await runner.RunAsync(Git, oldName is null ? UnsetArgs("user.name") : SetArgs("user.name", oldName), workingDirectory,
            CancellationToken.None).ConfigureAwait(false);
        return undo is { End: ProcessEnd.Exited, ExitCode: 0 }
            ? emailFailed
            : new HostingError(PartlySavedCode, $"{emailFailed.Message}; putting user.name back failed too");
    }

    private static HostingError? Failed(ProcessOutcome? run, string key) => run switch
    {
        null => new HostingError(GitNotFoundCode, "git could not be started"),
        { End: ProcessEnd.Canceled } => new HostingError(CanceledCode, $"setting {key} was cancelled"),
        { ExitCode: not 0 } => new HostingError(SaveFailedCode, $"git config --global {key} failed: {run.Output.Trim()}"),
        _ => null,
    };
}
