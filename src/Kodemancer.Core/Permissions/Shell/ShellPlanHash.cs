using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Kodemancer.Core.Permissions.Shell;

/// <summary>
/// M1-18c: the identity of a checked <see cref="ShellPlan"/>. The gate hashes the plan it approved; the shell helper
/// re-parses the text with its own copy of the parser and runs it only when its plan hashes the same. Every field of
/// the plan goes in (text, statements, chain operators, parts, arguments, redirects, unknown fragments and their nested
/// commands), each length-prefixed so no two plans share an encoding. Records holding lists have no structural
/// equality, so the hash is the comparison. Lowercase hex SHA-256.
/// </summary>
public static class ShellPlanHash
{
    /// <summary>Bumped when the encoding changes; an app and a helper of different encodings never agree.</summary>
    public const string Version = "km-shell-plan-v2"; // M3-22a: control flow and comma lists

    public static string Compute(ShellPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var w = new Writer();
        w.Text(Version).Text(plan.Text).Count(plan.Statements.Count);
        foreach (var statement in plan.Statements)
        {
            w.Optional(statement.ControlFlow).Count(statement.Links.Count);
            foreach (var link in statement.Links)
            {
                w.Enum(link.Operator).Count(link.Pipeline.Parts.Count);
                foreach (var part in link.Pipeline.Parts)
                {
                    Part(w, part);
                }
            }
        }
        w.Count(plan.Unknowns.Count);
        foreach (var unknown in plan.Unknowns)
        {
            Extent(w, unknown.Extent);
            w.Text(unknown.Reason).Count(unknown.Nested.Count);
            foreach (var nested in unknown.Nested)
            {
                w.Count(nested.Count);
                foreach (var token in nested)
                {
                    w.Text(token);
                }
            }
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(w.ToString())));
    }

    /// <summary>Exactly 64 lowercase hex characters.</summary>
    public static bool IsWellFormed(string? hash) =>
        hash is { Length: 64 } && hash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static void Part(Writer w, ShellPart part)
    {
        w.Enum(part.Kind).Text(part.Name).Text(part.CanonicalName).Flag(part.CallOperator).Count(part.Position).Flag(part.HasUnknown);
        Extent(w, part.Extent);
        w.Count(part.Arguments.Count);
        foreach (var a in part.Arguments)
        {
            w.Text(a.Value).Text(a.Raw).Optional(a.Parameter).Optional(a.Attached).Flag(a.Quoted).Count(a.Items?.Count ?? -1);
            foreach (var item in a.Items ?? [])
            {
                w.Text(item);
            }
        }
        w.Count(part.Redirects.Count);
        foreach (var r in part.Redirects)
        {
            w.Enum(r.From).Enum(r.Kind).Optional(r.Path).Flag(r.Append).Optional(r.To?.ToString());
            Extent(w, r.Extent);
        }
    }

    private static void Extent(Writer w, ShellExtent extent) => w.Count(extent.Start).Count(extent.End).Text(extent.Text);

    private sealed class Writer
    {
        private readonly StringBuilder _sb = new();

        public Writer Text(string value)
        {
            _sb.Append('s').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
            return this;
        }

        public Writer Optional(string? value) => value is null ? Raw("n") : Text(value);

        public Writer Count(int value) => Raw("i" + value.ToString(CultureInfo.InvariantCulture) + ";");

        public Writer Flag(bool value) => Raw(value ? "t" : "f");

        public Writer Enum<T>(T value)
            where T : struct, System.Enum => Text(value.ToString());

        public override string ToString() => _sb.ToString();

        private Writer Raw(string value)
        {
            _sb.Append(value);
            return this;
        }
    }
}
