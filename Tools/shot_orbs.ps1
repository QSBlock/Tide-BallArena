# 经验球动画连拍：开局后连续拍 6 张，看冒出/磁吸/吸收
$ErrorActionPreference = 'Stop'
$client = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaClient')
$server = (Join-Path (Split-Path $PSScriptRoot -Parent) '发布\BallArenaServer')
$out    = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Logs')
$tag    = if ($args.Count -ge 1) { $args[0] } else { 'orbs' }
$waitS  = if ($args.Count -ge 2) { [int]$args[1] } else { 15 }

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600

$srv = Start-Process -FilePath (Join-Path $server 'bin\BallArena.Server.exe') -ArgumentList '--root','.','--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 2
$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList '--server','127.0.0.1:7777','--autoready' -WorkingDirectory $client -PassThru

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class W32O {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[W32O]::SetProcessDPIAware() | Out-Null

Start-Sleep -Seconds $waitS

# 句柄要在窗口建好之后再取：启动瞬间 MainWindowHandle 还是 0，
# 拿 0 去 GetWindowRect 会得到 (0,0,0,0)，New-Object Bitmap 直接抛 "Parameter is not valid"
$p = Get-Process -Id $cli.Id
$p.Refresh()
$hw = $p.MainWindowHandle
if ($hw -eq [IntPtr]::Zero) { throw "客户端窗口没出来" }
[W32O]::ShowWindow($hw, 9) | Out-Null
[W32O]::SetForegroundWindow($hw) | Out-Null
Start-Sleep -Milliseconds 400

$r = New-Object W32O+RECT
[W32O]::GetWindowRect($hw, [ref]$r) | Out-Null
$w = $r.Right - $r.Left; $hh = $r.Bottom - $r.Top
Write-Host "window $w x $hh"

for ($i = 1; $i -le 6; $i++) {
    $bmp = New-Object System.Drawing.Bitmap $w, $hh
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hh))
    $g.Dispose()
    $bmp.Save((Join-Path $out ("{0}_{1:D2}.png" -f $tag, $i)), [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host ("shot {0}_{1:D2}.png" -f $tag, $i)
    Start-Sleep -Milliseconds 320
}

Get-Process -Id $cli.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process -Name BallArena.Server -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
