using System.Collections.Immutable;
using System.Text;
using Kodemancer.Core.Delivery.Runner;
using Microsoft.Win32;

namespace Kodemancer.Core.Tools.Commands.Windows;

/// <summary>One raw registry environment value: its text and whether it is <c>REG_EXPAND_SZ</c>.</summary>
public sealed record RegistryValue(string Text, bool Expand);

/// <summary>
/// Decision Log M1 Q2: the persistent environment as a new logon would see it. Machine
/// (HKLM <c>SYSTEM\CurrentControlSet\Control\Session Manager\Environment</c>) then user (HKCU <c>Environment</c>);
/// PATH is machine then user. M2-15 review F-02: the raw values are merged first and each <c>REG_EXPAND_SZ</c> is
/// expanded against that merged map, not against this process's (stale) environment. Null off Windows.
/// </summary>
public sealed class RegistryEnvironment : IHostEnvironmentSource
{
    private const string MachineKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public IReadOnlyDictionary<string, string>? Read()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        using var machine = Registry.LocalMachine.OpenSubKey(MachineKey);
        using var user = Registry.CurrentUser.OpenSubKey("Environment");
        return Compose(Values(machine), Values(user), Environment.GetEnvironmentVariable);
    }

    /// <summary>
    /// Pure (F-02): user values win, except PATH, which is the machine's followed by the user's. Every
    /// <c>REG_EXPAND_SZ</c> expands against these merged values, nested references included, each PATH half by its own
    /// kind. A name met again while its own value expands is the machine's value when the user's overrides it (as a new
    /// logon builds it: the user's <c>%PATH%</c> is the machine's), otherwise it stays literal, so a cycle ends. A name
    /// neither key holds comes from <paramref name="fallback"/> (the process); the
    /// <see cref="HostSetupResume.SessionVariables"/> always do (F-04). Unknown names stay literal, as Windows leaves them.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Compose(IReadOnlyDictionary<string, RegistryValue> machine,
        IReadOnlyDictionary<string, RegistryValue> user, Func<string, string?> fallback)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(fallback);
        var m = new Dictionary<string, RegistryValue>(machine, StringComparer.OrdinalIgnoreCase);
        var u = new Dictionary<string, RegistryValue>(user, StringComparer.OrdinalIgnoreCase);
        string Layer(string name, RegistryValue value, bool isUser, ImmutableHashSet<string> active)
        {
            var inside = active.Add((isUser ? "u:" : "m:") + name);
            return value.Expand ? Expand(value.Text, n => Lookup(n, inside)) : value.Text;
        }
        string? Lookup(string name, ImmutableHashSet<string> active)
        {
            if (HostSetupResume.SessionVariables.Contains(name))
                return fallback(name);
            var machineFree = m.TryGetValue(name, out var mv) && !active.Contains("m:" + name);
            if (u.TryGetValue(name, out var uv) && !active.Contains("u:" + name) && !active.Contains("m:" + name))
                return IsPath(name) && machineFree ? Join(Layer(name, mv!, false, active), Layer(name, uv, true, active)) : Layer(name, uv, true, active);
            if (machineFree)
                return Layer(name, mv!, false, active);
            return mv is null && uv is null ? fallback(name) : null;
        }
        var none = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase); // names are case-insensitive
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in m.Keys.Concat(u.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Lookup(name, none) is { } value)
                env[name] = value;
        }
        return env;
    }

    private static string Join(string machine, string user) =>
        machine.Length == 0 ? user : user.Length == 0 ? machine : machine.TrimEnd(';') + ";" + user;

    /// <summary>Replaces each <c>%NAME%</c> with <paramref name="lookup"/>'s value; a name it does not know stays literal. Pure.</summary>
    public static string Expand(string text, Func<string, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(lookup);
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var start = text.IndexOf('%', i);
            var end = start < 0 ? -1 : text.IndexOf('%', start + 1);
            if (end < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }
            sb.Append(text, i, start - i);
            var name = text[(start + 1)..end];
            if (name.Length > 0 && lookup(name) is { } value)
            {
                sb.Append(value);
                i = end + 1;
            }
            else
            {
                // Unknown: keep the first `%` and let the closing one open the next reference (`50%%X%` works).
                sb.Append('%').Append(name);
                i = end;
            }
        }
        return sb.ToString();
    }

    private static bool IsPath(string name) => string.Equals(name, "PATH", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, RegistryValue> Values(RegistryKey? key)
    {
        var values = new Dictionary<string, RegistryValue>(StringComparer.OrdinalIgnoreCase);
        if (key is null || !OperatingSystem.IsWindows())
            return values;
        foreach (var name in key.GetValueNames())
        {
            if (name.Length == 0 || key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)
                continue;
            values[name] = new RegistryValue(raw, key.GetValueKind(name) == RegistryValueKind.ExpandString);
        }
        return values;
    }
}
