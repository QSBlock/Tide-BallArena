# ㉒ 验证（第三版）：压缩曲线 + 超大吸取范围，几秒内连升多级
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

Copy-Item (Join-Path (Split-Path $PSScriptRoot -Parent) 'Server\config\cardtest.json') (Join-Path $server 'config\cardtest.json') -Force

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') -ArgumentList '--root','.', '--config','config\cardtest.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 2

$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList '--server','127.0.0.1:7777','--autoready' -WorkingDirectory $client -PassThru

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class W32 {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[W32]::SetProcessDPIAware() | Out-Null

function Grab([string]$path) {
    $p = Get-Process -Id $cli.Id; $p.Refresh()
    $hw = $p.MainWindowHandle
    if ($hw -eq [IntPtr]::Zero) { Write-Host 'no window'; return }
    $r = New-Object W32+RECT
    [W32]::GetWindowRect($hw, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("shot {0}" -f (Split-Path $path -Leaf))
}

function Tap([int]$vk, [int]$ms) {
    [W32]::keybd_event([byte]$vk, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds $ms
    [W32]::keybd_event([byte]$vk, 0, 2, [UIntPtr]::Zero)
}

Start-Sleep -Seconds 16
$p = Get-Process -Id $cli.Id; $p.Refresh()
$h = $p.MainWindowHandle
[W32]::ShowWindow($h, 9) | Out-Null
[W32]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 400

# 站着不动，靠 60 m 吸取范围自动吃经验
Start-Sleep -Seconds 6
Grab (Join-Path $out 'shot22c_pending.png')

Tap 0x31 60
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot22c_pick1.png')

Tap 0x31 60
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot22c_pick2.png')

Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
