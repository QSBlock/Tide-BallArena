from __future__ import annotations

from .base import Behavior, Proposal


class PositioningBehavior(Behavior):
    name = "positioning"

    def evaluate(self, a) -> Proposal | None:
        if not a.me.get("alive", False):
            return None
        point = a.safe_center()
        if point is None:
            return None
        # Low priority fallback: stay in safe open ground when nothing better exists.
        score = 0.14 * float(a.traits.get("caution", 0.5))
        return Proposal("position", score, point=point, ttl=1.0, note="safe-center")
