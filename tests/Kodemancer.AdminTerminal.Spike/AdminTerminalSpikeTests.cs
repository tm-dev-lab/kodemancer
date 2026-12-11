using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kodemancer.Hosting;

namespace Kodemancer.AdminTerminal.Spike;

/// <summary>
/// M3-01b spike (throwaway, Windows CI): launches powershell.exe non-elevated in a new console with the guidance-only
/// bootstrap, reads its console screen, proves the command the user would copy did not run, and kills it. Findings go
/// to KODEMANCER_SPIKE_OUT as JSON; the workflow prints them.
/// </summary>
public sealed class AdminTerminalSpikeTests
{
    // M3-11: the builder moved into Hosting (AdminTerminalBootstrap); this job keeps proving the app's own line on Windows.
    private static readonly string PowerShellExe =
        AdminTerminalBootstrap.PowerShellPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string Out = Environment.GetEnvironmentVariable("KODEMANCER_SPIKE_OUT") ?? Path.GetTempPath();

    // The command the app would show with Copy; it never reaches the shell from Kodemancer.
    private static string Sentinel(string marker) =>
        $"New-Item -ItemType File -Path '{marker}' -Force | Out-Null; Write-Host \"ação ✓ $(Get-Date) `\"quoted`\" it's\"";

    [Fact]
    public void Script_IsAsciiAndOnlyPrintsGuidance()
    {
        var args = AdminTerminalBootstrap.Arguments();
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(args.Split(' ')[^1]));
        Assert.StartsWith("-NoLogo -NoProfile -NoExit -EncodedCommand ", args, StringComparison.Ordinal);
        Assert.All(script, c => Assert.True(c < 128));
        Assert.Equal("& { Write-Host '" + AdminTerminalBootstrap.Guidance + "' }", script);
    }

    [Fact]
    public void Bootstrap_InNewConsole_PrintsGuidanceRunsNothingAndDiesOnKill()
    {
        const int runs = 5;
        var results = new List<object>();
        var failures = new List<string>();
        for (var i = 0; i < runs; i++)
        {
            var marker = Path.Combine(Path.GetTempPath(), $"m3-01b-guidance-{i}.marker");
            var sw = Stopwatch.StartNew();
            var p = Process.Start(new ProcessStartInfo(PowerShellExe, AdminTerminalBootstrap.Arguments()) { UseShellExecute = true })!;
            string[] screen = [];
            bool guidance = false, prompt = false, aliveAtPrompt = false, exitedAfterKill = false;
            try
            {
                // Wait for the guidance and the prompt on the console screen (the user's view), then let it sit.
                while (sw.Elapsed < TimeSpan.FromSeconds(15) && !p.HasExited && !(guidance && prompt))
                {
                    Thread.Sleep(250);
                    screen = ConsoleScreen.Read(p.Id);
                    var text = string.Concat(screen);
                    guidance = text.Contains(AdminTerminalBootstrap.Guidance[..60], StringComparison.Ordinal);
                    prompt = screen.Length > 0 && screen[^1].TrimEnd().EndsWith('>');
                }
                var readyMs = (int)sw.ElapsedMilliseconds;
                Thread.Sleep(2_000);
                aliveAtPrompt = !p.HasExited;
                screen = aliveAtPrompt ? ConsoleScreen.Read(p.Id) : screen;
                p.Kill(entireProcessTree: true);
                exitedAfterKill = p.WaitForExit(5_000);
                var markerAfter = File.Exists(marker);
                // Control: the copied command, actually run, does create the marker, so its absence means something.
                if (!markerAfter) RunNonInteractive(Sentinel(marker));
                var control = !markerAfter && File.Exists(marker);
                if (!guidance || !prompt || !aliveAtPrompt || !exitedAfterKill || markerAfter || !control)
                    failures.Add($"run {i}: guidance={guidance} prompt={prompt} alive={aliveAtPrompt} killed={exitedAfterKill} markerAfter={markerAfter} control={control}");
                results.Add(new { run = i, readyMs, guidance, prompt, aliveAtPrompt, exitedAfterKill, markerAfter, control,
                    screen = string.Join('\n', screen.Select(r => r.TrimEnd())) });
                Write("guidance.json", new { runs, passed = results.Count - failures.Count, argsLength = AdminTerminalBootstrap.Arguments().Length, results });
            }
            finally
            {
                if (!p.HasExited) p.Kill(entireProcessTree: true);
                p.Dispose();
            }
        }
        Assert.Empty(failures);
    }

    [Fact]
    public void ManualCheck_WritesScriptForTheOwner()
    {
        var script = $"""
            # M3-01b owner check: paste into a normal (non-elevated) Windows PowerShell window (not pwsh) on Windows 11.
            $exe = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
            Start-Process -FilePath $exe -Verb RunAs -ArgumentList '{AdminTerminalBootstrap.Arguments()}'
            """;
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Combine(Out, "manual-check.ps1"), script, new UTF8Encoding(true));
    }

    private static void RunNonInteractive(string text)
    {
        using var p = Process.Start(new ProcessStartInfo(PowerShellExe,
            "-NoProfile -NonInteractive -EncodedCommand " + AdminTerminalBootstrap.Encode(text)) { UseShellExecute = true })!;
        try { p.WaitForExit(30_000); }
        finally { if (!p.HasExited) p.Kill(entireProcessTree: true); }
    }

    private static void Write(string file, object value)
    {
        Directory.CreateDirectory(Out);
        File.WriteAllText(Path.Combine(Out, file), JsonSerializer.Serialize(value, Indented));
    }
}
