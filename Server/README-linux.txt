潮光群岛 · Linux x64 服务端
===========================

本包面向使用 glibc 的 x86_64 Linux，建议 Ubuntu 22.04 / 24.04 或 Debian 12。
不适用于 ARM64 和 Alpine musl。内含 .NET 8 与 ASP.NET Core 运行时。
外部 AI 需要系统 Python 3.10 或更高的 3.x 版本，只用标准库。没有合适解释器时回退内置 AI。
请使用普通用户在可写目录运行。预留空间给 Logs/server.log 与 packs/_cache。

解压与启动
----------
    tar -xzf BallArenaServer-linux-x64.tar.gz
    cd BallArenaServer-linux-x64
    python3 --version
    ./run.sh

若经过其他解压工具中转丢失执行权限，先执行 chmod +x run.sh BallArena.Server
若系统只提供 python3 命令，默认配置会自动探测。也可设置 ai.python 为解释器绝对路径。

可选自检
--------
    python3 check-linux.py

使用临时目录和本机随机端口，复制 AI 与资源包做联机检查，不改正式房间配置。
检查 HTTP、资源下载、WebSocket、协议 v4、配置同步、开局地图与快照、三个 Python AI、
无人停局、下一局和 SIGTERM 退出。请在刚解压时运行，测试使用随包默认卡池和据点配置。
自检使用执行自检的 Python。正式开局后仍可在 Logs/server.log 查找“开始控制”确认所选解释器。

连接和配置
----------
默认监听 0.0.0.0。客户端填写 服务器地址:7777，资源下载及 WebSocket 使用 7778。
按需要向玩家网络开放 7777/TCP 和 7778/TCP。仅本机使用时将 server.bindAddress 改为 127.0.0.1。
健康检查用 curl http://127.0.0.1:7778/health，正常返回 ok。资源列表在 /packs，WebSocket 入口为 /play。

默认配置为 config/server.json。与当前 Windows 版共用协议 v4、24×24 地图和 24 球预设。
36×36、48 球可在配置内将 map.cols 改为 36，match.playerCount 改为 48，保持 match.aiEnabled 为 true。
server.maxPlayers 限制真人连接数，AI 填充剩余席位，每个外部 AI 占用一个 Python 进程。
两个本机测试预设用 ./run.sh --config config/local24.json 或 ./run.sh --config config/local64.json。
据点四组数值和单位独立配置在 shrines 内。Mode 为 1 时用百分比，0 时用固定值。
详细说明见 配置生效清单.html。控制台用 list 查看玩家，用 stop 结束本局，用 quit 退出进程。
reload 更新无人停局开关 match.autoStopWhenNoHumans 并重扫资源包。其他对局参数修改后重启服务端。

可选后台运行
------------
附带 systemd 用户服务示例。将目录放到当前用户主目录下的 BallArenaServer-linux-x64，
或按实际安装目录修改 ballarena.service 的 WorkingDirectory 与 ExecStart。
先退出前台进程，再在已解压的目录执行

    mkdir -p ~/.config/systemd/user
    cp ballarena.service ~/.config/systemd/user/
    systemctl --user daemon-reload
    systemctl --user enable --now ballarena
    systemctl --user status ballarena
    journalctl --user -u ballarena -f

停止用 systemctl --user stop ballarena，重启用 systemctl --user restart ballarena。
退出登录后仍需常驻时，请让管理员为该账号开启 systemd linger。
升级前停止服务，保留旧配置和自建资源包，在新目录解压并合并需要保留的参数。
