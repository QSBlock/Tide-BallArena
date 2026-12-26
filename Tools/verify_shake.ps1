# Shake verification: run a match with --shakeDebug and dump the [Shake] decisions
# ASCII only on purpose (PowerShell 5.1 reads .ps1 as ANSI without BOM)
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
$tag    = if ($args.Count -ge 1) { $args[0] } else { 'shake' }
$secs   = if ($args.Count -ge 2) { [int]$args[1] } else { 45 }

Get-Process -Name BallArena,'BallArena.Server' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800

$log = Join-Path $client 'BallArena_Data\Player.log'
if (Test-Path $log) { Remove-Item $log -Force }

$srv = Start-Process -FilePath 'dotnet' -ArgumentList 'run','--project','src\BallArena.Server','--','--root','.','--config','config\server.json' -WorkingDirectory $server -PassThru -WindowStyle Minimized
Start-Sleep -Seconds 12

# player just stands still: every slam in the log comes from an AI
$cli = Start-Process -FilePath (Join-Path $client 'BallArena.exe') -ArgumentList '--server','127.0.0.1:7777','--autoready','--shakeDebug' -WorkingDirectory $client -PassThru
Start-Sleep -Seconds $secs

Get-Process -Name BallArena -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process -Id $srv.Id -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
Get-Process -Name 'BallArena.Server','dotnet' -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -gt (Get-Date).AddMinutes(-5) } | Stop-Process -Force -ErrorAction SilentlyContinue

if (-not (Test-Path $log)) { Write-Host 'NO LOG'; exit 1 }

$lines = Select-String -Path $log -Pattern '\[Shake\]' | ForEach-Object { $_.Line }
Write-Host ("total shake events: {0}" -f $lines.Count)

$outFile = Join-Path $root ("Logs\{0}_shake.txt" -f $tag)
$lines | Set-Content -Path $outFile -Encoding UTF8
Write-Host ("dump: {0}" -f $outFile)
