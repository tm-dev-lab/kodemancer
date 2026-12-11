# M3-16: the accessibility passes. For each pass, Windows is put in a state (a high-contrast theme, a larger text size,
# animations on or off), a few representative scenes run again with KODEMANCER_PASS set (Scenes.Walkthrough.cs: each
# scene first checks, from the app's report, that the app really sees that state), and Windows is put back, pass or fail.
# Writes a11y-passes.json (each pass: entered, exit code) into the report folder. Exits 1 when a pass failed.
param(
  [Parameter(Mandatory)][string]$OutDir,
  [string[]]$Passes = @('text-150', 'text-200', 'motion-reduced', 'motion-full', 'hc') # hc last: a theme slow to switch off cannot touch the others
)

$ErrorActionPreference = 'Stop'
# Review F-05: this changes Windows settings for the signed-in user; it runs only on a CI runner, never on a person's PC.
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'a11y-passes.ps1 changes Windows accessibility settings and runs only in GitHub Actions' }

# Review F-04: the wide (Unicode) entry point and struct, so the scheme name is read and written as UTF-16.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class A11ySettings
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct HIGHCONTRAST { public uint cbSize; public uint dwFlags; public IntPtr lpszDefaultScheme; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint uiParam, ref HIGHCONTRAST pvParam, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint uiParam, IntPtr pvParam, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint uiParam, ref int pvParam, uint winIni);

    const uint SpiGetHighContrast = 0x0042, SpiSetHighContrast = 0x0043;
    const uint GetClientAreaAnimation = 0x1042, SetClientAreaAnimation = 0x1043;
    const uint HighContrastOn = 1, UpdateAndBroadcast = 3;

    public static bool HighContrast()
    {
        var hc = new HIGHCONTRAST(); hc.cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRAST));
        return SystemParametersInfo(SpiGetHighContrast, hc.cbSize, ref hc, 0) && (hc.dwFlags & HighContrastOn) != 0;
    }

    /// <summary>The scheme Windows has now (copied: the string belongs to the system, so it is never freed here).</summary>
    public static string Scheme()
    {
        var hc = new HIGHCONTRAST(); hc.cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRAST));
        if (!SystemParametersInfo(SpiGetHighContrast, hc.cbSize, ref hc, 0) || hc.lpszDefaultScheme == IntPtr.Zero)
            return null;
        return Marshal.PtrToStringUni(hc.lpszDefaultScheme);
    }

    /// <summary>All of Windows' high-contrast flags now (on, hot key, ...), to write back exactly.</summary>
    public static uint Flags()
    {
        var hc = new HIGHCONTRAST(); hc.cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRAST));
        return SystemParametersInfo(SpiGetHighContrast, hc.cbSize, ref hc, 0) ? hc.dwFlags : 0;
    }

    public static bool SetHighContrast(uint flags, string scheme)
    {
        var hc = new HIGHCONTRAST(); hc.cbSize = (uint)Marshal.SizeOf(typeof(HIGHCONTRAST));
        hc.dwFlags = flags;
        hc.lpszDefaultScheme = string.IsNullOrEmpty(scheme) ? IntPtr.Zero : Marshal.StringToHGlobalUni(scheme);
        try { return SystemParametersInfo(SpiSetHighContrast, hc.cbSize, ref hc, UpdateAndBroadcast); }
        finally { if (hc.lpszDefaultScheme != IntPtr.Zero) Marshal.FreeHGlobal(hc.lpszDefaultScheme); }
    }

    public static bool Animations()
    {
        var on = 0;
        return SystemParametersInfo(GetClientAreaAnimation, 0, ref on, 0) && on != 0;
    }

    public static bool SetAnimations(bool on) =>
        SystemParametersInfo(SetClientAreaAnimation, 0, new IntPtr(on ? 1 : 0), UpdateAndBroadcast);
}
'@

$accessibility = 'HKCU:\Software\Microsoft\Accessibility'
function Get-TextScale {
  $value = (Get-ItemProperty -Path $accessibility -Name TextScaleFactor -ErrorAction SilentlyContinue).TextScaleFactor
  if ($value) { [int]$value } else { 100 }
}
function Set-TextScale([int]$percent) {
  if (-not (Test-Path $accessibility)) { New-Item -Path $accessibility -Force | Out-Null }
  Set-ItemProperty -Path $accessibility -Name TextScaleFactor -Value $percent -Type DWord
}

