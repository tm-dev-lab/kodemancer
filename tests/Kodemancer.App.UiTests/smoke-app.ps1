# M3-17: smoke launch of the PUBLISHED app (package.yml). Windows PowerShell 5.1 (powershell.exe), which ships the
# UIAutomation client. Starts the exe on an empty data folder (a real user's data is never touched), waits for the
# window named "Kodemancer", checks that UI Automation finds the shell (an element named "Board", as the UI tests
# do), closes the window and requires a clean exit. Exits non-zero with a message otherwise. No keys, no network.
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$DataDir,
    [int]$LaunchSeconds = 60,
    [int]$ExitSeconds = 30
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
# The data folder starts empty: whatever a previous run left is removed first.
if (Test-Path $DataDir) { Remove-Item -Recurse -Force $DataDir }
New-Item -ItemType Directory -Force $DataDir | Out-Null
if (-not (Test-Path $Exe)) { throw "app not found: $Exe" }

$p = Start-Process -FilePath $Exe -ArgumentList @('--data-dir', "`"$DataDir`"") -PassThru
# Windows PowerShell 5.1: reading Handle now keeps the process handle, so ExitCode is not null after exit.
$null = $p.Handle
try {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $byPid = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty), $p.Id
    $byName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'Kodemancer'
    $window = $null
    $deadline = (Get-Date).AddSeconds($LaunchSeconds)
    while (-not $window -and (Get-Date) -lt $deadline) {
        if ($p.HasExited) { throw "the app exited before its window appeared (exit code $($p.ExitCode)); $(if (Test-Path "$DataDir\crash.txt") { Get-Content "$DataDir\crash.txt" -Raw } else { 'no crash.txt' })" }
        $window = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.AndCondition $byPid, $byName))
        if (-not $window) { Start-Sleep -Milliseconds 250 }
    }
    if (-not $window) { throw "no window named 'Kodemancer' within $LaunchSeconds s" }
    Write-Host "window found: '$($window.Current.Name)'"

    $board = $null
    $boardName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), 'Board'
    $deadline = (Get-Date).AddSeconds(30)
    while (-not $board -and (Get-Date) -lt $deadline) {
        $board = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $boardName)
        if (-not $board) { Start-Sleep -Milliseconds 250 }
    }
    if (-not $board) { throw "UI Automation did not find the shell (no element named 'Board') within 30 s" }
    Write-Host "shell found: element 'Board' ($($board.Current.ControlType.ProgrammaticName))"

    # Close like a person does: the window's close, not a kill.
    $pattern = $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $pattern.Close()
    if (-not $p.WaitForExit($ExitSeconds * 1000)) { throw "the app did not exit within $ExitSeconds s of closing its window" }
    if ($p.ExitCode -ne 0) { throw "the app exited with code $($p.ExitCode), expected 0" }
    Write-Host 'closed cleanly, exit code 0'
}
finally {
    if (-not $p.HasExited) { $p.Kill() }
}
