# M3-01 spike: report the runner's display mode, list the modes the driver offers, and try to raise it so a
# 1440 x 900 window fits. Writes display-mode.json into the report folder. Never fails the job by itself.
param([Parameter(Mandatory)][string]$OutDir)

$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public static class SpikeDisplay
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra;
        public int dmFields; public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation;
        public int dmDisplayFixedOutput; public short dmColor; public short dmDuplex; public short dmYResolution;
        public short dmTTOption; public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight;
        public int dmDisplayFlags; public int dmDisplayFrequency; public int dmICMMethod; public int dmICMIntent;
        public int dmMediaType; public int dmDitherType; public int dmReserved1; public int dmReserved2;
        public int dmPanningWidth; public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    static extern int ChangeDisplaySettings(ref DEVMODE devMode, int flags);

    const int CurrentSettings = -1;
    const int DmPelsWidth = 0x80000, DmPelsHeight = 0x100000;

    static DEVMODE Empty() { var m = new DEVMODE(); m.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)); return m; }

    public static string Current()
    {
        var m = Empty();
        return EnumDisplaySettings(null, CurrentSettings, ref m)
            ? m.dmPelsWidth + "x" + m.dmPelsHeight + " " + m.dmBitsPerPel + "bpp " + m.dmDisplayFrequency + "Hz"
            : "unknown";
    }

    public static string[] Modes()
    {
        var seen = new SortedSet<string>();
        var m = Empty();
        for (var i = 0; EnumDisplaySettings(null, i, ref m) && i < 2000; i++) seen.Add(m.dmPelsWidth + "x" + m.dmPelsHeight);
        var all = new string[seen.Count];
        seen.CopyTo(all);
        return all;
    }

    // 0 = DISP_CHANGE_SUCCESSFUL; flags 2 = CDS_TEST, 0 = change now for this session.
    public static int Change(int width, int height, int flags)
    {
        var m = Empty();
        if (!EnumDisplaySettings(null, CurrentSettings, ref m)) return -100;
        m.dmPelsWidth = width; m.dmPelsHeight = height; m.dmFields = DmPelsWidth | DmPelsHeight;
        return ChangeDisplaySettings(ref m, flags);
    }
}
'@

$result = [ordered]@{ before = [SpikeDisplay]::Current(); modes = [SpikeDisplay]::Modes(); attempts = @() }
foreach ($size in @(@(1920, 1080), @(1680, 1050), @(1600, 900), @(1440, 900))) {
    $test = [SpikeDisplay]::Change($size[0], $size[1], 2)
    $applied = if ($test -eq 0) { [SpikeDisplay]::Change($size[0], $size[1], 0) } else { $null }
    $result.attempts += [ordered]@{ size = "$($size[0])x$($size[1])"; test = $test; applied = $applied }
    if ($applied -eq 0) { break }
}
$result.after = [SpikeDisplay]::Current()

New-Item -ItemType Directory -Force $OutDir | Out-Null
$json = $result | ConvertTo-Json -Depth 4
$json | Set-Content -Encoding utf8 (Join-Path $OutDir 'display-mode.json')
Write-Host $json
