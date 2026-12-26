# 打包：服务端 zip（含一键启动脚本）+ 客户端 zip
#
#   cd Server
#   .\打包.ps1
#
# 产物：A try\发布\BallArenaServer.zip / BallArenaClient.zip
# 服务端是 self-contained 的（目标机不用装 .NET），客户端整个 Build 目录打进去。

param(
    [switch]$SkipBuild,
    [switch]$SkipClient,
    [switch]$SkipLinux
)

$ErrorActionPreference = 'Stop'
$embeddedPythonZip = 'python-3.13.17-embed-amd64.zip'
$embeddedPythonSha256 = '9E35319BFFEDAB8B36AD44D8F377CB4F1733BCEC257A0B6D04D94F01486DDB38'
$root = $PSScriptRoot                    # ...\A try\Server
$proj = Split-Path $root -Parent          # ...\A try
$out = Join-Path $proj '发布'
$stage = Join-Path $out '_stage'

function Write-Bat($path, $text) {
    # 纯 ASCII + CRLF + 无 BOM：cmd 唯一能稳定读懂的组合
    $body = ($text -replace "`r`n", "`n") -replace "`n", "`r`n"
    [System.IO.File]::WriteAllText($path, $body, [System.Text.Encoding]::ASCII)
}
function Say($m) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $m) }

# 把 stage 镜像到「解压好直接能跑」的目录（发布\BallArenaServer / BallArenaClient）。
# 用 robocopy /MIR：目标里旧版本多出来的文件会被删掉，不会越滚越脏。
# 目标里的程序正在运行 → 关键文件复制不上，这里会明确报出来，不静默失败。
function Sync-Folder($src, $dst, $label, $keyFile) {
    if (!(Test-Path $dst)) { New-Item -ItemType Directory -Force -Path $dst | Out-Null }

    $null = robocopy $src $dst /MIR /NFL /NDL /NJH /NJS /NP /R:1 /W:1 /MT:8
    $rc = $LASTEXITCODE
    if ($rc -ge 8) { Write-Host "  !! $label 同步报错（robocopy $rc）" }

    $s = Join-Path $src $keyFile
    $d = Join-Path $dst $keyFile
    if ((Test-Path $s) -and (Test-Path $d)) {
        $st = (Get-Item $s).LastWriteTime
        $dt = (Get-Item $d).LastWriteTime
        if ($dt -lt $st.AddSeconds(-2)) {
            Write-Host "  !! $label 的 $keyFile 没更新（目标里的程序可能还开着，关掉再跑一次）"
        }
        else {
            Write-Host ("  {0} 已同步 → {1}" -f $label, $dst)
        }
    }
    $global:LASTEXITCODE = 0
}

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

# ---------------------------------------------------------------- 服务端
$srvStage = Join-Path $stage 'BallArenaServer'
New-Item -ItemType Directory -Force -Path $srvStage | Out-Null

