# UI / FX verification: main menu shot + in-match shots (ASCII only on purpose)
$ErrorActionPreference = 'Stop'
$root   = (Split-Path $PSScriptRoot -Parent)
$pub    = Join-Path $root ([char]0x53D1 + [char]0x5E03 + '\BallArenaClient')
$srcNew = (Get-ChildItem (Join-Path $root 'Assets\Scripts') -Recurse -Filter *.cs | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime
$client = $null
foreach ($c in @((Join-Path $root 'Build'), $pub)) {
    $dll = Join-Path $c 'BallArena_Data\Managed\Assembly-CSharp.dll'
    if ((Test-Path $dll) -and ((Get-Item $dll).LastWriteTime -ge $srcNew)) { $client = $c; break }
}
if (-not $client) { throw 'no client build newer than Assets\Scripts - run Unity ClientBuildMenu.BuildClient first' }
Write-Host ("[client] " + $client)
$server = Join-Path $root 'Server'
$out    = Join-Path $root 'Logs'
$tag    = if ($args.Count -ge 1) { $args[0] } else { 'ui' }

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class W32B {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[W32B]::SetProcessDPIAware() | Out-Null

$cli = $null

function Grab([string]$name) {
    $p = Get-Process -Id $cli.Id -ErrorAction SilentlyContinue
    if ($p -eq $null) { Write-Host 'no process'; return }
    $p.Refresh()
    $hw = $p.MainWindowHandle
    if ($hw -eq [IntPtr]::Zero) { Write-Host 'no window'; return }
    $r = New-Object W32B+RECT
    [W32B]::GetWindowRect($hw, [ref]$r) | Out-Null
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
    [W32B]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
    [W32B]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 250
}

function Hold([int]$vk, [int]$ms) {
    Focus
    [W32B]::keybd_event([byte]$vk, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds $ms
    [W32B]::keybd_event([byte]$vk, 0, 2, [UIntPtr]::Zero)
}

# ---------------------------------------------------------------- 1) main menu
$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -WorkingDirectory $client -PassThru
Start-Sleep -Seconds 9
Focus
Start-Sleep -Milliseconds 600
Grab 'menu'

Get-Process -Id $cli.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

# ---------------------------------------------------------------- 2) match
$srv = Start-Process -FilePath 'dotnet' -ArgumentList 'run','--project','src\BallArena.Server','--','--root','.','--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 12

$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList '--server','127.0.0.1:7777','--autoready' -WorkingDirectory $client -PassThru

Start-Sleep -Seconds 26
Focus
Start-Sleep -Milliseconds 800
Grab 'match_start'

Hold 0x57 900
Grab 'match_move'

# jump + slam
Hold 0x20 120
Start-Sleep -Milliseconds 260
Focus
[W32B]::keybd_event(0x20, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 90
[W32B]::keybd_event(0x20, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 450
Grab 'match_slam'

Start-Sleep -Seconds 3
Grab 'match_after'

Get-Process -Name BallArena -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process -Id $srv.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Get-Process -Name 'BallArena.Server','dotnet' -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -gt (Get-Date).AddMinutes(-5) } | Stop-Process -Force -ErrorAction SilentlyContinue
Write-Host 'done'
