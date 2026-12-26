from __future__ import annotations

import math

from .base import Behavior, Proposal


class CombatBehavior(Behavior):
    name = "combat"

    def evaluate(self, a) -> Proposal | None:
        me = a.me
        if not me.get("alive", False):
            return None
        aggression = float(a.traits.get("aggression", 0.5))
        caution = float(a.traits.get("caution", 0.5))
        my_hp = max(0.0, me["hp"]) / max(1.0, me["max_hp"])
        engage_range = 8.0 + 32.0 * aggression
        if my_hp < 0.32:
            engage_range *= 0.6 + 0.4 * (1.0 - caution)

        # Battle-royale endgame: with 3 or fewer alive, hunting the nearest
        # survivor must outrank farming orbs, otherwise two passive brains
        # can collect forever and stall the match.
        alive = int(a.glob.get("alive", 99))
        endgame = alive <= 3
        if endgame:
            engage_range = max(engage_range, 1000.0)

        best = None
        for b in a.balls:
            if not b.get("alive") or b.get("id") == me.get("id"):
                continue
            if a.is_ignored("ball", b["id"]):
                continue
            d = math.hypot(b["x"] - me["x"], b["z"] - me["z"])
            if d > engage_range:
                continue
            hp_ratio = max(0.0, b["hp"]) / max(1.0, b["max_hp"])
            gx, gz = a.map.cell_of(b["x"], b["z"])
            risky_ground = a.map.cell_is_warned(gx, gz)
            value = 1.0 + 0.65 * (1.0 - hp_ratio)
            if b.get("recover", 0.0) > 0.1 or b.get("slamming"):
                value *= 1.15
            # Long-range decay is deliberately gentle: balanced/hunter brains
            # should actively close distance instead of waiting for a meeting.
            score = aggression * value * 1.45 / (1.0 + d / 24.0)
            score *= 0.35 + 0.65 * my_hp
            if risky_ground:
                score *= 0.55
            if my_hp < 0.32 and hp_ratio > 0.55:
                score *= 0.35
            # Reassess a difficult vertical chase instead of circling under a ledge.
            gap = abs(b["y"] - me["y"])
            if gap > 2.2:
                score *= 0.46 if d < 7 else 0.72
            if d < 5 and gap < 1.6 and my_hp >= .32:
                score += .45 + .25 * aggression
            if endgame:
                score = max(score, (3.2 + .6 * (3 - alive)) / (1 + d / 55 + gap / 8))
            if (a.prev_kind == "combat" and a.prev_target == b["id"]
                    and a.time - a.prev_mode_since > 6 and (gap > 2.2 or d > 14) and not endgame):
                score *= .42
            if a.prev_kind == "combat" and a.prev_target == b["id"]:
                score *= 1.12
            if best is None or score > best.score:
                best = Proposal("combat", score, target_id=b["id"],
                                target_kind="ball", point=(b["x"], b["z"]),
                                ttl=0.45, note=f"hp={hp_ratio:.2f} d={d:.1f}")
        return best