if (-not $SkipBuild) {
    Say "编译并发布服务端（self-contained win-x64）"
    dotnet publish (Join-Path $root 'src\BallArena.Server\BallArena.Server.csproj') `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=none -o (Join-Path $srvStage 'bin') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "服务端发布失败" }
}

Say "拷贝配置 / 资源包 / 外部 AI 大脑 / 说明"
Copy-Item (Join-Path $root 'config') (Join-Path $srvStage 'config') -Recurse -Force
Copy-Item (Join-Path $root 'packs') (Join-Path $srvStage 'packs') -Recurse -Force
Copy-Item (Join-Path $root 'ai') (Join-Path $srvStage 'ai') -Recurse -Force
Get-ChildItem (Join-Path $srvStage 'ai') -Recurse -Directory -Filter '__pycache__' -ErrorAction SilentlyContinue |
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $srvStage 'packs\_cache') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $srvStage 'packs\_src') -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $root 'README.md') $srvStage -Force
Copy-Item (Join-Path $root '协议.md') $srvStage -Force

# 内置 Python 运行时：Windows 服务器主机不必预装 Python。
# 官方 embeddable 包解压到 runtime\python；服务端默认优先使用它。
Say "解压内置 Python 运行时（$embeddedPythonZip）"
$pyZip = Join-Path $root (Join-Path 'runtime' $embeddedPythonZip)
if (!(Test-Path $pyZip)) { throw "找不到内置 Python 压缩包：$pyZip" }
$actualSha = (Get-FileHash -LiteralPath $pyZip -Algorithm SHA256).Hash
if ($actualSha -ne $embeddedPythonSha256) {
    throw "内置 Python 压缩包 SHA256 不匹配：$pyZip（实际 $actualSha）"
}
$pyStage = Join-Path $srvStage 'runtime\python'
Expand-Archive -LiteralPath $pyZip -DestinationPath $pyStage -Force
if (!(Test-Path (Join-Path $pyStage 'python.exe'))) { throw "内置 Python 解压后缺少 python.exe：$pyStage" }
Copy-Item (Join-Path $root 'runtime\README.md') (Join-Path $srvStage 'runtime\README.md') -Force
Say "内置 Python 已解压到 runtime\python（Python 3.13.17，64-bit）"

# 一键启动脚本
# 注意：必须是 **纯 ASCII、无 BOM、CRLF** —— PowerShell 的 Set-Content -Encoding UTF8
# 会写 BOM，cmd 把 BOM 当命令名，整份 bat 直接报废（实测「锘緻echo 不是内部或外部命令」）。
$bat = @"
@echo off
title Ball Arena Demo Server
cd /d "%~dp0"
echo ==============================================
echo   Ball Arena Demo Server
echo   Game port 7777  /  Resource pack HTTP 7778
echo   Commands: list start stop seed random reload packs quit
echo ==============================================
echo.
bin\BallArena.Server.exe --root . --config config\server.json
echo.
echo Server exited.
pause
"@
Write-Bat (Join-Path $srvStage 'start-server.bat') $bat
Write-Bat (Join-Path $srvStage '启动服务器.bat') $bat

$batTest = @"
@echo off
title Ball Arena Demo Server (fast test)
cd /d "%~dp0"
bin\BallArena.Server.exe --root . --config config\test.json
pause
"@
Write-Bat (Join-Path $srvStage 'start-server-fast.bat') $batTest
Write-Bat (Join-Path $srvStage '启动服务器-快节奏测试.bat') $batTest

Say "打包服务端 zip"
$srvZip = Join-Path $out 'BallArenaServer.zip'
Remove-Item $srvZip -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $srvStage '*') -DestinationPath $srvZip -CompressionLevel Optimal
"  服务端: {0:N1} MB" -f ((Get-Item $srvZip).Length / 1MB)

# ---------------------------------------------------------------- Linux 服务端
# 服务器实际部署的是这个包。以前它要手工发布，容易停在旧二进制/缺 ai 目录；
# 现在默认和 Windows 包一起重打，-SkipLinux 可跳过。
if (-not $SkipLinux) {
    $linuxStage = Join-Path $stage 'BallArenaServer-linux-x64'
    $linuxOut = Join-Path $out 'BallArenaServer-linux-x64'
    New-Item -ItemType Directory -Force -Path $linuxStage | Out-Null

    if (-not $SkipBuild) {
        Say "编译并发布 Linux 服务端（self-contained linux-x64）"
        dotnet publish (Join-Path $root 'src\BallArena.Server\BallArena.Server.csproj') `
            -c Release -r linux-x64 --self-contained true `
            -p:InvariantGlobalization=true -p:PublishSingleFile=false -p:DebugType=none `
            -o $linuxStage | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Linux 服务端发布失败" }
    }
    else {
        if (!(Test-Path $linuxOut)) { throw "找不到 $linuxOut，无法在 -SkipBuild 下复用 Linux 运行时" }
        Say "跳过编译，复用现有 Linux 服务端二进制"
        $null = robocopy $linuxOut $linuxStage /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 /MT:8
        if ($LASTEXITCODE -ge 8) { throw "复制 Linux 服务端运行时失败（robocopy $LASTEXITCODE）" }
        $global:LASTEXITCODE = 0
    }

    Say "拷贝 Linux 配置 / 资源包 / 外部 AI 大脑 / 说明"
    Copy-Item (Join-Path $root 'config') (Join-Path $linuxStage 'config') -Recurse -Force
    Copy-Item (Join-Path $root 'packs') (Join-Path $linuxStage 'packs') -Recurse -Force
    Copy-Item (Join-Path $root 'ai') (Join-Path $linuxStage 'ai') -Recurse -Force
    Get-ChildItem (Join-Path $linuxStage 'ai') -Recurse -Directory -Filter '__pycache__' -ErrorAction SilentlyContinue |
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $linuxStage 'packs\_cache') -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $linuxStage 'packs\_src') -Recurse -Force -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $root 'README.md') $linuxStage -Force
    Copy-Item (Join-Path $root '协议.md') $linuxStage -Force
    Copy-Item (Join-Path $root 'README-linux.txt') $linuxStage -Force
    Copy-Item (Join-Path $root 'run.sh') $linuxStage -Force
    foreach ($name in @('check-linux.py', 'ballarena.service', '配置生效清单.html')) {
        Copy-Item (Join-Path $root $name) $linuxStage -Force
    }

    Sync-Folder $linuxStage $linuxOut 'Linux 服务端' 'BallArena.Server.dll'

    Say "打包 Linux 服务端 tar.gz"
    $linuxTar = Join-Path $out 'BallArenaServer-linux-x64.tar.gz'
    # Windows tar 不保证保留 Linux 的可执行权限。复用内置解释器写入 0755 和校验文件。
    & (Join-Path $pyStage 'python.exe') -B (Join-Path $root 'pack-linux.py') $linuxStage $linuxTar
    if ($LASTEXITCODE -ne 0) { throw "Linux 服务端 tar 打包失败" }
    "  Linux 服务端: {0:N1} MB" -f ((Get-Item $linuxTar).Length / 1MB)
}

