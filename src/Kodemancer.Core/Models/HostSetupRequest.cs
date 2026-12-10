namespace Kodemancer.Core.Models;

/// <summary>Who a host setup applies to (BLUEPRINT 4.1, Decision Log Q2).</summary>
public enum HostSetupScope
{
    /// <summary>The current user only; no administrator rights expected.</summary>
    User,

    /// <summary>The whole machine; needs administrator rights.</summary>
    Machine,
}

/// <summary>
/// A host change the agent cannot make itself (Decision Log Q2, LTP-058 Kodemancer override): the user
/// performs it. The commands are text for the human; they never pass through the command gate and are never run
/// by the app. Verify and resume belong to the flow (M2).
/// </summary>
/// <param name="What">What is needed, in a short phrase.</param>
/// <param name="Why">Why the task needs it.</param>
/// <param name="Origin">Where the need came from: the file, command output or reason that showed it (BLUEPRINT 4.1).</param>
/// <param name="Commands">The exact commands the user should run, in order.</param>
/// <param name="Scope">User or machine.</param>
/// <param name="VerifyCommand">A non-elevated command that succeeds once the setup is done.</param>
public sealed record HostSetupRequest(string What, string Why, string Origin, IReadOnlyList<string> Commands, HostSetupScope Scope, string VerifyCommand)
{
    /// <summary>The stable code of the scope (<c>user</c>, <c>machine</c>).</summary>
    public string ScopeCode => Scope == HostSetupScope.Machine ? "machine" : "user";

    /// <summary>
    /// M2-15 review F-03: redacting the stored request changed <see cref="VerifyCommand"/> (it held a secret, or the
    /// redactor gave up), so the stored text is not the command and <c>setup-done</c> must not run it (fail closed).
    /// </summary>
    public bool VerifyWithheld { get; init; }
}
