# FX verification: burst-capture the slam impact (ASCII only on purpose)
# Usage: powershell -ExecutionPolicy Bypass -File Tools\verify_fx.ps1 fx1 [pack-name]
param([string]$tag = "fx", [string]$pack = "")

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

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

Add-Type -AssemblyName System.Drawing
# NOTE: keep this C# block ASCII-only. PowerShell 5.1 reads the .ps1 as ANSI,
# so non-ASCII comments get mangled and can swallow the next line.
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public class W32D {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
    public struct RECT { public int Left, Top, Right, Bottom; }

    // PrintWindow grabs the window's own content, so another window in front
    // does not end up in the shot (CopyFromScreen captures the screen region).
    public static string Capture(IntPtr hwnd, string path) {
        RECT r; GetWindowRect(hwnd, out r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return "bad-rect";
        using (var bmp = new Bitmap(w, h))
        using (var g = Graphics.FromImage(bmp)) {
            IntPtr hdc = g.GetHdc();
            bool ok = PrintWindow(hwnd, hdc, 2);   // 2 = PW_RENDERFULLCONTENT
            g.ReleaseHdc(hdc);
            if (!ok) g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(w, h));
            bmp.Save(path, ImageFormat.Png);
            return string.Format("{0}x{1} printWindow={2}", w, h, ok);
        }
    }
}
'@
[W32D]::SetProcessDPIAware() | Out-Null

$cli = $null

function Grab([string]$name) {
    $p = Get-Process -Id $cli.Id -ErrorAction SilentlyContinue
    if ($p -eq $null) { Write-Host 'no process'; return }
    $p.Refresh()
    $hw = $p.MainWindowHandle
    if ($hw -eq [IntPtr]::Zero) { Write-Host 'no window'; return }
    $path = Join-Path $out ("{0}_{1}.png" -f $tag, $name)
    $info = [W32D]::Capture($hw, $path)
    Write-Host ("shot {0}  {1}" -f (Split-Path $path -Leaf), $info)
}

function Focus() {
    $p = Get-Process -Id $cli.Id -ErrorAction SilentlyContinue
    if ($p -eq $null) { return }
    $p.Refresh()
    [W32D]::ShowWindow($p.MainWindowHandle, 9) | Out-Null
    [W32D]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 200
}

function Hold([int]$vk, [int]$ms) {
    Focus
    [W32D]::keybd_event([byte]$vk, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds $ms
    [W32D]::keybd_event([byte]$vk, 0, 2, [UIntPtr]::Zero)
}

$srv = Start-Process -FilePath 'dotnet' -ArgumentList 'run','--project','src\BallArena.Server','--','--root','.','--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 12

$cliArgs = @('--server','127.0.0.1:7777','--autoready')
if ($pack) { $cliArgs += @('--pack', $pack) }
$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList $cliArgs -WorkingDirectory $client -PassThru
Start-Sleep -Seconds 26
Focus

# jump, then slam in the air. Keep the gap short: hover lasts ~0.5 s, and a
# second press after the ball has already landed does nothing.
Hold 0x20 60
Start-Sleep -Milliseconds 110
[W32D]::keybd_event(0x20, 0, 0, [UIntPtr]::Zero)
Start-Sleep -Milliseconds 60
[W32D]::keybd_event(0x20, 0, 2, [UIntPtr]::Zero)

# burst capture: the FX only lives ~0.6 s. Grab fast, then keep going for a
# few seconds because nearby AI slams give a second sample for free.
Grab 'slam_a'
Grab 'slam_b'
Grab 'slam_c'
Start-Sleep -Milliseconds 350
Grab 'slam_d'
Start-Sleep -Milliseconds 800
Grab 'slam_e'
Start-Sleep -Milliseconds 1500
Grab 'slam_f'
Start-Sleep -Milliseconds 1500
Grab 'slam_g'
Start-Sleep -Milliseconds 1500
Grab 'slam_h'

Get-Process -Name BallArena -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process -Id $srv.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Get-Process -Name 'BallArena.Server','dotnet' -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -gt (Get-Date).AddMinutes(-5) } | Stop-Process -Force -ErrorAction SilentlyContinue
Write-Host 'done'
