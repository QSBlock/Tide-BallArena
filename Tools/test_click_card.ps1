# 验证：鼠标点卡片选强化（1/2/3 键盘仍然可用）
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
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[W32]::SetProcessDPIAware() | Out-Null

function Rect_([int]$pid_) {
    $p = Get-Process -Id $pid_; $p.Refresh()
    $r = New-Object W32+RECT
    [W32]::GetWindowRect($p.MainWindowHandle, [ref]$r) | Out-Null
    return $r
}

function Grab([string]$path, $r) {
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("shot {0}" -f (Split-Path $path -Leaf))
}

function ClickAt([int]$x, [int]$y) {
    [W32]::SetCursorPos($x, $y) | Out-Null
    Start-Sleep -Milliseconds 220
    [W32]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)   # LEFT DOWN
    Start-Sleep -Milliseconds 80
    [W32]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)   # LEFT UP
}

Start-Sleep -Seconds 16
$p = Get-Process -Id $cli.Id; $p.Refresh()
[W32]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
[W32]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 500

$r = Rect_ $cli.Id
Start-Sleep -Seconds 5
Grab (Join-Path $out 'shot33_before.png') $r

# 中间那张卡（截图坐标约 810,750）→ 点它
ClickAt ($r.Left + 810) ($r.Top + 750)
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot33_click_mid.png') $r

# 左边那张卡（约 470,750）
ClickAt ($r.Left + 470) ($r.Top + 750)
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot33_click_left.png') $r

# 键盘再补一次，确认两种方式共存
[W32]::keybd_event(0x33, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 60
[W32]::keybd_event(0x33, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot33_after_key3.png') $r

Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
