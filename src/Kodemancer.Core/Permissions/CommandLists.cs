namespace Kodemancer.Core.Permissions;

/// <summary>The closed program lists of the permission layer. Names are <see cref="CommandShape.PlainName"/> forms.</summary>
public static class CommandLists
{
    /// <summary>LTP-070 WRAPPERS plus the Windows additions.</summary>
    public static readonly IReadOnlySet<string> Wrappers = new HashSet<string>(StringComparer.Ordinal)
    {
        "sh", "bash", "zsh", "dash", "ksh", "fish", "csh", "tcsh", "env", "eval", "exec", "command", "builtin",
        "xargs", "nohup", "time", "timeout", "nice", "ionice", "sudo", "doas", "su", "setsid", "stdbuf", "watch", "source",
        // Windows note (LTP-070).
        "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "msiexec", "start",
        "wsl", "forfiles", "schtasks", "invoke-expression", "iex", "start-process", "runas", "gsudo", "psexec", "psexec64",
        // M2-22: `conhost <program> ...` starts the program, so `conhost cmd /c ...` is inline shell code.
        "conhost",
    };

    /// <summary>LTP-070 INTERPRETERS plus the Windows additions; <c>python*</c>/<c>pypy*</c> by prefix.</summary>
    public static readonly IReadOnlySet<string> Interpreters = new HashSet<string>(StringComparer.Ordinal)
    {
        "perl", "ruby", "node", "nodejs", "deno", "bun", "php", "lua", "luajit", "tclsh", "awk", "gawk", "mawk", "nawk",
        "sed", "ed", "ex", "vi", "vim", "emacs", "jq", "gdb", "make", "cmake", "ninja", "cargo-script",
        "py", "npx", "msbuild",
    };

    /// <summary>LTP-058 privilege escalation programs (Unix and the Windows note).</summary>
    public static readonly IReadOnlySet<string> PrivilegePrograms = new HashSet<string>(StringComparer.Ordinal)
    {
        "sudo", "doas", "su", "pkexec", "run0", "runas", "gsudo", "psexec", "psexec64", "schtasks", "register-scheduledtask",
    };

    /// <summary>
    /// Built-in denies, always on top of the project denylist. Matched case-insensitively in every
    /// LTP-068 form; delete aliases are folded, so <c>rm</c> here also covers <c>del</c>/<c>rd</c>/<c>Remove-Item</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> BuiltInDenied =
    [
        "rm -rf /", "rm -fr /", "rm -r -f /", "rm -rf ~*", "rm -rf --no-preserve-root*", "rm -rf c:\\", "rm -rf c:/",
        "rm /s /q c:\\", "rm /s /q c:/", "rm -recurse -force c:\\", "rm -recurse c:\\",
        "mkfs*", "dd * of=/dev/*", "shutdown*", "reboot*", "halt*", "poweroff*", "format *", "diskpart*", "bcdedit*",
        "vssadmin delete*", "wmic shadowcopy delete*", "cipher /w*", "chmod -r 777 /",
        "git push --force*", "git push -f*", "git push * --force*", "git push * -f*", "reg delete hk*",
        // M2-22: a `+` refspec (`+main`, `+src:dst`) forces that ref exactly as `--force` does.
        "git push +*", "git push * +*",
    ];

    public static bool IsInterpreter(string name) =>
        Interpreters.Contains(name) || name.StartsWith("python", StringComparison.Ordinal) || name.StartsWith("pypy", StringComparison.Ordinal);

    public static bool IsWrapperOrInterpreter(string name) => Wrappers.Contains(name) || IsInterpreter(name);

    public static bool IsPrivilegeProgram(string name) => PrivilegePrograms.Contains(name);

    /// <summary>
    /// LTP-070: the subcommand is a wrapper or interpreter, never auto-allowed. Covers the lists,
    /// a leading assignment, <c>find -exec/-delete</c>, <c>dotnet run/script/fsi/&lt;dll&gt;</c>,
    /// <c>Start-Process</c>/<c>iex</c> anywhere and PowerShell <c>-EncodedCommand</c>.
    /// </summary>
    public static bool IsWrapperCommand(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0)
        {
            return true;
        }
        if (CommandShape.IsAssignment(tokens[0]))
        {
            return true;
        }
        var name = CommandShape.PlainName(tokens[0]);
        if (IsWrapperOrInterpreter(name) || IsPrivilegeProgram(name))
        {
            return true;
        }
        if (name == "find" && tokens.Skip(1).Any(t => t is "-exec" or "-execdir" or "-ok" or "-okdir" or "-delete"))
        {
            return true;
        }
        if (name == "dotnet" && tokens.Count > 1)
        {
            var sub = tokens[1].ToLowerInvariant();
            return sub is "run" or "script" or "fsi" or "exec" || sub.EndsWith(".dll", StringComparison.Ordinal);
        }
        return false;
    }
}
