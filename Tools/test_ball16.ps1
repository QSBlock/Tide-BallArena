# ⑯ 验证：球滚动 / 球面贴图 / 拖尾（自动化截图）
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') -ArgumentList '--root','.', '--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 2

$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList '--server','127.0.0.1:7777','--autoready' -WorkingDirectory $client -PassThru
Start-Sleep -Seconds 20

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

$h = $cli.MainWindowHandle
if ($h -eq [IntPtr]::Zero) { $h = (Get-Process -Id $cli.Id).MainWindowHandle }
[W32]::ShowWindow($h, 9) | Out-Null      # SW_RESTORE
[W32]::SetForegroundWindow($h) | Out-Null
Start-Sleep -Milliseconds 800

function Grab([string]$path) {
    $r = New-Object W32+RECT
    [W32]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("shot {0}  {1}x{2}" -f (Split-Path $path -Leaf), $w, $hh)
}

# 静止一张
Grab (Join-Path $out 'shot16_still.png')

# 按住 W 前进，中途连拍两张（球在动 → 拖尾 + 滚动）
[W32]::keybd_event(0x57, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 900
Grab (Join-Path $out 'shot16_move1.png')
Start-Sleep -Milliseconds 260
Grab (Join-Path $out 'shot16_move2.png')
Start-Sleep -Milliseconds 700
Grab (Join-Path $out 'shot16_move3.png')
[W32]::keybd_event(0x57, 0, 2, [UIntPtr]::Zero)

Start-Sleep -Milliseconds 600
Grab (Join-Path $out 'shot16_after.png')

# 收尾
Start-Sleep -Seconds 1
Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
