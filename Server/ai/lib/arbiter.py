from __future__ import annotations


class Arbiter:
    """Veto first, then utility score, with a small commitment bonus."""

    @staticmethod
    def choose(proposals, prev_kind=None, prev_target=None):
        best = None
        best_key = None
        for p in proposals:
            if p is None:
                continue
            score = p.score
            if prev_kind and p.kind == prev_kind and p.target_id == prev_target:
                score += 0.12
            key = (1 if p.veto else 0, score)
            if best_key is None or key > best_key:
                best_key = key
                best = p
        return best
