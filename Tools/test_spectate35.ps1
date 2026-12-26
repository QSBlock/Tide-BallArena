# ⑥ 验证：阵亡 → 观战视角 + 左右键切换 + 观战 HUD
#   用 test.json（8 秒开始崩塌、每 2 秒 40 块）逼玩家掉进虚空，然后轮询 Player.log 直到出现阵亡日志
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')
$plog   = (Join-Path $env:USERPROFILE 'AppData\LocalLow\DefaultCompany\Ball Arena Demo\Player.log')

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
if (Test-Path $plog) { Remove-Item $plog -Force -ErrorAction SilentlyContinue }

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') -ArgumentList '--root','.', '--config','config\spectate_test.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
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
    $gp = Get-Process -Id $cli.Id; $gp.Refresh()
    [W32]::SetForegroundWindow($gp.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 120
    [W32]::keybd_event([byte]$vk, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds $ms
    [W32]::keybd_event([byte]$vk, 0, 2, [UIntPtr]::Zero)
}

# 等对局开始 + 前置就绪
Start-Sleep -Seconds 16
$p = Get-Process -Id $cli.Id; $p.Refresh()
[W32]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
[W32]::SetForegroundWindow($p.MainWindowHandle) | Out-Null

# 轮询日志：出现「阵亡 → 观战」就继续（最多 120 s）
$dead = $false
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 900
    if (Test-Path $plog) {
        $hit = Select-String -Path $plog -Pattern '阵亡' -SimpleMatch -ErrorAction SilentlyContinue
        if ($hit) { $dead = $true; break }
    }
}
Write-Host ("阵亡日志: " + $dead)

Start-Sleep -Milliseconds 700
Grab (Join-Path $out 'shot35_spectate.png')

# 右 → 下一个
Tap 0x27 60
Start-Sleep -Milliseconds 700
Grab (Join-Path $out 'shot35_next1.png')

Tap 0x27 60
Start-Sleep -Milliseconds 700
Grab (Join-Path $out 'shot35_next2.png')

# 左 ← 上一个
Tap 0x25 60
Start-Sleep -Milliseconds 700
Grab (Join-Path $out 'shot35_prev1.png')

Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
