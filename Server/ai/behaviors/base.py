from __future__ import annotations

from dataclasses import dataclass


@dataclass(slots=True)
class Proposal:
    kind: str
    score: float
    target_id: int | None = None
    target_kind: str | None = None
    point: tuple[float, float] | None = None
    direction: tuple[float, float] | None = None
    veto: bool = False
    ttl: float = 0.5
    note: str = ""


class Behavior:
    name = "behavior"

    def evaluate(self, agent) -> Proposal | None:  # pragma: no cover - interface
        raise NotImplementedError
