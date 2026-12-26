import math
from .base import Behavior, Proposal


class ShrineBehavior(Behavior):
    name = "shrine"

    def evaluate(self, a):
        me = a.me
        hp = me["hp"] / max(1, me["max_hp"])
        best = None
        for s in a.shrines:
            x, z = s["x"], s["z"]
            key = a.map.chunk_of(*a.map.cell_of(x, z))
            if a.is_ignored("shrine", key) or a.map.is_warn_at(x, z):
                continue
            distance = math.hypot(me["x"]-x, me["z"]-z)
            if distance > 54:
                continue
            own = s["holder"] == me["id"]
            near = sum(1 for b in a.balls if b.get("alive") and
                       math.hypot(b["x"]-x, b["z"]-z) < 7)
            utility = 1.2 + (.32 if s["sun"] else .95*(1-hp))
            utility += .35*a.traits["greed"]
            score = utility / (1 + distance/17 + near*(1.05-hp*.65))
            if own:
                score += .85
            if a.glob.get("alive", 99) <= 3 and not own:
                score *= .45
            if not best or score > best.score:
                best = Proposal("shrine", score, key, "shrine", (x,z))
        return best
