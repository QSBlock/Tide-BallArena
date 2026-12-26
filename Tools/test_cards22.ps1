# ㉒ 验证：连升两级时选卡次数是否保留 + 升级曲线是否递增
#   1) 开局不按任何键，等经验攒到连升 2 级以上 → 截屏看标题「还有 N 次待选」
#   2) 按 1 选掉一次 → 应立刻补上下一批（标题次数 -1）
#   3) 再按 1 选掉一次 → 次数减到 0，面板消失
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') -ArgumentList '--root','.', '--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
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
    $p = Get-Process -Id $cli.Id
    $p.Refresh()
    $h = $p.MainWindowHandle
    if ($h -eq [IntPtr]::Zero) { Write-Host 'no window'; return }
    $r = New-Object W32+RECT
    [W32]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("shot {0}" -f (Split-Path $path -Leaf))
}

# 等对局开始（自动准备 → 3 s 倒计时 → 开局）
Start-Sleep -Seconds 22
$p = Get-Process -Id $cli.Id; $p.Refresh()
$h = $p.MainWindowHandle
[W32]::ShowWindow($h, 9) | Out-Null
[W32]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 600

# 1) 站住不动，攒经验升到 2 级以上（不选卡）→ 次数应该攒起来
Start-Sleep -Seconds 16
Grab (Join-Path $out 'shot22_pending.png')

# 2) 按 1 选掉一次
[W32]::keybd_event(0x31, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 60
[W32]::keybd_event(0x31, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot22_after_pick1.png')

# 3) 再选一次
[W32]::keybd_event(0x31, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 60
[W32]::keybd_event(0x31, 0, 2, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot22_after_pick2.png')

Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
