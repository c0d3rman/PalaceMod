"""`schedule` offline: what every place and attached object is on any night, the checks of its entries, and which ground
spawn lines have a route on each night. The Python port of the mod's Model/Logic/Schedule.cs and ScheduleCheck.cs (same
timeline, same messages); the routes are an estimate on palace.py's grid (`palace.py paths --night all` asks the game).
"""
import math

EVERYWHERE = ("enable", "disable", "toggle", "destroy")
CLIMB = 0.45     # m the graphs step up
MAX_STEP = 2.5   # m between a deck's top and the ground beside it (the game's DeckOpenings.MaxStep)


def _num(v):
    return isinstance(v, (int, float)) and not isinstance(v, bool)


def _int(e, field):
    v = e.get(field)
    return int(round(v)) if _num(v) else None


def _do(e):
    v = e.get("do")
    return v.strip() if isinstance(v, str) else None


def _dict(v):
    return v if isinstance(v, dict) else {}


def _list(v):
    return v if isinstance(v, list) else []


# ---- the timeline ----------------------------------------------------------------------------------------------------

def runs(e, night):
    """None, "dawn" or "day": when an entry runs between night - 1 and night."""
    a, b, every = _int(e, "afterNight"), _int(e, "beforeNight"), _int(e, "every")
    if a is not None:
        return "dawn" if a == night - 1 and night > 1 else None
    if b is not None:
        return "day" if b == night else None
    if every is not None and every > 0:
        after, first, until = night - 1, _int(e, "from"), _int(e, "until")
        first = every if first is None else first
        if after >= 1 and after >= first and (until is None or after <= until) and (after - first) % every == 0:
            return "dawn"
    return None


def at(entries, night):
    """Indices of the entries that run before a night, in the order they run (dawn, then the day)."""
    return [i for moment in ("dawn", "day") for i, e in enumerate(entries) if isinstance(e, dict) and runs(e, night) == moment]


def when(e):
    a, b, every = _int(e, "afterNight"), _int(e, "beforeNight"), _int(e, "every")
    if a is not None:
        return f"after night {a}"
    if b is not None:
        return "from the start" if b == 1 else f"before night {b}"
    if every is None:
        return "never"
    first, until = _int(e, "from"), _int(e, "until")
    return ("every night" if every == 1 else f"every {every} nights") + f" from {every if first is None else first}" + (f" to {until}" if until is not None else "")


def _is_placement(pose, place):
    yaw = place.get("rotY") if _num(place.get("rotY")) else 0
    if _num(pose.get("rotY")) and abs(math.remainder(pose["rotY"] - yaw, 360)) >= 1:
        return False

    def numbers(v):
        return v if isinstance(v, list) and len(v) >= 2 and all(_num(x) for x in v) else None
    p, here, off = numbers(pose.get("pos")), numbers(place.get("pos")), numbers(pose.get("offset"))
    if p:
        if not here:
            return False
        dy = p[1] - here[1] if len(p) == 3 and len(here) == 3 else 0
        return (p[0] - here[0]) ** 2 + dy ** 2 + (p[-1] - here[-1]) ** 2 < 0.01
    return off is None or sum(v * v for v in off) < 0.01


