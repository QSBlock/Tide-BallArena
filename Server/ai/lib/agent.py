from __future__ import annotations

import math
import os
import sys

from .arbiter import Arbiter
from .terrain import GameMap
from .navigation import Navigation
from ..behaviors.survival import SurvivalBehavior
from ..behaviors.shrine import ShrineBehavior
from ..behaviors.collect import CollectBehavior
from ..behaviors.combat import CombatBehavior
from ..behaviors.positioning import PositioningBehavior
from ..behaviors.roam import RoamBehavior


DEBUG = os.environ.get("BALLARENA_AI_DEBUG", "") == "1"
TRACE_DIR = os.environ.get("BALLARENA_AI_TRACE_DIR", "")


class BrainAgent:
    """One brain instance = one player-like controller.

    Reads the full authoritative observation, selects a goal with behavior
    proposals, navigates on the grid and emits semantic action keys.
    """

    def __init__(self, init: dict, traits: dict | None = None):
        self.rules = init.get("rules", {})
        self.traits = {
            "aggression": 0.5,
            "greed": 0.6,
            "caution": 0.5,
        }
        if traits:
            self.traits.update(traits)
        self.brain_name = init.get("brain", "")
        self.ball_id = int(init.get("ball_id", -1))

        self.map = GameMap(self.rules.get("map", {}))
        self.nav = Navigation(self.map)
        self.behaviors = [
            SurvivalBehavior(),
            ShrineBehavior(),
            CollectBehavior(),
            CombatBehavior(),
            PositioningBehavior(),
            RoamBehavior(),
        ]

        self.me = {}
        self.balls = []
        self.shrines = []
        self.orbs = []
        self.waves = []
        self.offers = []
        self.offer_remaining = 0.0
        self.glob = {}
        self.time = 0.0
        self.tick = 0
        self.prev_kind = None
        self.prev_target = None
        self.prev_mode_since = 0.0

        self.path = None
        self.path_goal = None
        self.path_time = -99.0
        self.path_kind = None
        self.path_target = None

        self.last_jump = -99.0
        self.last_slam = -99.0
        self.last_dash = -99.0
        self.last_skill = -99.0
        self.last_pick = -99.0
        self.last_pos = None
        self.last_move_time = 0.0
        self.stuck_until = 0.0
        self.stuck_side = 1.0

        self._safe_center = None
        self._safe_center_time = -99.0
        self._ignored_orbs = {}
        self._ignored_balls = {}
        self._ignored_shrines = {}

        self._trace = None
        if TRACE_DIR:
            try:
                os.makedirs(TRACE_DIR, exist_ok=True)
                path = os.path.join(TRACE_DIR, f"ai-{self.ball_id}-{self.brain_name}.log")
                self._trace = open(path, "a", encoding="utf-8", buffering=1)
                self._trace.write(
                    f"INIT brain={self.brain_name} ball={self.ball_id} traits={self.traits} "
                    f"cells={self.map.cells} cols={self.map.cols}\n"
                )
            except Exception as exc:
                print(f"[{self.brain_name}] trace open failed: {exc}", file=sys.stderr, flush=True)
                self._trace = None

    # ------------------------------------------------------------------ input
    def observe(self, obs: dict):
        self.shrines = obs.get("shrines", [])
        self.me = obs.get("self", {})
        self.balls = obs.get("balls", [])
        self.orbs = obs.get("orbs", [])
        self.waves = obs.get("waves", [])
        self.offers = obs.get("offers", []) or []
        self.offer_remaining = float(obs.get("offer_remaining", 0.0))
        self.glob = obs.get("global", {})
        self.time = float(self.glob.get("time", obs.get("time", 0.0)))
        self.tick = int(self.glob.get("tick", 0))
        self.map.update_hazards(obs.get("hazards", {}))

    # ------------------------------------------------------------------ helpers
    def fallback_direction(self):
        p = self.safe_center()
        if p is not None:
            dx, dz = p[0] - self.me["x"], p[1] - self.me["z"]
            d = math.hypot(dx, dz)
            if d > 1e-3:
                return dx / d, dz / d
        a = (int(self.me.get("id", 0)) * 2.399 + self.time * 0.31) % (2 * math.pi)
        return math.cos(a), math.sin(a)

    def safe_center(self):
        now = self.time
        if self._safe_center is not None and now - self._safe_center_time < 1.0:
            sx, sz = self._safe_center
            if not self.map.is_warn_at(sx, sz):
                return self._safe_center
        pt = self.map.nearest_safe_cell(0.0, 0.0, max_r=80)
        if pt is None:
            pt = self.map.nearest_safe_cell(self.me.get("x", 0.0), self.me.get("z", 0.0), max_r=80)
        self._safe_center = pt
        self._safe_center_time = now
        return pt

    def _current_warned(self) -> bool:
        return self.map.is_warn_at(self.me["x"], self.me["z"])

    def is_ignored(self, kind: str, target_id) -> bool:
        table = self._ignored_orbs if kind == "pickup" else (self._ignored_shrines if kind=="shrine" else self._ignored_balls)
        until = table.get(target_id)
        if until is None:
            return False
        if until > self.time:
            return True
        table.pop(target_id, None)
        return False

    def _ignore(self, kind: str, target_id, seconds: float = 2.5):
        if target_id is None:
            return
        table = self._ignored_orbs if kind == "pickup" else (self._ignored_shrines if kind=="shrine" else self._ignored_balls)
        table[target_id] = self.time + seconds

    # ------------------------------------------------------------------ decisions
    def decide(self) -> dict:
        if not self.me or not self.me.get("alive", False):
            return {"move": [0.0, 0.0], "press": [], "pick": None}

        proposals = [b.evaluate(self) for b in self.behaviors]
        choice = Arbiter.choose(proposals, self.prev_kind, self.prev_target)
        if choice is None:
            choice_kind, choice_target = "idle", None
            desired = (0.0, 0.0)
            press = []
        else:
            choice_kind, choice_target = choice.kind, choice.target_id
            if choice.kind != self.prev_kind or choice.target_id != self.prev_target:
                self.prev_mode_since = self.time
            self._maybe_log_choice(choice)
            raw_desired = self._direction_for(choice)
            desired = (0.0, 0.0) if raw_desired is None else self._steer(raw_desired)
            if choice.kind == "shrine" and math.dist(choice.point, (self.me["x"], self.me["z"])) < 2.5:
                # Counter the current velocity, then let drag finish the stop.
                vx,vz = self.me["vx"],self.me["vz"]
                desired = (-vx,-vz) if math.hypot(vx,vz)>2 else (0.,0.)
            press = [] if raw_desired is None else self._actions_for(choice, desired)

        # Safety fallback: if steering was aborted, hold still rather than run blind.
        if desired is None:
            desired = (0.0, 0.0)

        mx, mz = desired
        if abs(mx) + abs(mz) > 1e-7:
            d = math.hypot(mx, mz)
            if d > 1e-7:
                mx, mz = mx / d, mz / d
        else:
            mx = mz = 0.0

        self.prev_kind, self.prev_target = choice_kind, choice_target
        self._stuck_check((mx, mz), press)
        pick = self._choose_pick()
        if self._trace is not None:
            gx, gz = self.map.cell_of(self.me.get("x", 0.0), self.me.get("z", 0.0))
            ch = self.map.chunk_of(gx, gz)
            self._trace.write(
                f"t={self.time:.2f} mode={choice_kind} target={choice_target} "
                f"pos=({self.me.get('x', 0):.2f},{self.me.get('y', 0):.2f},{self.me.get('z', 0):.2f}) "
                f"vel=({self.me.get('vx', 0):.2f},{self.me.get('vy', 0):.2f},{self.me.get('vz', 0):.2f}) "
                f"hp={self.me.get('hp', 0):.1f} grounded={self.me.get('grounded')} "
                f"hover={self.me.get('hovering')} slam={self.me.get('slamming')} arm={self.me.get('slam_armed')} "
                f"recover={self.me.get('recover', 0):.2f} warn={self.map.is_warn_chunk(ch)} "
                f"move=({mx:.2f},{mz:.2f}) press={press} pick={pick} "
                f"path={len(self.path) if self.path else 0}\n"
            )
        return {"move": [round(mx, 4), round(mz, 4)], "press": press, "pick": pick}

    def _choose_pick(self):
        """Choose one offered card by a small trait-weighted utility score.

        The server only offers cards whose prerequisites / stack caps are valid,
        so this layer only needs to rank: damage cards for hunters, economy and
        healing for collectors, survivability / mobility for cautious brains.
        """
        if not self.offers or self.time - self.last_pick < 0.20:
            return None
        aggression = float(self.traits.get("aggression", 0.5))
        greed = float(self.traits.get("greed", 0.6))
        caution = float(self.traits.get("caution", 0.5))
        best_index = 0
        best_score = float("-inf")
        for i, card in enumerate(self.offers):
            score = 0.05
            for eff in card.get("effects", []) or []:
                stat = str(eff.get("stat", ""))
                try:
                    value = float(eff.get("value", 0.0))
                except (TypeError, ValueError):
                    continue
                if stat in ("DamageTaken", "DashCooldown"):
                    value = -value
                if stat == "MoveDrag":
                    value = abs(value) * 0.35
                    weight = 0.6
                elif stat in ("Damage", "SlamMaxDamage", "ContactDamage", "SlamRadius",
                              "Knockback", "SlamExpandSpeed", "SlamHeightTolerance"):
                    weight = 0.55 + 0.55 * aggression
                elif stat in ("XpGain", "PickupRadius"):
                    weight = 0.65 + 0.55 * greed
                elif stat in ("MaxHealth", "BallScale"):
                    weight = 0.55 + 0.45 * caution
                elif stat == "Lifesteal":
                    weight = 0.70 + 0.55 * caution
                elif stat == "ExtraJumps":
                    weight = 0.75 + 0.55 * caution
                elif stat == "SkillUnlock":
                    weight = 0 if self.me.get("skill_unlocked") else .8+.65*aggression
                elif stat in ("DashGuard", "LastStand"):
                    weight = .45 + caution
                elif stat in ("OrbCharge", "SlamRefund"):
                    weight = .55 + aggression*.45
                elif stat == "HealOnPickupChance":
                    weight = 0.55 + 0.50 * caution
                elif stat == "HealOnPickupAmount":
                    weight = 0.08 * (0.55 + 0.50 * caution)
                elif stat in ("DashSpeed",):
                    weight = 0.45 + 0.45 * greed
                else:
                    weight = 0.50
                score += value * weight

            if card.get("requires"):
                score += .13
            if self.me["hp"] < .4*self.me["max_hp"] and any(
                    e["stat"] in ("MaxHealth","Lifesteal","LastStand") for e in card["effects"]):
                score += .34
            color = str(card.get("color", "")).lower()
            if color == "gold":
                score += 0.30
            elif color == "purple":
                score += 0.10
            if score > best_score:
                best_score = score
                best_index = i

        if best_score == float("-inf"):
            return None
        self.last_pick = self.time
        return best_index

    def _maybe_log_choice(self, choice):
        if os.environ.get("BALLARENA_AI_DEBUG", "") != "1":
            return
        if (choice.kind, choice.target_id) != (self.prev_kind, self.prev_target):
            print(
                f"MODE {self.time:.2f} id={self.me.get('id')} {choice.kind} "
                f"target={choice.target_id} score={choice.score:.2f} {choice.note}",
                file=sys.stderr, flush=True,
            )

    def _direction_for(self, p) -> tuple[float, float]:
        if p.direction is not None:
            dx, dz = p.direction
            if dx or dz:
                return dx, dz
        if p.point is None:
            return 0.0, 0.0

        gx, gz = p.point
        self._refresh_path(p)
        if self.path is None and p.kind in ("collect", "combat", "shrine"):
            # No walkable route (island/gap/too far): stop chasing and try another target.
            self._ignore(p.target_kind or ("pickup" if p.kind == "collect" else "ball"),
                         p.target_id)
            self.prev_target = None
            return None
        if self.path:
            # remove passed waypoints
            while self.path and math.hypot(self.path[0][0] - self.me["x"], self.path[0][1] - self.me["z"]) < 0.65:
                self.path.pop(0)
        if self.path:
            cur_warn = self._current_warned()
            max_k = min(len(self.path), 6)
            target = self.path[0]
            for k in range(max_k - 1, -1, -1):
                wx, wz = self.path[k]
                if self.nav.ray_clear(self.me["x"], self.me["z"], wx, wz, radius=0.40, allow_warn=cur_warn):
                    target = self.path[k]
                    break
            dx, dz = target[0] - self.me["x"], target[1] - self.me["z"]
        else:
            dx, dz = gx - self.me["x"], gz - self.me["z"]
        d = math.hypot(dx, dz)
        if d < 0.25:
            return 0.0, 0.0
        return dx / d, dz / d

    def _refresh_path(self, p):
        if p.point is None:
            self.path = None
            return
        goal = (float(p.point[0]), float(p.point[1]))
        now = self.time
        kind = p.kind
        target = p.target_id
        replan_after = 0.30
        if kind == "collect":
            replan_after = 0.45
        elif kind.startswith("escape"):
            replan_after = 0.22
        moved = False
        if self.path_goal is not None:
            moved = math.hypot(goal[0] - self.path_goal[0], goal[1] - self.path_goal[1]) > 1.6
        if (self.path is None or now - self.path_time >= replan_after or moved
                or kind != self.path_kind or target != self.path_target):
            # 直线能走就不做 A*；大图 23 个进程时这是最大的 CPU 节省点。
            if self.nav.ray_clear(self.me["x"], self.me["z"], goal[0], goal[1],
                                  radius=0.40, allow_warn=False):
                self.path = [goal]
            else:
                self.path = self.nav.find_path(self.me["x"], self.me["z"], goal[0], goal[1],
                                               avoid_warn=True, max_nodes=3400)
            self.path_goal = goal
            self.path_time = now
            self.path_kind = kind
            self.path_target = target

    # ------------------------------------------------------------------ low-level steering
    def _steer(self, desired):
        dx, dz = desired
        if abs(dx) + abs(dz) < 1e-6:
            return (0.0, 0.0)
        cur_warn = self._current_warned()
        vx = float(self.me.get("vx", 0.0))
        vz = float(self.me.get("vz", 0.0))
        speed = math.hypot(vx, vz)

        # Inertia brake: if the current velocity is carrying us toward a hole/wall,
        # spend this decision counter-acting it instead of turning the input.
        if speed > 0.9:
            drag = float(self.me.get("stats", {}).get("drag", 1.2)) or 1.2
            brake_reach = min(15.0, speed / max(0.4, drag) * 1.15 + 1.2)
            free, _ = self._ray_profile(vx / speed, vz / speed, brake_reach, cur_warn)
            if free < brake_reach - 0.55:
                return -vx / speed, -vz / speed

        base = math.atan2(dx, dz)
        lookahead = min(12.0, max(4.0, 2.0 + speed * 1.35))
        offsets = (0, 15, -15, 30, -30, 45, -45, 60, -60, 90, -90, 120, -120, 150, -150, 180)
        best_dir = None
        best_score = -1e18
        for deg in offsets:
            ang = base + math.radians(deg)
            cx, cz = math.sin(ang), math.cos(ang)
            free, warn_hits = self._ray_profile(cx, cz, lookahead, cur_warn)
            # 开阔地最先检查的就是期望方向：整段畅通就直接用，省掉 15 次射线。
            if free >= lookahead - 0.05 and not cur_warn:
                return cx, cz
            cosang = math.cos(math.radians(deg))
            score = (free / lookahead) * 2.2 + cosang * 1.3
            if cur_warn:
                score -= warn_hits * 0.18
            if free < 1.3:
                score -= 2.0
            # small side consistency when tied
            if deg != 0 and abs(deg) < 90:
                score -= 0.01
            if score > best_score:
                best_score = score
                best_dir = (cx, cz)
        return best_dir if best_dir is not None else (0.0, 0.0)

    def _ray_profile(self, dx, dz, lookahead, cur_warn):
        gm = self.map
        x0, z0 = self.me["x"], self.me["z"]
        step = 0.45
        n = max(1, int(math.ceil(lookahead / step)))
        warn_hits = 0
        last_h = None
        ok_dist = 0.0
        for k in range(1, n + 1):
            dist = k * step
            x, z = x0 + dx * dist, z0 + dz * dist
            free = True
            for ox, oz in ((0.0, 0.0), (0.42, 0.0), (-0.42, 0.0), (0.0, 0.42), (0.0, -0.42)):
                gx, gz = gm.cell_of(x + ox, z + oz)
                if not gm.walkable(gx, gz):
                    free = False
                    break
                if gm.cell_is_warned(gx, gz):
                    if not cur_warn:
                        free = False
                        break
                    warn_hits += 1
                h = gm.ground(gx, gz)
                if h is None:
                    free = False
                    break
                if last_h is not None and (h - last_h > 0.70 or last_h - h > 1.5):
                    free = False
                    break
            if not free:
                break
            gxc, gzc = gm.cell_of(x, z)
            last_h = gm.ground(gxc, gzc)
            ok_dist = dist
        return ok_dist, warn_hits

    # ------------------------------------------------------------------ buttons
    def _dash_clear(self, move) -> bool:
        """Dash is a 25 m/s burst plus a long inertial slide: require a long safe ray."""
        mx, mz = move
        d = math.hypot(mx, mz)
        if d < 0.2:
            return False
        ux, uz = mx / d, mz / d
        return self.nav.ray_clear(self.me["x"], self.me["z"],
                                  self.me["x"] + ux * 12.0, self.me["z"] + uz * 12.0,
                                  radius=0.42, allow_warn=self._current_warned())

    def _actions_for(self, p, move) -> list[str]:
        if not self.me.get("alive", False):
            return []
        press = []
        now = self.time
        grounded = bool(self.me.get("grounded"))
        recover = float(self.me.get("recover", 0.0))
        dash_cd = float(self.me.get("dash_cd", 0.0))
        air_jumps_left = int(self.me.get("air_jumps_left", 0))
        extra_jumps = int(self.me.get("extra_jumps", 0))
        skill_unlocked = bool(self.me.get("skill_unlocked", False))
        skill_cd = float(self.me.get("skill_cd", 0.0))

        if p.kind in ("escape_wave", "escape_slam", "escape_warn"):
            if (grounded and not recover and dash_cd <= 0.0 and now - self.last_dash > 0.75
                    and self._dash_clear(move)):
                press.append("dash")
                self.last_dash = now
            return press

        if p.kind == "combat":
            target = self._find_ball(p.target_id)
            if target is None:
                return press
            dx, dz = target["x"] - self.me["x"], target["z"] - self.me["z"]
            dist = math.hypot(dx, dz)
            slam_radius = float(self.me.get("stats", {}).get("slam_radius", self.rules.get("ball", {}).get("slam_radius", 4.0)))
            skill_radius = float(self.me.get("stats", {}).get("skill_radius",
                              self.rules.get("skill", {}).get("radius", 5.0)))
            if (grounded and recover <= 0.0 and not self.me.get("slamming")
                    and not self.me.get("dashing") and skill_unlocked and skill_cd <= 0.05
                    and target["y"]-self.me["y"] <= self.me.get("stats",{}).get("slam_height_tolerance",1)
                    and dist <= skill_radius * 0.95 and now - self.last_skill > 0.45):
                press.append("skill")
                self.last_skill = now
                return press
            if grounded and recover <= 0.0 and not self.me.get("slamming") and not self.me.get("dashing"):
                if now - self.last_jump > 1.05 and dist <= slam_radius * 0.95:
                    press.append("jump")
                    self.last_jump = now
            if (not grounded and self.me.get("slam_armed") and not self.me.get("slamming")):
                hover_left = float(self.me.get("hover_timer", 0.0))
                if (not self.me.get("hovering")) or hover_left <= 0.12 or float(self.me.get("vy", 0.0)) <= 0.5:
                    if air_jumps_left > 0 and extra_jumps > 0:
                        # 二段跳卡：先消耗空中跳跃，再等下一段悬停结束才下砸。
                        if now - self.last_jump > 0.45:
                            press.append("jump")
                            self.last_jump = now
                    elif now - self.last_slam > 0.55:
                        press.append("slam")
                        self.last_slam = now
            if not press and grounded and recover <= 0.0 and dash_cd <= 0.0 and not self.me.get("dashing"):
                cd_max = float(self.me.get("stats", {}).get("dash_cooldown", 1.0))
                if now - self.last_dash > max(0.9, cd_max * 0.9) and 4.5 <= dist <= 11.0 and self._dash_clear(move):
                    press.append("dash")
                    self.last_dash = now
            return press

        if p.kind == "collect":
            # Dash only for valuable long pickups, and only with a clear long route.
            if not press and grounded and recover <= 0.0 and dash_cd <= 0.0 and not self.me.get("dashing"):
                if p.point is not None and float(self.traits.get("greed", 0.6)) >= 0.5:
                    dist = math.hypot(p.point[0] - self.me["x"], p.point[1] - self.me["z"])
                    if 6.0 <= dist <= 12.0 and now - self.last_dash > 1.4 and self._dash_clear(move):
                        press.append("dash")
                        self.last_dash = now
            return press

        if p.kind in ("roam", "position") and self.stuck_until > now and grounded and recover <= 0.0:
            if now - self.last_jump > 1.0:
                press.append("jump")
                self.last_jump = now
        return press

    def _find_ball(self, ball_id):
        if ball_id is None:
            return None
        for b in self.balls:
            if b.get("id") == ball_id:
                return b
        return None

    # ------------------------------------------------------------------ stuck recovery
    def _stuck_check(self, move, press):
        now = self.time
        if move[0] == 0.0 and move[1] == 0.0:
            self.last_pos = None
            self.last_move_time = now
            return
        x, z = self.me["x"], self.me["z"]
        if self.last_pos is None:
            self.last_pos = (x, z)
            self.last_move_time = now
            return
        dx, dz = x - self.last_pos[0], z - self.last_pos[1]
        if math.hypot(dx, dz) > 0.55:
            self.last_pos = (x, z)
            self.last_move_time = now
            return
        if now - self.last_move_time > 1.15 and now > self.stuck_until:
            self.stuck_until = now + 0.65
            self.path = None
            if self.me.get("grounded") and float(self.me.get("recover", 0.0)) <= 0.0:
                if "jump" not in press and now - self.last_jump > 1.0:
                    press.append("jump")
                    self.last_jump = now
            self.last_move_time = now
