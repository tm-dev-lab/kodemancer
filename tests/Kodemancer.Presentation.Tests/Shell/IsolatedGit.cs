using System.ComponentModel;
using System.Diagnostics;
using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>Real git for tests: a private global config and no system config, never the machine's identity.</summary>
internal static class IsolatedGit
{
    public static bool Available()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, UseShellExecute = false });
            p!.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The current environment with a global config written in <paramref name="dir"/> (an identity or nothing), no system
    /// config and no identity variables: what <see cref="SystemProcessRunner"/> gets as its base environment.
    /// </summary>
    public static Dictionary<string, string> Environment(string dir, bool identity)
    {
        var home = Directory.CreateDirectory(Path.Combine(dir, identity ? "home-with-identity" : "home-without-identity")).FullName;
        var config = Path.Combine(home, "gitconfig");
        File.WriteAllText(config, identity
            ? "[user]\n\tname = Test\n\temail = test@example.invalid\n[init]\n\tdefaultBranch = main\n[commit]\n\tgpgsign = false\n"
            : string.Empty);
        var env = SystemProcessRunner.CurrentEnvironment();
        foreach (var name in env.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) || k == "EMAIL").ToList())
            env.Remove(name);
        env["GIT_CONFIG_GLOBAL"] = config;
        env["GIT_CONFIG_NOSYSTEM"] = "1";
        env["HOME"] = home;
        return env;
    }
}
