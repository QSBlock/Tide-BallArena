from __future__ import annotations

import json
import os
import sys
import time

from .agent import BrainAgent

PERF = os.environ.get("BALLARENA_AI_PERF", "") == "1"


def read_message():
    line = sys.stdin.buffer.readline()
    if not line:
        return None
    return json.loads(line.decode("utf-8"))


def write_message(obj):
    data = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    sys.stdout.buffer.write(data + b"\n")
    sys.stdout.buffer.flush()


def run_brain(name: str, traits: dict | None = None):
    """Entry point used by every ai/brains/*.py file."""
    init = read_message()
    if not init or init.get("type") != "init":
        print(f"[{name}] expected init as first message", file=sys.stderr, flush=True)
        return 2

    agent = BrainAgent(init, traits)
    write_message({"v": 1, "type": "ready"})

    perf_last = time.monotonic()
    perf_n = 0
    perf_total = 0.0
    perf_max = 0.0
    perf_gaps = 0
    last_seq = None

    while True:
        msg = read_message()
        if msg is None:
            break
        if msg.get("type") == "end":
            break
        if msg.get("type") != "obs":
            continue
        seq = msg.get("seq", 0)
        if last_seq is not None and seq > last_seq + 1:
            perf_gaps += seq - last_seq - 1
        last_seq = seq
        t0 = time.perf_counter()
        try:
            agent.observe(msg)
            action = agent.decide()
        except Exception as exc:  # keep protocol alive and let the server fall back by TTL
            print(f"[{name}] decision error: {type(exc).__name__}: {exc}", file=sys.stderr, flush=True)
            if os.environ.get("BALLARENA_AI_DEBUG") == "1":
                import traceback
                traceback.print_exc(file=sys.stderr)
            continue
        dt = time.perf_counter() - t0
        perf_n += 1
        perf_total += dt
        if dt > perf_max:
            perf_max = dt
        if PERF and time.monotonic() - perf_last >= 3.0:
            print(
                f"[perf] obs={perf_n} avg={perf_total / max(1, perf_n) * 1000:.1f}ms "
                f"max={perf_max * 1000:.1f}ms gaps={perf_gaps}",
                file=sys.stderr, flush=True,
            )
            perf_last = time.monotonic()
            perf_n = 0
            perf_total = 0.0
            perf_max = 0.0
        action["v"] = 1
        action["type"] = "act"
        action["seq"] = seq
        write_message(action)
    return 0
