using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// LTP-053: splits a command into tokens without any shell grammar. Whitespace separates tokens;
/// single and double quotes group text and are removed; there are no escapes, so <c>\</c>,
/// <c>$</c>, <c>;</c>, <c>|</c>, <c>&amp;</c>, <c>&gt;</c> and friends are ordinary characters.
/// An unclosed quote and an empty command are errors.
/// </summary>
public static class CommandTokenizer
{
    public static Result<IReadOnlyList<string>, string> Tokenize(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return Fail("the command is empty");
        }
        if (command.Contains('\0', StringComparison.Ordinal))
        {
            return Fail("the command contains a NUL character");
        }
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inToken = false;
        char? quote = null;
        foreach (var c in command)
        {
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
                else
                {
                    current.Append(c);
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                // A quoted part joins the token it touches: a"b c"d is one token `ab cd`; "" is an empty token.
                quote = c;
                inToken = true;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
                continue;
            }
            current.Append(c);
            inToken = true;
        }
        if (quote is { } open)
        {
            return Fail($"unclosed {(open == '"' ? "double" : "single")} quote in the command");
        }
        if (inToken)
        {
            tokens.Add(current.ToString());
        }
        return tokens.Count == 0 ? Fail("the command is empty") : Result.Ok<IReadOnlyList<string>, string>(tokens);
    }

    private static Result<IReadOnlyList<string>, string> Fail(string message) =>
        Result.Fail<IReadOnlyList<string>, string>(message);
}
