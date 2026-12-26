# 美术现状截图：开局 / 战斗 / 下砸 / 崩塌
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')
$tag    = if ($args.Count -ge 1) { $args[0] } else { 'art' }

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') -ArgumentList '--root','.','--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 2

$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList '--server','127.0.0.1:7777','--autoready' -WorkingDirectory $client -PassThru

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class W32A {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[W32A]::SetProcessDPIAware() | Out-Null

function Grab([string]$name) {
    $p = Get-Process -Id $cli.Id; $p.Refresh()
    $hw = $p.MainWindowHandle
    if ($hw -eq [IntPtr]::Zero) { Write-Host 'no window'; return }
    $r = New-Object W32A+RECT
    [W32A]::GetWindowRect($hw, [ref]$r) | Out-Null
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
    $p = Get-Process -Id $cli.Id; $p.Refresh()
    [W32A]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
    [W32A]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 250
}

function Hold([int]$vk, [int]$ms) {
    Focus
    [W32A]::keybd_event([byte]$vk, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds $ms
    [W32A]::keybd_event([byte]$vk, 0, 2, [UIntPtr]::Zero)
}

# 等进入对局（开局倒计时 3 s + 地图下发）
Start-Sleep -Seconds 16
Focus
Start-Sleep -Milliseconds 800
Grab '01_start'

# 往前走一点，看地形
Hold 0x57 900
Grab '02_move'

# 跳 + 空中下砸
Hold 0x20 120
Start-Sleep -Milliseconds 260
Focus
[W32A]::keybd_event(0x20, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 90
[W32A]::keybd_event(0x20, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 500
Grab '03_slam'

Start-Sleep -Seconds 2
Grab '04_after'

Write-Host 'done'