class Scheduled:
    """A place or attached object as a schedule sees it: its own fields over its template's."""

    def __init__(self, key, id_, own, template=None):
        self.key, self.id = key, id_
        self.d = {**(template or {}), **own}
        self.name = own.get("name") if isinstance(own.get("name"), str) else None
        self.entries = _list(self.d.get("schedule"))
        self.starts_on = own.get("active") is not False
        mover = _dict(self.d.get("mover"))
        self.pose_defs = _dict(mover.get("pose")) or _dict(mover.get("poses"))
        self.dock_defs = _dict(mover.get("docks"))
        self.poses, self.docks = list(self.pose_defs), list(self.dock_defs)
        self.phases = [p["id"] for p in _list(self.d.get("phases")) if isinstance(p, dict) and isinstance(p.get("id"), str)]
        # They end by themselves, so they show only on the night they start.
        self.short_phases = [p["id"] for p in _list(self.d.get("phases")) if isinstance(p, dict) and isinstance(p.get("id"), str) and _dict(p.get("until"))]
        self.start_at = None
        if self.docks:
            here = [k for k, v in self.dock_defs.items() if isinstance(v, dict) and _is_placement(v, own)]
            self.start_at = mover["at"] if mover.get("at") in self.docks else here[0] if here else self.docks[0]
        elif self.poses:
            here = [k for k, v in self.pose_defs.items() if isinstance(v, dict) and _is_placement(v, own)]
            self.start_at = here[-1] if here else self.poses[0] if _dict(self.d.get("body")).get("walkable") is True else None

    @property
    def is_line(self):
        return self.key.startswith("line:")

    @property
    def label(self):
        return self.name or (self.id if self.key.startswith("place:") else self.key.partition(":")[2] or self.key)

    @property
    def states(self):
        return list(dict.fromkeys(self.poses + self.docks + self.phases))

    def effect(self, name):
        if name in EVERYWHERE:
            return name
        return "place" if name in self.docks or name in self.poses else "phase" if name in self.phases else "signal"

    def timeline(self, nights):
        """[{night, on, gone, at, phase, signals, changes, conditional}] for nights 1..nights."""
        out, now = [], {"on": self.starts_on, "gone": False, "at": self.start_at, "phase": None, "conditional": False}
        for n in range(1, max(1, nights) + 1):
            now = {**now, "night": n, "signals": [], "changes": []}
            if now["phase"] in self.short_phases:
                now["phase"] = None
            for i in at(self.entries, n):
                e = self.entries[i]
                name = _do(e)
                if not name:
                    continue
                now["changes"].append(i)
                if now["gone"]:
                    continue
                before = [now[k] for k in ("on", "gone", "at", "phase")]
                effect = self.effect(name)
                if effect in ("enable", "disable"):
                    now["on"] = effect == "enable"
                elif effect == "toggle":
                    now["on"] = not now["on"]
                elif effect == "destroy":
                    now["on"], now["gone"] = False, True
                elif effect == "place":
                    now["at"] = name
                elif effect == "phase":
                    if now["on"]:   # one that's off doesn't hear it
                        now["phase"] = name
                else:
                    now["signals"].append(name)
                if e.get("if") is not None and before != [now[k] for k in ("on", "gone", "at", "phase")]:
                    now["conditional"] = True
            out.append(now)
        return out

    def state_at(self, night):
        return self.timeline(night)[-1]


def word(s):
    return "gone" if s["gone"] else "off" if not s["on"] else s["phase"] or s["at"] or "on"


def template_of(data, id_):
    if not isinstance(id_, str):
        return None
    id_ = id_[2:] if id_.startswith("@@") else id_
    return next((t for f in ("entities", "units") for t in _list(data.get(f)) if isinstance(t, dict) and t.get("id") == id_), None)


def objects(data, level):
    """Every place and attached object of a level, scheduled or not."""
    logic = _dict(level.get("logic"))
    if any(isinstance(p, dict) and "preset" in p for p in _list(logic.get("places"))):
        import palace_logic   # a preset can bring the docks, the poses or the schedule
        logic = _dict(palace_logic.expand_presets({**data, "levels": [level]}, [])["levels"][0].get("logic"))
    out = [Scheduled("place:" + p["id"], p["id"], p, template_of(data, p.get("entity")))
           for p in _list(logic.get("places")) if isinstance(p, dict) and isinstance(p.get("id"), str)]
    return out + [Scheduled(k, k, a) for k, a in _dict(logic.get("attach")).items() if isinstance(a, dict)]


def night_defs(data, level):
    ws = next((w for w in _list(data.get("waveSets")) if isinstance(w, dict) and w.get("id") == level.get("waveSet")), None)
    return _list(ws.get("nights")) if ws and level.get("waveSet") else []


def lines_used(nights, night):
    if not 1 <= night <= len(nights):
        return set()
    return {s["line"] for s in _list(_dict(nights[night - 1]).get("spawns"))
            if isinstance(s, dict) and isinstance(s.get("line"), str) and (not _num(s.get("count")) or s["count"] > 0)}