# Representative scenes, one per screen; a pass runs their dark 1440 x 900 variant only.
$scenes = 'Start_FirstRun', 'Board_Live', 'Conversation_Plan', 'NeedsYou_CommandUnderTheLane', 'Review_Delivered',
  'Settings_Main', 'HostSetup_Page', 'Finish_Delivered'
$filter = ($scenes | ForEach-Object { "FullyQualifiedName=Kodemancer.App.UiTests.Scenes.$_" }) -join '|'

$original = [ordered]@{ highContrast = [A11ySettings]::HighContrast(); flags = [A11ySettings]::Flags(); scheme = [A11ySettings]::Scheme(); animations = [A11ySettings]::Animations(); textScale = Get-TextScale }
$results = [ordered]@{ original = $original; passes = @() }
$failed = $false
$restoreFailed = $false
foreach ($pass in $Passes) {
  $entered = $false
  $code = -1
  $passStart = Get-Date
  $before = @(Get-Process Kodemancer.App -ErrorAction SilentlyContinue | ForEach-Object Id)
  try {
    switch -Regex ($pass) {
      '^hc$' { $entered = [A11ySettings]::SetHighContrast(([A11ySettings]::Flags() -bor 1), 'High Contrast Black') }
      '^text-(\d+)$' { Set-TextScale ([int]$Matches[1]); $entered = $true }
      '^motion-reduced$' { $entered = [A11ySettings]::SetAnimations($false) }
      '^motion-full$' { $entered = [A11ySettings]::SetAnimations($true) }
      default { throw "unknown pass $pass" }
    }
    Start-Sleep -Seconds 3 # let the setting reach the shell and the settings service
    $tmp = Join-Path $env:RUNNER_TEMP "kodemancer-test-$pass"
    $resultsDir = Join-Path $env:RUNNER_TEMP "kodemancer-testresults-$pass"
    New-Item -ItemType Directory -Force $tmp, $resultsDir | Out-Null
    $env:TEMP = $tmp; $env:TMP = $tmp; $env:KODEMANCER_PASS = $pass
    Write-Host "===== pass $pass (entered: $entered; high contrast $([A11ySettings]::HighContrast()), animations $([A11ySettings]::Animations()), text $(Get-TextScale)%) ====="
    dotnet test Kodemancer.Windows.slnx -c Release -p:Platform=x64 --no-build --filter $filter --logger "console;verbosity=normal" --blame-hang-timeout 5m --blame-hang-dump-type none --results-directory "$resultsDir" 2>&1 | Tee-Object -FilePath "out/logs/test-$pass.txt"
    $code = $LASTEXITCODE
    Remove-Item -Recurse -Force $tmp, $resultsDir -ErrorAction SilentlyContinue
  } finally {
    # Review F-05: each step on its own, so one that fails never skips the others; a failed restore fails the run.
    Remove-Item Env:\KODEMANCER_PASS -ErrorAction SilentlyContinue
    $restores = [ordered]@{
      'high contrast' = { if (-not [A11ySettings]::SetHighContrast([uint32]$original.flags, $original.scheme)) { throw 'SystemParametersInfo refused' } }
      'animations' = { if (-not [A11ySettings]::SetAnimations($original.animations)) { throw 'SystemParametersInfo refused' } }
      'text size' = { Set-TextScale $original.textScale }
      'app windows' = {
        # Only the app processes this pass started (the scenes dispose theirs; this is for one a crash left behind).
        Get-Process Kodemancer.App -ErrorAction SilentlyContinue |
          Where-Object { $before -notcontains $_.Id -and $_.StartTime -ge $passStart } | Stop-Process -Force
      }
    }
    foreach ($step in $restores.GetEnumerator()) {
      try { & $step.Value } catch { Write-Warning "restoring $($step.Key) after pass ${pass}: $_"; $restoreFailed = $true }
    }
  }
  # A filter that matched nothing, or scenes that all returned early, would pass with no evidence: count the captures.
  $captures = @(Get-ChildItem $env:KODEMANCER_SCREENS -File -Filter "*-$pass.png" -ErrorAction SilentlyContinue).Count
  if ($code -ne 0 -or $captures -lt $scenes.Count) { $failed = $true }
  $results.passes += [ordered]@{ pass = $pass; entered = $entered; exitCode = $code; captures = $captures; expected = $scenes.Count }
}
$results.restoreFailed = $restoreFailed
$results | ConvertTo-Json -Depth 4 | Tee-Object -FilePath (Join-Path $OutDir 'a11y-passes.json')
if ($failed -or $restoreFailed) { exit 1 }
