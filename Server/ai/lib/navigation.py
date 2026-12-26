from __future__ import annotations

import heapq
import math

from .terrain import GameMap


class Navigation:
    __slots__ = ("gm",)

    def __init__(self, gm: GameMap):
        self.gm = gm

    def find_path(self, sx: float, sz: float, gx: float, gz: float,
                  avoid_warn: bool = True, max_nodes: int = 3200):
        """A* on the 1 m grid. Returns cell centers (excluding start), or None."""
        gm = self.gm
        start_cell = gm.cell_of(sx, sz)
        goal_cell = gm.cell_of(gx, gz)
        if not gm.walkable(*start_cell):
            start_cell = gm.nearest_walkable(*start_cell, 3) or start_cell
        if not gm.walkable(*goal_cell):
            near = gm.nearest_walkable(*goal_cell, 6)
            if near is None:
                return None
            goal_cell = near
        if start_cell == goal_cell:
            return [gm.center_of(*goal_cell)]

        cells = gm.cells
        s_idx = gm.idx(*start_cell)
        g_idx = gm.idx(*goal_cell)
        gx_goal, gz_goal = goal_cell

        gscore = {s_idx: 0.0}
        came = {}
        heap = []
        h0 = self._heuristic(start_cell[0], start_cell[1], gx_goal, gz_goal)
        heapq.heappush(heap, (h0, 0.0, s_idx))
        expansions = 0
        warn_cost = 4.0 if avoid_warn else 0.0
        found = False

        while heap:
            f, g, idx = heapq.heappop(heap)
            if g != gscore.get(idx):
                continue
            if idx == g_idx:
                found = True
                break
            expansions += 1
            if expansions > max_nodes:
                return None

            x = idx % cells
            z = idx // cells
            for dx, dz in ((1, 0), (-1, 0), (0, 1), (0, -1),
                           (1, 1), (1, -1), (-1, 1), (-1, -1)):
                nx, nz = x + dx, z + dz
                if not gm.in_bounds(nx, nz):
                    continue
                if not gm.walkable_step(x, z, nx, nz):
                    continue
                if dx and dz:
                    if not (gm.walkable(x + dx, z) and gm.walkable(x, z + dz)):
                        continue
                nidx = gm.idx(nx, nz)
                step = 1.41421356 if (dx and dz) else 1.0
                if gm.cell_is_warned(nx, nz):
                    step += warn_cost
                ng = g + step
                if ng >= gscore.get(nidx, 1e30):
                    continue
                gscore[nidx] = ng
                came[nidx] = idx
                nf = ng + self._heuristic(nx, nz, gx_goal, gz_goal)
                heapq.heappush(heap, (nf, ng, nidx))

        if not found:
            return None

        cells_path = []
        cur = g_idx
        while cur != s_idx:
            cx, cz = cur % cells, cur // cells
            cells_path.append(gm.center_of(cx, cz))
            cur = came.get(cur)
            if cur is None:
                return None
        cells_path.reverse()
        return cells_path

    @staticmethod
    def _heuristic(x: int, z: int, gx: int, gz: int) -> float:
        dx = abs(x - gx)
        dz = abs(z - gz)
        return (dx + dz) + (1.41421356 - 2.0) * min(dx, dz)

    def ray_clear(self, x0: float, z0: float, x1: float, z1: float,
                  radius: float = 0.42, allow_warn: bool = False) -> bool:
        """Conservative straight-line clearance used for local steering/path smoothing."""
        gm = self.gm
        dx, dz = x1 - x0, z1 - z0
        dist = math.hypot(dx, dz)
        if dist < 1e-4:
            return True
        steps = int(math.ceil(dist / 0.45))
        prev_h = None
        for k in range(1, steps + 1):
            t = k / steps
            x = x0 + dx * t
            z = z0 + dz * t
            # centre + four points around the ball footprint
            for ox, oz in ((0.0, 0.0), (radius, 0.0), (-radius, 0.0),
                           (0.0, radius), (0.0, -radius)):
                gx, gz = gm.cell_of(x + ox, z + oz)
                if not gm.walkable(gx, gz):
                    return False
                if not allow_warn and gm.cell_is_warned(gx, gz):
                    return False
                h = gm.ground(gx, gz)
                if prev_h is None:
                    prev_h = h
                elif h is not None and prev_h is not None:
                    if h - prev_h > 0.70 or prev_h - h > 1.5:
                        return False
            gxc, gzc = gm.cell_of(x, z)
            hc = gm.ground(gxc, gzc)
            if hc is not None:
                prev_h = hc
        return True
