# 潮光群岛 · Tide BallArena

一款基于 Unity 的多人小球生存对战游戏。收集经验珠，选择强化卡，争夺日曜台和月泉，在逐渐崩塌的群岛上把对手击出场外。最后存活的球获胜。

![潮光群岛 64×64 地图实机画面](docs/play64.png)

[下载最新版本](https://github.com/QSBlock/Tide-BallArena/releases/latest) · [玩法与规则](docs/潮光群岛-玩法与规则.md) · [Linux 部署说明](Server/README-linux.txt) · [联机协议](Server/协议.md)

## 快速开局

| 下载文件 | 用途 |
| --- | --- |
| `BallArenaClient-win-x64.zip` | Windows 客户端，解压后打开 `Client/BallArena.exe` |
| `BallArenaServer-win-x64.zip` | Windows 服务端，内含 .NET 和 Python，打开 `Server/start-server.bat` |
| `BallArenaServer-linux-x64.tar.gz` | Linux x86_64 服务端，适用于 glibc 系统，外部 AI 使用系统 Python 3.10+ |
| `SHA256SUMS.txt` | 上述三个压缩包的 SHA-256 校验值 |

**Windows 单机体验**　将两个 Windows ZIP 的内容解压到同一目录，让 `Client`、`Server` 和两个开局脚本并列。双击「本机开局-24.bat」或「本机开局-64.bat」。数字代表地图边长，两种预设均为 1 名本地玩家和 23 个 AI。

**联机**　房主启动一个服务端，其他玩家只需下载客户端。输入服务器地址与端口，例如 `127.0.0.1:7777`，连接后点击准备。默认使用 7777/TCP 进行游戏，7778/TCP 提供资源下载和 WebSocket 入口 `/play`。

**Linux 开服**　以普通用户在可写目录下运行。发行包已包含 .NET 8 运行时。Linux 版为交叉编译产物，随包提供本机自检脚本，发布前未在 Linux 内核上实测。

```sh
tar -xzf BallArenaServer-linux-x64.tar.gz
cd BallArenaServer-linux-x64
python3 check-linux.py
./run.sh
```

## 游戏与房间配置

WASD 移动，Shift 冲刺，空格起跳，空中继续按空格可以下砸或使用已获得的额外跳跃。解锁震地后在地面按 R。点击卡面或按 1、2、3 选择强化，阵亡后可切换观战对象。

- [默认配置](Server/config/server.json) 提供 12×12 到 64×64 的方形地图、至多 64 个参赛席位、46 张强化卡以及独立的据点经验与生命奖励。实际可承载人数取决于主机与网络。
- 例如设置 `map.cols = 36`、`match.playerCount = 48`、`match.aiEnabled = true`，AI 会填充剩余名额。真人连接上限由 `server.maxPlayers` 控制。
- 最后一名参赛真人离开后默认停止本局，保留大厅。修改 `match.autoStopWhenNoHumans` 后可执行 `reload`，其他对局参数建议改完重启。每项参数的生效条件见 [配置清单](Server/配置生效清单.html)，下载后以浏览器打开。
- [玩法说明](docs/潮光群岛-玩法与规则.md) 记录早期规则。当前地形击杀从有效击退追踪到离地，持续坠落仍保留归属。奖励以实际结算和当前房间配置为准。

## 从源码构建

1. 用 Unity Hub 打开仓库根目录，编辑器版本为 `6000.6.10f1`。入口场景为 `Assets/Scenes/SampleScene.unity`。Windows 可执行 `Tools/build_client.bat`，非默认编辑器路径需要调整脚本。客户端构建输出到 `Build`。
2. 使用支持 .NET 8 的 SDK 构建服务端。请保留整个工程目录，模拟与服务端会编译 `Assets/Scripts` 中共用的协议和配置类型。外部 AI 只需 Python 3.10+ 标准库。
3. 在 Windows 上运行 `Server/打包.ps1` 生成发行文件，使用 `-SkipClient` 可只打包服务端。脚本会同步生成的发行目录，部署配置请另外保存。`Distribution/Windows` 存放本机开局脚本，供 Client 和 Server 并列的目录使用。

从仓库根目录运行以下命令可以直接启动开发服务端并验证部分模拟规则。

```sh
dotnet run --project Server/src/BallArena.Server -- --root Server
# 在另一个终端执行测试
dotnet run --project Server/src/BallArena.PhysTest -- --terrain
dotnet run --project Server/src/BallArena.PhysTest -- --shrines
python3 Server/ai/test_tide.py
```

定制素材可从 [Packs](Packs) 中复制资源包，编辑后运行 `python3 Tools/export_pack.py 包目录名` 生成清单与服务端 ZIP。联机回归测试见 [Server/tests](Server/tests/README.md)。
