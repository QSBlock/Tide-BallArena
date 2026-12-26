## 潮光群岛版补充

推荐使用同版 Windows 客户端。地图仍采用 v4 的四字节格，分区 5 对应日曜台 S，6 对应月泉 L。地图按 cols 生成正方形，每边 12 至 64 块，每块 8 米。autoPace 开启且 waves 为 0 时重算逐波崩塌数量。手填 waveChunks 时关闭 autoPace。新增事件 `EVT SHRINE <区块序号> <获奖球编号> <恢复秒数>`。Python 观察的 shrines 仅包含当前可争夺的点，包含 x、z、sun 和 holder。新版本使用 46 张卡，服务端读取 server.json，客户端同步卡表。旧版记录保留如下。

# 小球对战 Demo —— 权威对战服务器

一个 .NET 8 服务端程序，负责四件事：

1. **大厅与配置**：管理连接、昵称、准备状态、配置同步和开局；
2. **权威对局**：以 60 Hz 在服务端运行 `BallArena.Sim`（移动、跳跃、下砸、碰撞、伤害、崩塌、经验、升级卡、AI），客户端只发送输入并接收状态；
3. **资源包与 WebSocket**：用 Kestrel 在 HTTP/WS 端口（默认 7778）托管资源包下载，并在同一端口的 `/play` 提供 WebSocket 游戏入口；
4. **外部 AI 大脑**：按 `ai.brain` 权重给每颗 AI 球抽一个 Python 控制器进程，以 JSON Lines 推送观察并接收动作；进程失效时回退内置 AI。

> 协议版本：`Proto.Version = 4`。客户端与服务端的 `HELLO` 版本不一致时，服务端返回 `ERROR VERSION` 并断开。

---

## 目录

```
Server\
  src\
    BallArena.Sim\         纯 C# 模拟库（60 Hz；被服务端和 Unity DTO 共用协议文件）
    BallArena.Server\      大厅、输入处理、模拟循环、配置、HTTP/WS 入口
      Ai\                  AI 外部大脑的进程桥与环境检查（AiBrainHost / AiProcessSession / AiRuntime）
    BallArena.Probe\       假客户端验收工具
    BallArena.PhysTest\    模拟/协议回归自测
  ai\                      Python 外部大脑：brains/、behaviors/、lib/
  runtime\                 Windows 发布包的内置 Python 3.13.17 embeddable（zip + 说明）
  config\
    server.json            发布默认配置（支持 // 注释）
    test.json              快节奏验收配置
    test-ai.json           小规模 AI 验收配置（4 球 / 12×12 / 2 批崩塌）
    cardtest.json          选卡测试配置
    spectate_test.json     观战测试配置
  packs\                   资源包 zip（当前有 clay-pack.zip / neon-pack.zip）
  Logs\server.log          运行日志
  README.md
  README-linux.txt         Linux 服务端的启动 / 外部 AI / systemd 说明
  run.sh                   Linux 一键启动脚本
  打包.ps1                 Windows 服务端 + Linux 服务端 + 客户端打包
  协议.md                  客户端/服务器文本行协议
```

---

## 跑起来

```powershell
cd ".\Server"
dotnet run --project src\BallArena.Server -- --root .
```

启动后日志会包含类似：

```
地图 24×24 区块 = 192×192 m，崩塌 逐批 32 批 + 之后每批 2 块，...
最少玩家 1 人，最多 24 人，自动开局 开，胜出后 10s 退出
外部 AI：已启用；Python = ...\runtime\python\python.exe（Python 3.13.17，发布包内置）；权重 hunter=0.3，collector=0.4，balanced=0.3
游戏端口 TCP 0.0.0.0:7777 已监听（协议 v4，服务端权威模拟）
资源包/游戏端口 HTTP+WS 0.0.0.0:7778 已监听（2 个包，游戏入口 /play）
```

监听端口：

| 端口 | 用途 |
|---|---|
| `7777/TCP` | 游戏主通道：UTF-8 文本行协议（大厅 + 对局） |
| `7778/TCP` | HTTP 资源包 `/packs`、健康检查 `/health`；WebSocket 游戏入口 `/play` |

客户端连接地址：

