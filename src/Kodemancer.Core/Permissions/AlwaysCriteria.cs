using System.Text;

namespace Kodemancer.Core.Permissions;

/// <summary>Stable codes for why a command cannot be saved as "always" (LTP-072).</summary>
public enum AlwaysDeniedReason
{
    None,

    /// <summary>A wrapper or interpreter: a saved pattern would grant arbitrary code.</summary>
    Arbitrary,

    /// <summary>Quotes, operators, <c>*</c> or other characters outside the safe set.</summary>
    Operators,

    /// <summary>A secret was redacted from the command.</summary>
    Secret,

    /// <summary>Empty, too long, or not Allow against a policy holding only itself.</summary>
    Generic,

    /// <summary>Market audit Q7: an out-of-root path or a whitelist miss; only "once" is offered.</summary>
    AskOnly,
}

/// <summary>LTP-072 "always" criteria and LTP-073 grant keys.</summary>
public static class AlwaysCriteria
{
    /// <summary>The stable code shown in events (<c>arbitrary</c>, <c>operators</c>, <c>secret</c>, <c>generic</c>).</summary>
    public static string? Code(AlwaysDeniedReason reason) =>
        reason == AlwaysDeniedReason.None ? null : reason.ToString().ToLowerInvariant();

    /// <summary>
    /// LTP-072 checked over the command text as the model wrote it (any quote fails the safe set).
    /// Returns <see cref="AlwaysDeniedReason.None"/> when the normalized literal may be persisted.
    /// </summary>
    public static AlwaysDeniedReason Check(string commandText, AgentRole role, bool windows)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        if (SecretRedactor.ContainsSecret(commandText))
        {
            return AlwaysDeniedReason.Secret;
        }
        var normalized = GlobPattern.NormalizeWhitespace(commandText);
        if (normalized.Length == 0 || Encoding.UTF8.GetByteCount(normalized) > CommandEvaluator.MaxCommandBytes)
        {
            return AlwaysDeniedReason.Generic;
        }
        if (!normalized.All(c => c == ' ' || char.IsAsciiLetterOrDigit(c) || "_./:=@%+,~-".Contains(c, StringComparison.Ordinal)))
        {
            return AlwaysDeniedReason.Operators;
        }
        var tokens = normalized.Split(' ');
        CommandShape.Expand(tokens, out var opaque);
        if (opaque || CommandLists.IsWrapperCommand(tokens))
        {
            return AlwaysDeniedReason.Arbitrary;
        }
        var self = new CommandPolicy([normalized]);
        return CommandEvaluator.Evaluate(tokens, self, role, windows).Verdict == Verdict.Allow
            ? AlwaysDeniedReason.None
            : AlwaysDeniedReason.Generic;
    }

    /// <summary>
    /// LTP-073 grant key: trims the ends and collapses spaces and tabs only outside quotes; text
    /// inside quotes (and after an unclosed quote) is kept byte for byte; outside quotes <c>\</c>
    /// keeps the next character.
    /// </summary>
    public static string GrantKey(string commandText)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        var sb = new StringBuilder(commandText.Length);
        char? quote = null;
        var pendingSpace = false;
        for (var i = 0; i < commandText.Length; i++)
        {
            var c = commandText[i];
            if (quote is { } q)
            {
                sb.Append(c);
                if (c == q)
                {
                    quote = null;
                }
                continue;
            }
            if (c is ' ' or '\t')
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(c);
            if (c == '\\' && i + 1 < commandText.Length)
            {
                sb.Append(commandText[++i]);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
        }
        return sb.ToString();
    }
}
