namespace Kodemancer.Core.Permissions.Shell;

/// <summary>A bound value: the parameter and its constant value.</summary>
public sealed record BoundValue(CmdletParameter Parameter, string Value)
{
    /// <summary>M3-22a: the value is a comma list (<see cref="ShellArgument.Items"/>), several values in one.</summary>
    public bool FromList { get; init; }
}

/// <summary>Result of <see cref="CmdletBinder.Bind"/>. <see cref="Error"/> is set when some argument could not be bound.</summary>
public sealed record CmdletBinding(IReadOnlyList<BoundValue> Values, string? Error)
{
    /// <summary>The bound switches (by canonical parameter name).</summary>
    public IReadOnlySet<string> Switches { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<BoundValue> Paths => Values.Where(v => v.Parameter.Path != PathUse.None);

    public string? ValueOf(string parameter) =>
        Values.FirstOrDefault(v => v.Parameter.Name.Equals(parameter, StringComparison.OrdinalIgnoreCase))?.Value;
}

/// <summary>
/// Binds the constant arguments of a cmdlet part to its parameter table the way PowerShell does for the cases the
/// gate understands: exact names and aliases, unambiguous prefixes, <c>-Name value</c> and <c>-Name:value</c>,
/// positional values in order, a remaining-arguments parameter, and <c>--</c> ending parameters. Anything else
/// (unknown or ambiguous name, missing value, extra positional) is an error: the part is then not allow-eligible
/// and its path candidates are every value, fail-closed (M1-18b).
/// </summary>
public static class CmdletBinder
{
    public static CmdletBinding Bind(CmdletSpec spec, IReadOnlyList<ShellArgument> arguments)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(arguments);
        var values = new List<BoundValue>();
        var switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positional = 0;
        var endOfParameters = false;
        string? error = null;
        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (arg.Parameter is { } name && !endOfParameters)
            {
                if (name == "-")
                {
                    endOfParameters = true;
                    continue;
                }
                var resolved = Resolve(spec, name, out var why);
                if (resolved is null)
                {
                    error ??= $"`-{name}` is not a parameter of {spec.Name} ({why})";
                    continue;
                }
                if (resolved.Switch)
                {
                    if (arg.Attached is not null)
                    {
                        error ??= $"switch `-{resolved.Name}` of {spec.Name} takes no value";
                        continue;
                    }
                    switches.Add(resolved.Name);
                    bound.Add(resolved.Name);
                    continue;
                }
                var value = arg.Attached;
                var fromList = arg.IsList;
                if (value is null)
                {
                    if (i + 1 >= arguments.Count || arguments[i + 1].IsParameter)
                    {
                        error ??= $"`-{resolved.Name}` of {spec.Name} needs a value";
                        continue;
                    }
                    fromList = arguments[i + 1].IsList;
                    value = arguments[++i].Value;
                }
                values.Add(new(resolved, value) { FromList = fromList });
                bound.Add(resolved.Name);
                continue;
            }
            // A positional value (a parameter-looking token after `--` is a value too).
            while (positional < spec.Positional.Count && bound.Contains(spec.Positional[positional]))
            {
                positional++;
            }
            CmdletParameter? target = null;
            if (positional < spec.Positional.Count)
            {
                target = Lookup(spec, spec.Positional[positional++]);
            }
            else if (spec.Remaining is { } remaining)
            {
                target = Lookup(spec, remaining);
            }
            if (target is null)
            {
                error ??= $"{spec.Name} takes no more positional arguments (`{arg.Raw}`)";
                continue;
            }
            values.Add(new(target, arg.Value) { FromList = arg.IsList });
            bound.Add(target.Name);
        }
        return new(values, error) { Switches = switches };
    }

    /// <summary>Exact name or alias first, then an unambiguous prefix (PowerShell parameter binding).</summary>
    private static CmdletParameter? Resolve(CmdletSpec spec, string name, out string why)
    {
        var all = spec.Parameters.Concat(CmdletTable.Common).ToList();
        var exact = all.FirstOrDefault(p => Names(p).Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)));
        if (exact is not null)
        {
            why = string.Empty;
            return exact;
        }
        var prefixed = all.Where(p => Names(p).Any(n => n.StartsWith(name, StringComparison.OrdinalIgnoreCase))).Distinct().ToList();
        if (prefixed.Count == 1)
        {
            why = string.Empty;
            return prefixed[0];
        }
        why = prefixed.Count == 0
            ? "unknown name"
            : "ambiguous: " + string.Join(", ", prefixed.Select(p => "-" + p.Name));
        return null;
    }

    private static CmdletParameter? Lookup(CmdletSpec spec, string name) =>
        spec.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Names(CmdletParameter p) => p.Aliases.Prepend(p.Name);
}