- 裸 TCP：`服务器地址:7777`
- 本机或内网 WebSocket：`ws://服务器地址:7778/play`
- 经过 TLS 隧道：`wss://域名/play`（默认 443）

`/play` 与裸 TCP 复用同一套行协议，只是传输层换成 WebSocket 字节流。

---

## 控制台命令

| 命令 | 作用 |
|---|---|
| `list` | 当前阶段 / 连接数 / 胜者 |
| `start` | 强制开局（`autoStart=false` 时用） |
| `stop` | 强制结束当前对局，回到大厅 |
| `seed 12345` | 下一局固定地图种子 |
| `random` | 下一局随机种子 |
| `reload` | 重读启动时指定的配置文件，应用无人停局开关并推送配置 |
| `packs` | 重扫 `packs\` 目录 |
| `quit` | 关闭服务器 |

## 退出、重连和无人停局

最后一名参赛真人退出、断开或心跳超时后，服务器默认停止本局，回收 AI，清空准备状态并回到大厅，继续接受连接。阵亡后仍在观战的参赛者算在局内。中途连入、没有本局席位的玩家不影响停局。正常胜负仍走结算流程。

在当前启动配置的 `match` 下把 `autoStopWhenNoHumans` 设为 `false`，可以让剩余 AI 继续比赛。默认值为 `true`。常规开服使用 `config/server.json`，本机 24 档和 64 档分别使用 `config/local24.json` 和 `config/local64.json`，路径均相对于 Server 目录。保存后在服务端控制台输入 `reload`，此开关立即生效。此时若打开开关且对局已无人，服务器会立即停局。

退出后，客户端保留昵称、地址和本地资源，清空上一台服务器的配置、名单、延迟、倒计时和准备状态。重连后，按钮与名单以服务器确认的本人状态为准。单击准备或取消准备后显示「等待确认…」，确认前不能重复提交。本机脚本只在初次启动时自动准备。

如需修改端口或其他对局参数，请重启服务端。

---

## 开局与对局流程

满足以下条件后自动开局（`server.autoStart=true` 时）：

1. 已连接玩家数 ≥ `server.minPlayers`；
2. 所有玩家都已 `READY 1`；
3. 所有玩家都已收到 `SYNC` 后的配置。

流程：`全员 ready → PHASE loading_ai（显示进度，预加载 AI）→ AI 全部 ready → START → MATCH → NAMES → MAP 分块 → YOU → PHASE playing → 60 Hz 模拟 → SNAP / ORBS / EVT → 服务端判定 MatchOver → END → 10 秒 → EXIT`。已经没有开局前的 3 秒读秒；加载 AI 期间客户端连接页显示“正在加载 AI · N%”，并禁用断开/取消准备。

- 模拟频率：60 Hz；每 3 tick（20 Hz）下发 `SNAP`；`ORBS` 每 0.5 秒一次；`EVT` 随快照下发。
- 客户端只发 `INPUT <seq> <mx> <mz> <yaw> <buttons>`（当前 30 Hz），服务端计算全部物理和伤害。
- `buttons`：bit0 = 跳跃/下砸（有二段跳时空中先消耗额外跳跃），bit1 = 冲刺，bit2 = R 主动技能。
- 胜负由服务端 `world.MatchOver` 判定并广播 `END`；客户端上报的 `RESULT` 只记录，不决定胜负。
- 默认每局球数 = `match.playerCount > 0 ? playerCount : server.maxPlayers`；AI 数 = 总球数 − 真人玩家数（`aiEnabled=false` 时不补 AI）。
- 地图在开局时由服务器一次性下发（`MAP` 分块 base64），客户端据此建图，物理和视觉使用同一张图。

---

## 当前默认配置（`config/server.json`）

| 段 | 当前值 |
|---|---|
| `server` | `minPlayers=1`，`maxPlayers=24`，`port=7777`，`httpPort=7778` |
| `match` | `playerCount=0`（跟随最大人数，默认 24 球），`postMatchSeconds=10`，`maxMatchSeconds=600`；`countdownSeconds` 字段保留兼容但当前流程不再使用 |
| `map` | `24×24` 区块，`chunkSize=8` → 192×192 m |
| `collapse` | `startDelaySeconds=30`，`intervalSeconds=10`，`warnSeconds=3`，`chunksPerWave=2`，`waveChunks` 32 批，`order=random` |
| `xp` | `spawnIntervalSeconds=0.05`（代码实际下限 0.2 s）、`spawnPerTick=24`、`maxOrbs=1440`、`magnetRange=3`；等级按 `levelXpTable` + `overflowStep/overflowGrowth` 无限成长，没有 31 级硬上限 |
| `upgrades` | `cardsPerLevel=3`，当前 38 张卡（10 张通用蓝 + 4 棵树各 6 张紫 + 各 1 张最终金卡）；`cardColorWeights`：`blue=0.70`、`purple=0.25`、`gold=0.05` |
| `skill` | R 主动技能：`cooldownSeconds=8`、`radius=5`、`damage=24`、`knockbackForce=14` |
| `ai` | `brain` 权重：`hunter=0.3`、`collector=0.4`、`balanced=0.3`；`decisionHz=15`、`readyTimeoutMs=30000`、`actionTtlMs=1200`、`maxObservedOrbs=36`、`orbSenseRadius=48`；`python=python`（Windows 发布包优先用内置 `runtime/python`） |
| `presentation` | `artStyle=clay` |
| `packs` | `enabled=true`，`defaultPack=clay-pack`，`requireForReady=true` |

当前 `waveChunks` 的 32 批合计 562 块，余下 14 块按每批 2 块继续，合计约 39 批；崩塌计时按 `intervalSeconds + warnSeconds` 计算每批间隔。

---

## 肉鸽成长、三色卡与终局特殊卡

- **等级没有硬上限**：`xp.levelXpTable` 是前 18 级的累计经验表；之后每级按 `overflowStep + (级数 - 表尾索引) × overflowGrowth` 继续增长。以前的 `MaxLevel=31` 已移除，31 级/1100 经验截断不是配置设计。
- **卡牌三色**：
  - 蓝色：不在任何 `tree` 里的通用卡；
  - 紫色：属于某棵 `tree`、但仍有后继节点（被其他卡的 `requires` 引用）的树节点；
  - 金色：某棵 `tree` 的末端节点（最终强化）。颜色由拓扑关系推导，不写进每张卡的 JSON。
- **颜色概率**：`upgrades.cardColorWeights` 是相对权重，每次抽一张卡时先按颜色抽样，再在该颜色内按卡牌 `weight` 抽样。当前卡池不存在某颜色（如树末端尚未解锁）时，该颜色自动跳过、其余颜色重新归一化；三色权重全为 0 时回退到纯卡牌 `weight`。
- **四棵增益树与终局金卡**：
  - 巨像树 `giant_07 鲸吞`：造成伤害的 15% 转化为自身生命；
  - 重锤树 `heavy_07 震地`：解锁落地按 R 的主动冲击波（冷却/半径/伤害/击退见 `skill` 段）；
  - 疾影树 `swift_07 踏空`：二段跳，空中可再跳一次；
  - 拾荒树 `scav_07 甘露`：吸取经验球时 25% 概率回复 4 点生命。
- **输入**：`INPUT buttons` bit2 为 R。服务端只对已解锁、着地、非僵直且冷却完毕的球释放冲击波；技能和普通下砸共用 `EVT SLAM` 冲击波事件与 `WAVE` 命中事件。
- `Lifesteal`、`ExtraJumps`、`HealOnPickupChance`、`HealOnPickupAmount`、`SkillUnlock` 是新增的卡牌效果名，可在 `upgrades.cards[].effects[].stat` 中使用；AI 控制侧尚未主动使用这些新能力。

---

## 外部 AI 大脑

- `ai.brain` 是权重表，不按单颗球逐个配置；每颗 AI 球在开局前独立抽取一次。
- 键名对应 `ai/brains/<name>.py`；每颗抽中的球各起一个 Python 进程。`builtin` 表示服务端内置 `BotThink`，也可写进权重表。
- 权重自动归一化，0/负数忽略；脚本缺失、`ready` 超时或运行中无新动作时，该球本局回退内置 AI。
- 外部大脑不参与物理计算，只产出 `move` / `press`（`jump`、`slam`、`dash`）；服务端继续用同一套 60Hz 规则执行并校验。
- 24 球配置下 23 个 Python 进程会在开局前预加载（本机实测约 20 秒）；`readyTimeoutMs=30000` 覆盖该窗口。加载期间服务器停在 `PHASE loading_ai`，不会启动 60 Hz 模拟；全部 ready（或失败回退）后才发 `START/MATCH/MAP`。
- 预加载期间玩家人数与 AI 数已锁定：客户端禁用断开/取消准备；服务器如果检测到已锁定的玩家掉线，会回收已启动的 Python 进程并回到大厅，不进入对局。
- 当前 Python 侧具备：地图解码、避虚空/避预警、冲击波与跳砸闪避、经验收集、选敌/跳砸/冲刺、A* 寻路、不可达目标拉黑、存活 ≤3 时的末局猎杀。
- 服务端已具备二段跳、吸血、吸取回血与 R 主动技能；外部 Python 大脑会读取 `skill_unlocked/skill_cd/air_jumps_left`，在战斗中按 R、先用二段跳再下砸，并通过 `offers` + `pick` 按性格权重选择升级卡。吸血/拾取回血仍只是数值反馈，没有专门的 AI 评分面板。
- 新增大脑、消息格式和环境变量见 `ai/README.md`。
- 启动时 `AiRuntime.LogStartup` 会打印外部 AI 是否启用、最终用哪个 Python、权重和缺失脚本。Windows 发布包内置官方 Python 3.13.17 embeddable（`runtime\python\python.exe`），`ai.python` 保持默认 `python` 时优先用它，服务器主机不需要预装 Python；显式把 `ai.python` 写成路径或 `python3` 时先尊重配置，失败后再找内置运行时和系统 `python` / `python3` / `py`。Linux 包不带内置 Python，依赖系统的 `python3`。`match.aiEnabled=false` 时不会生成 AI 球。
- 判断外部大脑是否真的接管：开局日志应出现 `AI 大脑启动：外部进程 N 个`（N 为 AI 球数），随后每颗球出现 `已就绪` 和 `开始控制（seq=1）`。`外部进程 0 个` 或 `全部 builtin` 表示本局走的是内置 AI。

---

## 改配置

`config/server.json` 支持 `//` 注释。修改后保存：

