# ㉒ 验证（第二版）：单机配置（无 AI、不崩塌），来回走攒经验
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

# 临时配置要拷进发布目录，服务器按 --root 找 config\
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

$proc = Get-Process -Id $cli.Id
$proc.Refresh()
$h = $proc.MainWindowHandle
[W32]::ShowWindow($h, 9) | Out-Null
[W32]::SetForegroundWindow($h) | Out-Null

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

Start-Sleep -Seconds 20          # 等自动开局
[W32]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 500

# 来回走 24 轮（每轮前 1.2 s + 后 1.2 s），吃地上的经验球
for ($i = 0; $i -lt 24; $i++) {
    Tap 0x57 1200     # W
    Tap 0x53 1200     # S
}

Grab (Join-Path $out 'shot22b_pending.png')

# 选掉一次 → 应立刻补下一批
Tap 0x31 60
Start-Sleep -Milliseconds 800
Grab (Join-Path $out 'shot22b_pick1.png')

Tap 0x31 60
Start-Sleep -Milliseconds 800
Grab (Join-Path $out 'shot22b_pick2.png')

Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