# ---------------------------------------------------------------- 客户端
if (-not $SkipClient) {
    $cliStage = Join-Path $stage 'BallArenaClient'
    New-Item -ItemType Directory -Force -Path $cliStage | Out-Null

    Say "拷贝客户端（Build 目录）"
    $build = Join-Path $proj 'Build'
    if (!(Test-Path $build)) { throw "找不到 $build，先打包客户端" }
    Copy-Item (Join-Path $build '*') $cliStage -Recurse -Force
    Remove-Item (Join-Path $cliStage 'Logs') -Recurse -Force -ErrorAction SilentlyContinue

    $clientBat = @"
@echo off
title Ball Arena Demo Client
cd /d "%~dp0"
BallArena.exe
"@
    Write-Bat (Join-Path $cliStage 'start-client.bat') $clientBat
    Write-Bat (Join-Path $cliStage '启动客户端.bat') $clientBat

    $clientConnect = @"
@echo off
title Ball Arena Demo Client (auto connect)
cd /d "%~dp0"
set SERVER=%~1
if "%SERVER%"=="" set /p SERVER=Server address (e.g. 192.168.1.10:7777):
BallArena.exe --server %SERVER% --autoready
pause
"@
    Write-Bat (Join-Path $cliStage 'quick-connect.bat') $clientConnect
    Write-Bat (Join-Path $cliStage '快速连接服务器.bat') $clientConnect

    Say "打包客户端 zip（110 MB 左右，要压缩一会儿）"
    $cliZip = Join-Path $out 'BallArenaClient.zip'
    Remove-Item $cliZip -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $cliStage '*') -DestinationPath $cliZip -CompressionLevel Optimal
    "  客户端: {0:N1} MB" -f ((Get-Item $cliZip).Length / 1MB)
}

# ---------------------------------------------------------------- 同步到解压目录
# 用户要求：「改完直接把改后版本放进 发布\BallArenaClient 与 发布\BallArenaServer」，
# 这样不用每次自己解压。所以 zip 和目录一起更新。
Say "同步到解压后的运行目录（发布\BallArenaServer / BallArenaClient）"
Sync-Folder $srvStage (Join-Path $out 'BallArenaServer') '服务端' 'bin\BallArena.Sim.dll'
if (-not $SkipClient) {
    Sync-Folder $cliStage (Join-Path $out 'BallArenaClient') '客户端' 'BallArena_Data\Managed\Assembly-CSharp.dll'
}

Say "清理临时目录"
Remove-Item $stage -Recurse -Force

Say "完成，产物在：$out"
Get-ChildItem $out -Filter '*.zip' | ForEach-Object { "  {0}  {1:N1} MB" -f $_.Name, ($_.Length / 1MB) }
if (-not $SkipLinux) { "  BallArenaServer-linux-x64.tar.gz  {0:N1} MB" -f ((Get-Item (Join-Path $out 'BallArenaServer-linux-x64.tar.gz')).Length / 1MB) }
"  解压好的目录: BallArenaServer\  BallArenaServer-linux-x64\  BallArenaClient\（直接点 .bat / .exe 就能跑）"
