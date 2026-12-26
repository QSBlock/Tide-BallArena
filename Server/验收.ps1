# 联机验收：起服务器 + N 个客户端（自动连接/准备），跑完一局后打印日志摘要。
#
#   .\验收.ps1                 # 2 个客户端，用 config/test.json（快节奏，30 秒一局）
#   .\验收.ps1 -Clients 3 -Wait 120
#   .\验收.ps1 -Config config/server.json     # 用正式配置（一局约 3 分钟）

param(
    [int]$Clients = 2,
    [string]$Config = "config/test.json",
    [int]$Wait = 90,
    [switch]$KeepRunning
)

$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot ''
$srvExe = Join-Path $root 'src\BallArena.Server\bin\Debug\net8.0\BallArena.Server.exe'
$proj   = (Split-Path $PSScriptRoot -Parent)
$pubDir = Join-Path $proj ([char]0x53D1 + [char]0x5E03 + '\BallArenaClient')
$srcNew = (Get-ChildItem (Join-Path $proj 'Assets\Scripts') -Recurse -Filter *.cs | Sort-Object LastWriteTime -Descending | Select-Object -First 1).LastWriteTime
$clientDir = $null
foreach ($c in @((Join-Path $proj 'Build'), $pubDir)) {
    $dll = Join-Path $c 'BallArena_Data\Managed\Assembly-CSharp.dll'
    if ((Test-Path $dll) -and ((Get-Item $dll).LastWriteTime -ge $srcNew)) { $clientDir = $c; break }
}
if (-not $clientDir) { Write-Host 'no client build newer than Assets\Scripts - build first'; exit 1 }
$clientExe = Join-Path $clientDir 'BallArena.exe'
$serverLog = Join-Path $root 'Logs\server.log'
$clientLog = Join-Path $clientDir 'Logs\client_log.txt'
$playerLog = "$env:USERPROFILE\AppData\LocalLow\DefaultCompany\Ball Arena Demo\Player.log"

function Say($msg) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $msg) }

if (!(Test-Path $srvExe)) {
    Say "服务器没编译：先 dotnet build src\BallArena.Server"
    exit 1
}
if (!(Test-Path $clientExe)) {
    Say "客户端没打包：$clientExe"
    exit 1
}

Say "清理旧进程与日志"
Get-Process BallArena, BallArena.Server -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
Remove-Item $serverLog, $clientLog, $playerLog -ErrorAction SilentlyContinue

Say "启动服务器（$Config）"
Start-Process -FilePath $srvExe -ArgumentList '--root', '.', '--config', $Config `
    -WorkingDirectory $root -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $root 'Logs\srv_out.txt') `
    -RedirectStandardError (Join-Path $root 'Logs\srv_err.txt')
Start-Sleep -Seconds 4

$ports = (Get-NetTCPConnection -LocalPort 7777, 7778 -ErrorAction SilentlyContinue | Measure-Object).Count
if ($ports -lt 2) { Say "服务器端口没起来，看 Logs\srv_out.txt"; exit 1 }
Say "服务器就绪（7777 + 7778）"

for ($i = 1; $i -le $Clients; $i++) {
    Say "启动客户端 $i"
    Start-Process -FilePath $clientExe -ArgumentList '--server', '127.0.0.1:7777', '--autoready' -WorkingDirectory $clientDir
    Start-Sleep -Seconds 3
}

Say "等待 $Wait 秒（客户端会自动连接 → 加载资源包 → 准备 → 开局）"
Start-Sleep -Seconds $Wait

Write-Host ""
Write-Host "================= 服务器日志 ================="
if (Test-Path $serverLog) { Get-Content $serverLog -Encoding UTF8 -Tail 30 } else { Write-Host "（无）" }

Write-Host ""
Write-Host "================= 客户端流程日志 ================="
if (Test-Path $clientLog) { Get-Content $clientLog -Encoding UTF8 -Tail 30 } else { Write-Host "（客户端还没开局）" }

Write-Host ""
Write-Host "================= 客户端运行日志（尾部） ================="
if (Test-Path $playerLog) {
    Select-String -Path $playerLog -Pattern 'RemoteAssets|\[Client\]|MainMenu|MatchFlow|Exception|错误' -Encoding UTF8 |
        Select-Object -Last 20 | ForEach-Object { $_.Line.Trim() }
} else { Write-Host "（无 Player.log）" }

Write-Host ""
if (-not $KeepRunning) {
    Say "结束进程"
    Get-Process BallArena, BallArena.Server -ErrorAction SilentlyContinue | Stop-Process -Force
} else {
    Say "保留运行（-KeepRunning），自己关"
}
