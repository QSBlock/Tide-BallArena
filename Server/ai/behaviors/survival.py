from __future__ import annotations

import math

from .base import Behavior, Proposal


def _norm(dx, dz):
    d = math.hypot(dx, dz)
    if d < 1e-5:
        return 0.0, 0.0
    return dx / d, dz / d


class SurvivalBehavior(Behavior):
    name = "survival"

    def evaluate(self, a) -> Proposal | None:
        me = a.me
        if not me.get("alive", False):
            return None

        # 1) Standing on a warned/dead chunk: leave before it collapses.
        gx, gz = a.map.cell_of(me["x"], me["z"])
        ch = a.map.chunk_of(gx, gz)
        if ch < 0 or a.map.is_warn_chunk(ch) or a.map.is_dead_chunk(ch):
            safe = a.map.nearest_safe_cell(me["x"], me["z"], max_r=40)
            if safe is not None:
                return Proposal("escape_warn", 1200.0, point=safe, veto=True, ttl=1.0)

        # 2) Incoming shockwave fronts. Only a front that has not passed us matters.
        best = None
        for w in a.waves:
            if int(w.get("owner_id", -1)) == int(me["id"]):
                continue
            dy = abs(me["y"] - w["y"])
            tolerance = float(w.get("tolerance", 1.0)) + me["radius"] + 0.35
            if dy > tolerance:
                continue
            dx = me["x"] - w["x"]
            dz = me["z"] - w["z"]
            d = math.hypot(dx, dz)
            if d > w["max_radius"] + me["radius"] + 1.0:
                continue
            if w["radius"] > d + me["radius"] + 0.35:
                continue  # the front already passed this position
            speed = max(0.1, float(w.get("speed", 20.0)))
            t_hit = max(0.0, (d - w["radius"]) / speed)
            if t_hit > 1.45:
                continue
            ax, az = _norm(dx, dz)
            if ax == 0.0 and az == 0.0:
                ax, az = a.fallback_direction()
            score = 900.0 - t_hit * 220.0 + float(w.get("damage", 0.0)) * 0.6
            if score > (best.score if best else -1e9):
                best = Proposal("escape_wave", score, direction=(ax, az),
                                veto=True, ttl=0.35, note=f"wave@{t_hit:.2f}s")
        if best is not None:
            return best

        # 3) Enemy is in the air with slam armed / already slamming near us.
        for b in a.balls:
            if not b.get("alive") or b.get("id") == me["id"]:
                continue
            airborne_threat = b.get("slamming") or (b.get("slam_armed") and not b.get("grounded"))
            if not airborne_threat:
                continue
            dx = me["x"] - b["x"]
            dz = me["z"] - b["z"]
            d = math.hypot(dx, dz)
            threat_r = float(a.me.get("stats", {}).get("slam_radius", 4.0)) + 1.5
            if d > threat_r:
                continue
            ax, az = _norm(dx, dz)
            if ax == 0.0 and az == 0.0:
                ax, az = a.fallback_direction()
            score = 650.0 - d * 35.0
            if best is None or score > best.score:
                best = Proposal("escape_slam", score, direction=(ax, az),
                                veto=True, ttl=0.35, note=f"slam@{d:.1f}m")
        return best
