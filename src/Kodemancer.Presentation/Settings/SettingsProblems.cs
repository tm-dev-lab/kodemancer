using Kodemancer.Hosting;

namespace Kodemancer.Presentation.Settings;

/// <summary>What a problem's one button does.</summary>
public enum ProblemAction
{
    None,
    ReplaceKey,
    TestAgain,
    EditAddress,
    TryAgain,
}

/// <summary>
/// gap2/SettingsStates A and B: one plain sentence, what is kept, one action and the code behind "Show details". Red for a
/// refusal or a failure, amber for "works but cannot be used yet" (credit, a session that cannot keep keys).
/// </summary>
public sealed record SettingsProblem(string Title, string Body, string? ActionText, ProblemAction Action, string Code, bool Warning)
{
    public bool HasAction => ActionText is not null;
}

/// <summary>A row's status word and tone (the pill at its right; the word carries the meaning, never the colour alone).</summary>
public enum RowStatus
{
    NeedsKey,
    KeySaved,
    NoKeyNeeded,
    Works,
    DidNotWork,
    Testing,
}

/// <summary>Maps Hosting's coded results to the frames' words. Pure, tested on Linux.</summary>
public static class SettingsProblems
{
    public static string Word(RowStatus status) => status switch
    {
        RowStatus.NeedsKey => SettingsText.NeedsAKey,
        RowStatus.KeySaved => SettingsText.KeySaved,
        RowStatus.NoKeyNeeded => SettingsText.NoKeyNeeded,
        RowStatus.Works => SettingsText.Works,
        RowStatus.DidNotWork => SettingsText.DidNotWork,
        _ => SettingsText.Testing,
    };

    /// <summary>A test's problem; null when it worked. <paramref name="inForm"/>: the add form offers "Edit the address".</summary>
    public static SettingsProblem? ForTest(KeyTestResult result, string service, bool inForm)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Status switch
        {
            KeyTestStatus.Ok => null,
            KeyTestStatus.Refused => new(SettingsText.RefusedTitle(service), SettingsText.RefusedBody, SettingsText.ReplaceKey,
                ProblemAction.ReplaceKey, "invalid_api_key · " + result.Code, false),
            KeyTestStatus.Unreachable => new(SettingsText.UnreachableTitle, SettingsText.UnreachableBody,
                inForm ? SettingsText.EditTheAddress : SettingsText.TestAgain, inForm ? ProblemAction.EditAddress : ProblemAction.TestAgain,
                "invalid_base_url · " + result.Code, false),
            _ when result.Code is "limit_billing" or "limit_spendlimit" or "limit_dailyquota" or "http_402" =>
                new(SettingsText.NoCreditTitle, SettingsText.NoCreditBody(service), SettingsText.TestAgain, ProblemAction.TestAgain,
                    "quota_exceeded · " + result.Code, true),
            _ when ForKey(result.Code, service) is { } key => key,
            _ => new(SettingsText.FailedTitle(service), SettingsText.FailedBody, SettingsText.TestAgain, ProblemAction.TestAgain, result.Code, false),
        };
    }

    /// <summary>A key that was not stored or cannot be read (gap2/SettingsStates B); null for any other code.</summary>
    public static SettingsProblem? ForKey(string code, string service) => code switch
    {
        "credman_failed" => new(SettingsText.NotSavedTitle, SettingsText.NotSavedBody, SettingsText.TryAgain, ProblemAction.TryAgain, code, false),
        "credman_missing" => new(SettingsText.MissingTitle(service), SettingsText.MissingBody, SettingsText.AddTheKey, ProblemAction.ReplaceKey, code, false),
        "credman_unsupported" => new(SettingsText.CannotKeepTitle, SettingsText.CannotKeepBody, null, ProblemAction.None, code, true),
        _ => null,
    };

    /// <summary>The inline line under the key box for a refusal that is the person's to fix (nothing was stored).</summary>
    public static string? KeyEntryError(string? code) => code switch
    {
        ConnectionKeys.KeyEmpty => SettingsText.KeyEmpty,
        ConnectionKeys.KeyTooLong => SettingsText.KeyTooLong,
        _ => null,
    };
}
