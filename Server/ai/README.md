# 外部 AI 大脑（Python）

服务端配置 `ai.brain` 是权重表：

```jsonc
"ai": {
  "brain": {
    "hunter": 0.3,
    "collector": 0.4,
    "balanced": 0.3
  }
}
```

- 每颗 AI 球在开局时独立抽一次；一个球一个 Python 进程，同名大脑也会各起一个进程。
- 键名对应 `ai/brains/<name>.py`；`builtin` 是服务端内置 `BotThink`。
- 权重自动归一化，0/负数忽略；脚本缺失、ready 超时或运行中长时间无动作时，该球本局回退 `builtin`。
- 服务端启动日志会打印 `外部 AI：已启用 / 未启用 / 找不到 Python 3 / 缺少大脑脚本`。Windows 发布包内置 Python 3.13.17（`runtime\python\python.exe`），`ai.python` 为默认 `python` 时优先使用它，主机不需要安装 Python；显式写成路径或 `python3` 时先尊重配置，失败后再回退内置运行时与系统 `python` / `python3` / `py`。Linux 包依赖系统 Python 3。
- 开局日志里的 `AI 大脑启动：外部进程 N 个` 是外部大脑是否真正启用的直接证据（N 应为 AI 球数）；随后每颗球会打印 `已就绪` 和 `开始控制`。
- 部署时 `ai/` 目录必须和可执行文件一起发布，且 `server.json` 要保留 `ai.brain` 权重表；只替换二进制或沿用旧配置会全部走内置 AI。

## 消息协议

服务端 → Python（stdin，每行一个 JSON）：

- `{"type":"init", ...}`：规则常量、动作表、`rules.map.b64`（MapBlob）。
- `{"type":"obs", "seq":N, ...}`：当前帧状态、球、经验点、冲击波、预警/已塌区块位图、事件；`self` 额外带 `extra_jumps`、`air_jumps_left`、`skill_unlocked`、`skill_cd`、`lifesteal`、`heal_on_pickup_chance/amount`；`offers` 为当前升级三选一（含 `id/name/desc/tree/requires/color/effects`），`offer_remaining` 为剩余选择秒数。
- `{"type":"end"}`：对局结束。

Python → 服务端（stdout，每行一个 JSON）：

- `{"type":"ready"}`：初始化完成。
- `{"type":"act", "seq":N, "move":[x,z], "press":["jump"], "pick":null}`：对应观察帧的动作。`press` 可用 `jump` / `slam` / `dash` / `skill`（`skill` 也接受 `r`）；`pick` 为 `offers` 的下标（0 起），无选卡时为 `null`。
- 日志、调试、异常信息走 stderr；stdout 只放协议 JSON。
- 外部大脑拿到 `skill_unlocked=true` 且 `skill_cd<=0` 时会在贴近目标时按 R；有 `extra_jumps/air_jumps_left` 时先消耗二段跳，耗尽后再下砸；面对 `offers` 时按 `aggression/greed/caution` 加权选择一张卡。

## 新增一个大脑

在 `ai/brains/` 下新建脚本：

```python
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from ai.lib.app import run_brain

if __name__ == "__main__":
    run_brain("my_brain", {
        "aggression": 0.6,
        "greed": 0.6,
        "caution": 0.5,
    })
```

然后在 `server.json` 的 `ai.brain` 里增加 `"my_brain": 0.1`。

## 结构

- `lib/app.py`：stdin/stdout JSONL 主循环。
- `lib/agent.py`：观察解释、行为提案仲裁、路径规划、安全转向、跳跃/下砸/冲刺、二段跳、R 技能与选卡效用评分。
- `lib/terrain.py`：MapBlob 解码、危险区块、安全点 BFS。
- `lib/navigation.py`：1m 格网 A*、直线可通行检查。
- `behaviors/`：生存、收集、战斗、站位、游走。
- `lib/arbiter.py`：veto + utility + 目标迟滞。

## 调试环境变量

- `BALLARENA_AI_DEBUG=1`：模式切换日志（stderr）。
- `BALLARENA_AI_TRACE_DIR=<目录>`：逐帧轨迹 `ai-<ball>-<brain>.log`。
- `BALLARENA_AI_PERF=1`：每 3 秒输出决策平均/最大耗时（stderr）。
- 服务端 `BALLARENA_AI_DIAG=1`：观察发送间隔与构造耗时日志。