- 无人停局开关支持 `reload`，其他对局参数请重启服务端。
- 资源包列表变化可以控制台 `packs` 重扫；
- 地图尺寸、人数、崩塌、经验、卡池、表现设置都来自这份配置；不要让旧版配置覆盖它。

当前地图限制为 12–28 区块（96–224 m），`maxPlayers` 配置范围 1–64。`match.playerCount` 为 0 时跟随 `maxPlayers`。

---

## 资源包

**格式**：普通 zip，放在 `packs\` 下，文件名就是包名。

```
clay-pack.zip
  pack.json                （可选）{ "name": "...", "artStyle": "toon", "version": 1 }
  textures\*.png           文件名去掉扩展名 = 客户端资源名
  audio\*.wav / *.ogg      文件名去掉扩展名 = 客户端资源名
```

- 服务器会解压到 `packs\_cache\<包名>`，客户端通过 HTTP 逐文件下载；全部成功才替换本地缓存。
- `GET /packs` 列出包；`GET /packs/{pack}` 返回文件清单；`GET /packs/{pack}/{path}` 下载单个文件，支持 Range。
- 浏览器验证：`http://127.0.0.1:7778/packs`。
- `pack.json` 的 `artStyle` 会覆盖服务器的表现风格（`toon` / `neon` / `clay`）。
- 当前源码自带两个包：`clay-pack.zip`（默认，30 个文件）和 `neon-pack.zip`（18 个文件）。