# ---- checks (ScheduleCheck.cs) ---------------------------------------------------------------------------------------

def check(schedule, o, path, rules, nights, inputs, suggest, error, warn, condition):
    """schedule: the entries as typed; inputs: the logic schema's input names per component; suggest(name, known)."""
    if not isinstance(schedule, list):
        return
    hears, hears_any = [], False
    for r in rules or []:
        if not isinstance(r, dict):
            continue
        if r.get("preset") is not None:
            hears_any = True
        w = r.get("when")
        if (w if isinstance(w, str) else _dict(w).get("on")) != "signal":
            continue
        if isinstance(w, dict) and isinstance(w.get("name"), str):
            hears.append(w["name"])
        else:
            hears_any = True
    for component in ("mover", "area", "interact"):
        if isinstance(o.d.get(component), dict):
            hears += inputs.get(component, [])
    hears = list(dict.fromkeys(hears))

    def night(n, p, last, late):
        if n is None:
            return
        if n < 1:
            error(p, "nights count from 1")
        elif nights > 0 and n > last:
            warn(p, f"never runs: the level has {nights} nights, and {late}")

    for i, e in enumerate(schedule):
        p = f"{path}[{i}]"
        if not isinstance(e, dict):
            error(p, "is empty")
            continue
        after, before, every, first, until = (_int(e, f) for f in ("afterNight", "beforeNight", "every", "from", "until"))
        if sum(x is not None for x in (after, before, every)) != 1:
            error(p, "needs exactly one of afterNight, beforeNight or every")
        night(after, p + ".afterNight", nights - 1, "nothing comes after the last night")
        night(before, p + ".beforeNight", nights, "the level has no such night")
        if every is not None and every < 1:
            error(p + ".every", "must be 1 or more nights")
        if every is None and (first is not None or until is not None):
            error(p + (".from" if first is not None else ".until"), "from and until go with every")
        if first is not None and first < 1:
            error(p + ".from", "nights count from 1")
        start = every if first is None else first
        if every is not None and until is not None and until < start:
            error(p + ".until", f"is before its first night ({start}): it never runs")
        if e.get("if") is not None:
            condition(e["if"], p + ".if")
        name = _do(e)
        if not name:
            error(p + ".do", "needs what to do: enable, disable, a pose, a dock, a phase or a signal's name")
            continue
        if o.effect(name) != "signal" or hears_any or name in hears:
            continue
        known = list(dict.fromkeys(list(EVERYWHERE) + o.states + hears))
        warn(p + ".do", f'nothing here answers "{name}"' + suggest(name, known) + f" (it knows {', '.join(known)}, or add a rule that hears the signal)")


def closed_lines(o, nights):
    """Enemies sent from a spawn line on a night its schedule has it closed."""
    if o.is_line and o.entries:
        line = o.key[5:]
        for s in o.timeline(len(nights)) if nights else []:
            if not s["on"] and line in lines_used(nights, s["night"]):
                yield f"night {s['night']} sends enemies from {line}, but its schedule has it off that night: they won't come"


# ---- the ground on a night -------------------------------------------------------------------------------------------

def _point(v, base_y):
    if isinstance(v, list) and len(v) in (2, 3) and all(_num(x) for x in v):
        return [v[0], base_y, v[1]] if len(v) == 2 else list(v)
    return None


