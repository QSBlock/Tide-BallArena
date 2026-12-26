param([string]$tag = "pk1", [string]$pack = "clay-pack", [int]$waitLoad = 14)

# Verify a resource pack: start client -> auto connect -> load the pack -> match -> screenshots
# Usage: powershell -ExecutionPolicy Bypass -File Tools\verify_pack.ps1 pk1 clay-pack
# NOTE: this script only starts the client. The server must already be running:
#   dotnet run --project src\BallArena.Server -- --root . --config config\server.json
# Keep this file ASCII-only: PowerShell 5.1 reads it as ANSI, which mangles non-ASCII text.

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public class WinShot {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

  // NOTE: keep this C# block ASCII-only. PowerShell 5.1 reads the .ps1 as ANSI,
  // so non-ASCII comments get mangled and can swallow the next line.
  public static string Capture(IntPtr hwnd, string path) {
    RECT r; GetWindowRect(hwnd, out r);
    int w = r.R - r.L, h = r.B - r.T;
    if (w <= 0 || h <= 0) return "bad-rect";
    using (var bmp = new Bitmap(w, h))
    using (var g = Graphics.FromImage(bmp)) {
      // PrintWindow grabs the window's own content, so another window in front
      // does not end up in the shot (CopyFromScreen captures the screen region).
      IntPtr hdc = g.GetHdc();
      bool ok = PrintWindow(hwnd, hdc, 2);   // 2 = PW_RENDERFULLCONTENT
      g.ReleaseHdc(hdc);
      if (!ok) g.CopyFromScreen(r.L, r.T, 0, 0, new Size(w, h));
      bmp.Save(path, ImageFormat.Png);
      return string.Format("{0}x{1} printWindow={2}", w, h, ok);
    }
  }
}
"@
[WinShot]::SetProcessDPIAware() | Out-Null

$root   = (Split-Path $PSScriptRoot -Parent)
$exe    = Join-Path $root "Build\BallArena.exe"
$logDir = Join-Path $root "Logs"

function Shot($name) {
    $p = Get-Process BallArena -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $p -or $p.MainWindowHandle -eq [IntPtr]::Zero) { Write-Host "no window for $name"; return }
    $path = Join-Path $logDir ("{0}_{1}.png" -f $tag, $name)
    $info = [WinShot]::Capture($p.MainWindowHandle, $path)
    Write-Host ("shot {0}  {1}" -f $path, $info)
}

Get-Process BallArena -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600

$proc = Start-Process -FilePath $exe -PassThru `
    -ArgumentList @('--server', '127.0.0.1:7777', '--autoready', '--pack', $pack)
Write-Host ("client pid={0} pack={1}" -f $proc.Id, $pack)

Start-Sleep -Seconds $waitLoad
Shot "load"
Start-Sleep -Seconds 9
Shot "match1"
Start-Sleep -Seconds 7
Shot "match2"
Start-Sleep -Seconds 7
Shot "match3"

Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Write-Host "done"
