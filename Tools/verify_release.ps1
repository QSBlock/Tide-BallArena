# Smoke test of the packaged release (ASCII only on purpose)
$ErrorActionPreference = 'Stop'
$root   = (Split-Path $PSScriptRoot -Parent)
$rel    = (Get-ChildItem -Path $root -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'BallArenaServer') } | Select-Object -First 1).FullName
Write-Host ("release dir: {0}" -f $rel)
$client = Join-Path $rel 'BallArenaClient'
$server = Join-Path $rel 'BallArenaServer'
$out    = Join-Path $root 'Logs'
$tag    = if ($args.Count -ge 1) { $args[0] } else { 'rel' }

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class W32C {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[W32C]::SetProcessDPIAware() | Out-Null

$cli = $null

function Grab([string]$name) {
    $p = Get-Process -Id $cli.Id -ErrorAction SilentlyContinue
    if ($p -eq $null) { Write-Host 'no process'; return }
    $p.Refresh()
    $hw = $p.MainWindowHandle
    if ($hw -eq [IntPtr]::Zero) { Write-Host 'no window'; return }
    $r = New-Object W32C+RECT
    [W32C]::GetWindowRect($hw, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
    $g.Dispose()
    $path = Join-Path $out ("{0}_{1}.png" -f $tag, $name)
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("shot {0}" -f (Split-Path $path -Leaf))
}

function Focus() {
    $p = Get-Process -Id $cli.Id -ErrorAction SilentlyContinue
    if ($p -eq $null) { return }
    $p.Refresh()
    [W32C]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
    [W32C]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 250
}

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') `
    -ArgumentList '--root','.','--config','config\server.json' `
    -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 8

$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') `
    -ArgumentList '--server','127.0.0.1:7777','--autoready' `
    -WorkingDirectory $client -PassThru

Start-Sleep -Seconds 28
Focus
Start-Sleep -Milliseconds 800
Grab 'match'

Get-Process -Name BallArena -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process -Id $srv.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Write-Host 'done'