def footprints(objs, night, mesh_size=None):
    """What stands on the ground on a night: [{x, z, w, d, yaw, top, walk, round}] for walkable decks and solid bodies.
    mesh_size(name): a scenery mesh's (width, depth) in the world, or None: a deck is no larger than the mesh it shows."""
    out = []
    for o in objs:
        if not o.key.startswith("place:"):
            continue
        body = _dict(o.d.get("body"))
        walk, solid = body.get("walkable") is True, body.get("solid") is True
        s = o.state_at(night)
        pos = _point(o.d.get("pos"), 0.0)
        if not (walk or solid) or not s["on"] or pos is None:
            continue
        yaw = o.d.get("rotY") if _num(o.d.get("rotY")) else 0
        pose = _dict(o.dock_defs.get(s["at"]) or o.pose_defs.get(s["at"])) if s["at"] else {}
        to, off = _point(pose.get("pos"), pos[1]), _point(pose.get("offset"), 0.0)
        pos = to if to else [a + b for a, b in zip(pos, off)] if off else pos
        yaw = pose["rotY"] if _num(pose.get("rotY")) else yaw
        r = body.get("radius") if _num(body.get("radius")) else 0.5
        box = body.get("box") if isinstance(body.get("box"), list) and len(body["box"]) == 2 and all(_num(v) for v in body["box"]) else None
        h = body.get("height") if _num(body.get("height")) else 1.0
        w, d = box if box else (2 * r, 2 * r)
        look = _dict(o.d.get("visual"))
        if walk and mesh_size and isinstance(look.get("mesh"), str):
            seen, k = mesh_size(look["mesh"]), look.get("scale") if _num(look.get("scale")) else 1
            if seen and not look.get("offset") and not look.get("rot") and min(w, seen[0] * k) >= 1 and min(d, seen[1] * k) >= 1:
                w, d = min(w, seen[0] * k), min(d, seen[1] * k)
        dock = s["at"] in o.dock_defs
        out.append({"rest": dock and isinstance(pose.get("pos"), list) and len(pose["pos"]) == 2, "rise": h, "dock": dock,
                    "x": pos[0], "z": pos[2], "w": w, "d": d, "yaw": yaw, "top": pos[1] + h,
                    "walk": walk, "round": box is None and not walk, "fixed": not (o.poses or o.docks)})
    return out


def inside(f, x, z, margin=0.0):
    dx, dz = x - f["x"], z - f["z"]
    if f["round"]:
        return math.hypot(dx, dz) <= f["w"] / 2 + margin
    a = math.radians(f["yaw"])
    lx, lz = dx * math.cos(a) - dz * math.sin(a), dx * math.sin(a) + dz * math.cos(a)
    return abs(lx) <= f["w"] / 2 + margin and abs(lz) <= f["d"] / 2 + margin


def open_decks(prints, ground, cell):
    """The walkable footprints that meet the ground (or another deck that does) within a step. ground(x, z): the height
    of open ground there, or None. A deck with no poses is raised onto the ground it spans, as the game does."""
    decks = [f for f in prints if f["walk"]]
    touching = {}
    for k, f in enumerate(decks):
        reach = math.hypot(f["w"], f["d"]) / 2 + cell
        n = int(math.ceil(reach / (cell / 2)))
        around = [(f["x"] + i * cell / 2, f["z"] + j * cell / 2) for i in range(-n, n + 1) for j in range(-n, n + 1)]
        touching[k] = [p for p in around if inside(f, p[0], p[1], cell / 2)]
        under = max([h for h in (ground(x, z) for x, z in touching[k] if inside(f, x, z)) if h is not None] or [f["top"]])
        if f.get("rest"):
            here = ground(f["x"], f["z"])
            f["top"] = (under - f["rise"] if here is None else here) + f["rise"]
        if f["fixed"] or f.get("dock") and under - f["top"] <= MAX_STEP:
            f["top"] = max(f["top"], under)
        elif under > f["top"] + CLIMB:
            touching[k] = []   # buried where it meets its bank: the ground is a wall there
    good, grew = set(), True
    while grew:
        grew = False
        for k, f in enumerate(decks):
            if k in good:
                continue
            if any((h := ground(x, z)) is not None and abs(h - f["top"]) <= MAX_STEP
                   or any(abs(decks[g]["top"] - f["top"]) <= MAX_STEP and inside(decks[g], x, z) for g in good) for x, z in touching[k]):
                good.add(k)
                grew = True
    return [decks[k] for k in sorted(good)]


def closed_on(objs, night):
    """(spawn lines closed, props gone) on a night."""
    off = [o.key for o in objs if o.entries and not o.state_at(night)["on"]]
    return {k[5:] for k in off if k.startswith("line:")}, {k[5:] for k in off if k.startswith("prop:")}
