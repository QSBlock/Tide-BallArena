# ⑥ 终验：阵亡 → 观战（相机 + 观战条 + 经验条换成被观战者）→ 右切换 → ESC → Q 退出对局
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

function TapExt([int]$vk, [int]$ms) {
    $gp = Get-Process -Id $cli.Id; $gp.Refresh()
    [W32]::SetForegroundWindow($gp.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 120
    [W32]::keybd_event([byte]$vk, 0, 1, [UIntPtr]::Zero)   # EXTENDEDKEY：方向键是扩展键，不加这个会被当成小键盘
    Start-Sleep -Milliseconds $ms
    [W32]::keybd_event([byte]$vk, 0, 3, [UIntPtr]::Zero)   # EXTENDEDKEY | KEYUP
}
Start-Sleep -Seconds 16
$p = Get-Process -Id $cli.Id; $p.Refresh()
[W32]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
[W32]::SetForegroundWindow($p.MainWindowHandle) | Out-Null

$dead = $false
for ($i = 0; $i -lt 70; $i++) {
    Start-Sleep -Milliseconds 900
    if (Test-Path $plog) {
        if (Select-String -Path $plog -Pattern '阵亡' -SimpleMatch -ErrorAction SilentlyContinue) { $dead = $true; break }
    }
}
Write-Host ("阵亡日志: " + $dead)

Start-Sleep -Milliseconds 2600      # 等居中提示自动消失，画面只剩观战条
Grab (Join-Path $out 'shot35b_spectate.png')

TapExt 0x27 60                          # →
Start-Sleep -Milliseconds 800
Grab (Join-Path $out 'shot35b_next.png')

TapExt 0x27 60                          # →
Start-Sleep -Milliseconds 800
Grab (Join-Path $out 'shot35b_next2.png')

Tap 0x1B 60                          # ESC → 暂停菜单
Start-Sleep -Milliseconds 700
Grab (Join-Path $out 'shot35b_pause.png')

Tap 0x51 60                          # Q → 退出对局（回标题页）
Start-Sleep -Milliseconds 1400
Grab (Join-Path $out 'shot35b_title.png')

Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
