from __future__ import annotations

import math

from .base import Behavior, Proposal


class RoamBehavior(Behavior):
    name = "roam"

    def evaluate(self, a) -> Proposal | None:
        if not a.me.get("alive", False):
            return None
        # Deterministic pseudo-random heading per bot, changing every few seconds.
        seed = int(a.me.get("id", 0)) * 1.618 + a.time * 0.37
        ang = (seed % (2.0 * math.pi))
        dx, dz = math.cos(ang), math.sin(ang)
        px, pz = a.me["x"] + dx * 9.0, a.me["z"] + dz * 9.0
        gx, gz = a.map.cell_of(px, pz)
        if not a.map.walkable(gx, gz):
            cell = a.map.nearest_walkable(gx, gz, 5)
            if cell is None:
                return None
            px, pz = a.map.center_of(*cell)
        score = 0.05 * float(a.traits.get("caution", 0.5))
        return Proposal("roam", score, point=(px, pz), ttl=0.8, note="fallback")
