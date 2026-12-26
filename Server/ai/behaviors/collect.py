from __future__ import annotations

import math

from .base import Behavior, Proposal


class CollectBehavior(Behavior):
    name = "collect"

    def evaluate(self, a) -> Proposal | None:
        if not a.me.get("alive", False) or not a.orbs:
            return None
        greed = float(a.traits.get("greed", 0.6))
        best = None
        for orb in a.orbs:
            if a.is_ignored("pickup", orb["id"]):
                continue
            gx, gz = a.map.cell_of(orb["x"], orb["z"])
            if a.map.cell_is_warned(gx, gz) or not a.map.walkable(gx, gz):
                continue
            dist = math.hypot(orb["x"] - a.me["x"], orb["z"] - a.me["z"])
            if dist > 55.0 and not orb.get("big"):
                continue
            if float(orb.get("ttl", 99.0)) < 1.5 and dist > 4.0:
                continue
            value = float(orb.get("xp", 2.0))
            value_score = 0.8 + 0.22 * value + (0.55 if orb.get("big") else 0.0)
            score = value_score / (1.0 + dist / 8.0)
            # Don't run through a collapsing warning ring for a small orb.
            if a.map.is_warn_at(orb["x"], orb["z"]):
                score *= 0.25
            if a.prev_kind == "collect" and a.prev_target == orb["id"]:
                score *= 1.12
            score *= (.28 + .62 * greed)
            if a.glob.get("alive",99) <= 3:
                score *= .32
            if a.me.get("heal_on_pickup_chance") and a.me["hp"] < .55*a.me["max_hp"]:
                score *= 1.45
            if best is None or score > best.score:
                best = Proposal("collect", score, target_id=orb["id"],
                                target_kind="pickup", point=(orb["x"], orb["z"]),
                                ttl=0.6, note=f"xp={value:.1f} d={dist:.1f}")
        return best