---

## 打包与部署

```powershell
cd ".\Server"
.\打包.ps1 -SkipClient          # 只重打服务端：Windows zip + Linux 目录 + Linux tar.gz
.\打包.ps1                      # 连客户端 zip 一起打
.\打包.ps1 -SkipLinux           # 只打 Windows 服务端
```

- 同时更新 `发布\BallArenaServer\`、`BallArenaServer.zip`、`发布\BallArenaServer-linux-x64\`、`BallArenaServer-linux-x64.tar.gz`。
- 两个平台的包都带 `config/`、`packs/`、`ai/`、`ai/brains/*.py` 和文档；Linux 包还带 `README-linux.txt`、`run.sh`。
- Windows 服务端额外带 `runtime\python\`：官方 Python 3.13.17 64-bit embeddable（zip SHA256 校验后解压），服务器主机不需要安装 Python；许可证在 `runtime\python\LICENSE.txt`。来源与升级步骤见 `runtime\README.md`。Linux 包不带内置 Python。
- Windows 服务器部署：解压 `BallArenaServer.zip`，运行根目录的 `start-server.bat`（或 `启动服务器.bat`）；`runtime\python\` 随包保留，AI 日志会显示 `Python = ...\runtime\python\python.exe（...，发布包内置）`。
- Linux 服务器部署用 `BallArenaServer-linux-x64.tar.gz`：解压后 `chmod +x run.sh BallArena.Server`，服务器上装好 Python 3，再 `./run.sh`。不要只覆盖可执行文件，旧目录里缺少 `ai/` 或旧 `server.json` 缺少 `ai.brain` 都会让 AI 回退内置逻辑。
- 手动交叉发布 Linux 时注意加 `-p:InvariantGlobalization=true`，否则最小化 Linux 系统缺少 libicu 会启动失败。

---

## 验收与回归

### 真实客户端验收

先确保服务端 Debug 构建和客户端构建存在：

```powershell
cd ".\Server"
dotnet build src\BallArena.Server

# 2 个真实客户端，自动连接/准备，等待一局；默认使用 config/test.json
.\验收.ps1 -Clients 2 -Wait 90
```

脚本会启动 `bin\Debug\net8.0\BallArena.Server.exe`，再启动 `Build\BallArena.exe`（或发布目录中的客户端），把服务器和客户端流程日志打印出来。

### 模拟与协议回归

```powershell
cd ".\Server\src\BallArena.PhysTest"
dotnet run -c Release -- --proto
dotnet run -c Release -- --block
dotnet run -c Release -- --offer
dotnet run -c Release -- --rogue
dotnet run -c Release -- --collapse
dotnet run -c Release -- --ai 6 40
```

### 假客户端探针

`BallArena.Probe` 读取 `Proto.Version`（当前 4）；它适合验证大厅/开局/结算流程。它不参与 AI 决策，且读取消节奏较慢时会拖慢服务端广播，AI 行为演示请使用真实客户端。

---

## 已知边界

- **输入槽上限**：当前 `server.maxPlayers` 默认 24，但 `Lobby._pendingInput` / `_hasInput` 仍是 16 个槽位，第 17–24 个真人球（ballId ≥ 16）的 `INPUT` 不会被服务端应用；这需要后续改代码，不能只改配置解决。
- `reload` 立即应用 `match.autoStopWhenNoHumans`，其他对局参数请重启服务端。
- **端口**：监听端口在启动时绑定；改 `port` / `httpPort` 需要重启。
- **同步模型**：服务端权威模拟，没有客户端预测、回滚和延迟补偿；输入到画面要等快照往返。
- **网络边界**：文本行协议默认明文（裸 TCP / `ws://`）；资源包 HTTP 没有鉴权。公网暴露前需要自行加反向代理、TLS 和访问控制。
- **带宽**：当前 24×24 地图、`maxOrbs=1440`、`maxPlayers=24` 的默认配置会显著高于早期 16×16、260 球的配置；公网出口需要按实际房间人数和快照/经验球下发量做压测。
- **Linux**：Linux 发布包已随 `打包.ps1` 一起重打并包含 `ai/` 与新版配置；交叉发布在 Windows 上只能验证 ELF、tar 内容与配置完整性，实际 Python 3 子进程启动仍需在目标 Linux 机器上用日志复验。
- **外部 AI 依赖**：Windows 发布包自带 `runtime\python`（官方 Python 3.13.17 embeddable），主机没有系统 Python 也能运行外部大脑；Linux 包仍需要服务器安装 Python 3。发布包还需带 `ai/`、配置需带 `ai.brain`。`ai.python` 为默认 `python` 时优先用内置运行时，找不到时回退系统 `python` / `python3` / `py`；脚本缺失、旧配置没有 `ai.brain`、进程超时时回退内置 AI。启动日志会直接写明原因。
