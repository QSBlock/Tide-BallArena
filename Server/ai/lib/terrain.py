"""Static map decoding + dynamic chunk state for the Python brains.

The server sends the same MapBlob used by the Unity client:
  header: 2 bytes (chunk cols, cells per chunk)
  cell:   4 bytes (uint16 height quantized 0.01 m with bias 1000, flags, pillar*10)
"""
from __future__ import annotations

import base64
import math
import struct
from array import array


class GameMap:
    __slots__ = (
        "cols", "rows", "cells", "cpc", "cells_per_chunk", "half", "size",
        "height", "flags", "pillar", "warn_bits", "dead_bits", "chunk_count",
    )

    def __init__(self, info: dict):
        raw = base64.b64decode(info["b64"])
        self.cols = int(info.get("cols") or raw[0])
        self.rows = self.cols
        self.cpc = int(info.get("cells_per_chunk") or raw[1])
        self.cells_per_chunk = self.cpc
        self.cells = int(info.get("cells") or (self.cols * self.cpc))
        self.half = self.cells * 0.5
        self.size = self.cells
        self.chunk_count = int(info.get("chunk_count") or (self.cols * self.rows))

        n = self.cells * self.cells
        heights = array("f",[math.nan]) * n
        flags = bytearray(n)
        pillar = array("f",[0.0]) * n
        body = raw[2:]
        for i, (q, fl, pq) in enumerate(struct.iter_unpack("<HBB", body)):
            if i >= n:
                break
            heights[i] = math.nan if q == 0 or fl & 1 else (q - 1000) / 100.0
            flags[i] = fl
            pillar[i] = (pq * 0.1) if (fl & 4) else 0.0
        self.height = heights
        self.flags = flags
        self.pillar = pillar
        self.warn_bits = b""
        self.dead_bits = b""

    # ------------------------------------------------------------------ hazards
    def update_hazards(self, hazards: dict):
        self.warn_bits = self._mask_bytes(hazards.get("warn_mask", ""))
        self.dead_bits = self._mask_bytes(hazards.get("dead_mask", ""))

    def _mask_bytes(self, encoded: str) -> bytes:
        if not encoded:
            return b""
        return base64.b64decode(encoded)

    @staticmethod
    def _bit(bits: bytes, i: int) -> bool:
        return bool(bits) and i >= 0 and (i >> 3) < len(bits) and ((bits[i >> 3] >> (i & 7)) & 1) != 0

    def chunk_of(self, gx: int, gz: int) -> int:
        if gx < 0 or gz < 0 or gx >= self.cells or gz >= self.cells:
            return -1
        return (gz // self.cpc) * self.cols + (gx // self.cpc)

    def is_dead_chunk(self, ch: int) -> bool:
        return self._bit(self.dead_bits, ch)

    def is_warn_chunk(self, ch: int) -> bool:
        return self._bit(self.warn_bits, ch)

    def cell_is_dead(self, gx: int, gz: int) -> bool:
        ch = self.chunk_of(gx, gz)
        return ch < 0 or self._bit(self.dead_bits, ch)

    def cell_is_warned(self, gx: int, gz: int) -> bool:
        ch = self.chunk_of(gx, gz)
        return ch >= 0 and self._bit(self.warn_bits, ch)

    def is_warn_at(self, x: float, z: float) -> bool:
        gx, gz = self.cell_of(x, z)
        return self.cell_is_warned(gx, gz)

    # ------------------------------------------------------------------ cells
    def in_bounds(self, gx: int, gz: int) -> bool:
        return 0 <= gx < self.cells and 0 <= gz < self.cells

    def cell_of(self, x: float, z: float) -> tuple[int, int]:
        return int(math.floor(x + self.half)), int(math.floor(z + self.half))

    def center_of(self, gx: int, gz: int) -> tuple[float, float]:
        return gx + 0.5 - self.half, gz + 0.5 - self.half

    def idx(self, gx: int, gz: int) -> int:
        return gz * self.cells + gx

    def ground(self, gx: int, gz: int):
        if not self.in_bounds(gx, gz):
            return None
        i = self.idx(gx, gz)
        h = self.height[i]
        if math.isnan(h) or self._bit(self.dead_bits, self.chunk_of(gx, gz)):
            return None
        return h

    def obstacle(self, gx: int, gz: int) -> bool:
        if not self.in_bounds(gx, gz):
            return True
        f = self.flags[self.idx(gx, gz)]
        return bool(f & 6)  # wall or pillar

    def walkable(self, gx: int, gz: int) -> bool:
        if not self.in_bounds(gx, gz):
            return False
        i = self.idx(gx, gz)
        if math.isnan(self.height[i]):
            return False
        if self._bit(self.dead_bits, self.chunk_of(gx, gz)):
            return False
        if self.flags[i] & 6:  # wall / pillar block the walk graph
            return False
        return True

    def walkable_step(self, gx1: int, gz1: int, gx2: int, gz2: int) -> bool:
        if not self.walkable(gx1, gz1) or not self.walkable(gx2, gz2):
            return False
        h1 = self.ground(gx1, gz1)
        h2 = self.ground(gx2, gz2)
        if h1 is None or h2 is None:
            return False
        # Ball can climb ~0.65 m steps; larger drops are allowed only a little in the planner.
        if h2 - h1 > 0.70 or h1 - h2 > 1.5:
            return False
        return True

    def nearest_walkable(self, gx: int, gz: int, max_r: int = 8):
        if self.walkable(gx, gz):
            return gx, gz
        for r in range(1, max_r + 1):
            for dz in range(-r, r + 1):
                for dx in range(-r, r + 1):
                    if max(abs(dx), abs(dz)) != r:
                        continue
                    nx, nz = gx + dx, gz + dz
                    if self.walkable(nx, nz):
                        return nx, nz
        return None

    def nearest_safe_cell(self, x: float, z: float, max_r: int = 28):
        """BFS to the nearest walkable cell outside warned/dead chunks."""
        start = self.cell_of(x, z)
        if not self.in_bounds(*start):
            return None
        if self.walkable(*start) and not self.cell_is_warned(*start):
            return self.center_of(*start)
        from collections import deque
        q = deque([(start, 0)])
        seen = {start}
        while q:
            (gx, gz), d = q.popleft()
            if d > max_r:
                continue
            for dx, dz in ((1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)):
                n = (gx + dx, gz + dz)
                if n in seen:
                    continue
                if not self.walkable(*n):
                    continue
                if not self.cell_is_warned(*n):
                    return self.center_of(*n)
                # BFS uses step validity only for the safety exit path.
                if abs(dx) == 1 and abs(dz) == 1:
                    if not self.walkable(gx + dx, gz) and not self.walkable(gx, gz + dz):
                        continue
                seen.add(n)
                q.append((n, d + 1))
        return None
