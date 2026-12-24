"""Unit tests for agent-kit/palace.py (stdlib only): python3 -m unittest discover -s tests/agent-kit"""
import base64
import importlib.util
import struct
import unittest
from pathlib import Path

_spec = importlib.util.spec_from_file_location("palace", Path(__file__).resolve().parents[2] / "agent-kit" / "palace.py")
palace = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(palace)


class FakeRef:
    """A host map 100 x 80 m from (-50, -40), ground at y 2, castle at the origin."""

    def __init__(self):
        w, h = 50, 40
        self._map = {
            "grid": {"origin": [-50, -40], "cell": 2, "size": [w, h],
                     "heights": base64.b64encode(struct.pack(f"<{w * h}h", *([200] * (w * h)))).decode(),
                     "walk": ["w" * w] * h},
            "slots": [{"name": "Castle", "castle": True, "pos": [0, 2, 0]}],
            "spawnLines": [{"name": "north", "ground": True, "large": True}],
            "scenery": [],
        }
        self.scenery = {"meshes": []}

    def map(self, scene):
        return self._map


def level(flat=True, sculpted=False):
    lv = {"id": "t", "host": "Test", "base": "flat" if flat else "map"}
    ops = palace.Ops(None, FakeRef(), {"levels": [lv], "waveSets": []}, "t")
    if flat:
        ops.op_terrain_init({"op": "terrain_init", "origin": [-20, -10], "size": [20, 10], "cell": 2, "y": 1})
        if sculpted:
            ops.op_terrain({"op": "terrain", "mode": "raise", "height": 3, "circle": {"center": [0, 0], "radius": 4}})
    return lv, ops


class Coordinates(unittest.TestCase):
    def test_coords_forms(self):
        for words in (["-42,10", "5,6"], ["-42", "10", "5", "6"], [" -42,10", "5,6"], ["-42, 10", "5, 6"], ["-42,10,5,6"]):
            self.assertEqual(palace.coords(words, 4, "x"), [-42, 10, 5, 6], words)

    def test_coords_wrong_count(self):
        with self.assertRaisesRegex(palace.Fail, "expected 4 numbers, got '-42,10'"):
            palace.coords([" -42,10"], 4, "paths --between")

    def test_paths_between_parses_negative_pairs(self):
        seen = {}
        palace.cmd_paths, real = (lambda env, args: seen.setdefault("v", palace.coords(args.between, 4, "x"))), palace.cmd_paths
        try:
            palace.main(["--game", "/nonexistent", "paths", "--between", "-42,10", "-5,-6"])
        finally:
            palace.cmd_paths = real
        self.assertEqual(seen["v"], [-42, 10, -5, -6])


class OffTheGround(unittest.TestCase):
    def test_spawn_line_off_sculpted_field(self):
        lv, ops = level(sculpted=True)
        with self.assertRaisesRegex(palace.Fail, r"at \[900, 10\] is off the flat field \(x -20..20, z -10..10\): x 900 is east of it"):
            ops.run([{"op": "add_spawn_line", "id": "far", "at": [900, 10]}])

    def test_slot_off_map_ground(self):
        lv, ops = level(flat=False)
        with self.assertRaisesRegex(palace.Fail, r"z -90 is south of it"):
            ops.pos(lv, {"at": [0, -90]})

    def test_flyer_line_and_props_may_stand_off_the_field(self):
        lv, ops = level(sculpted=True)
        self.assertEqual(ops.pos(lv, {"at": [900, 10]}, strict=False), [900, 2, 10])   # castle height
        self.assertEqual(ops.pos(lv, {"at": [40, 0]}, strict=False), [40, 2, 0])       # the host's ground

    def test_malformed_points(self):
        lv, ops = level()
        for at in ([1], "3,4", [1, "a"], [1, 2, 3]):
            with self.assertRaisesRegex(palace.Fail, r"at is \[x, z\] \(numbers\)"):
                ops.pos(lv, {"at": at})
        with self.assertRaisesRegex(palace.Fail, "circle needs center"):
            palace.Shape.from_op({"circle": {"centre": [0, 0], "radius": 3}})

    def test_missing_field_names_it(self):
        lv, ops = level()
        with self.assertRaisesRegex(palace.Fail, r"ops\[0\] \(add_spawn_line\): missing field 'id'"):
            ops.run([{"op": "add_spawn_line", "at": [0, 0]}])


class TerrainCodec(unittest.TestCase):
    def test_round_trip(self):
        lv, ops = level(sculpted=True)
        ops.op_paint({"op": "paint", "material": "road", "rect": {"min": [-5, -5], "max": [5, 5]}})
        ops.op_block({"op": "block", "circle": {"center": [10, 0], "radius": 3}})
        t = palace.Terrain(lv["terrain"])
        before = dict(lv["terrain"])
        t.store(lv)
        self.assertEqual(lv["terrain"], before)
        self.assertGreater(t.height_at(0, 0), 1.0)
        self.assertEqual(t.material_at(0, 0), palace.Terrain.MATERIALS.index("road"))
        self.assertEqual(sum(t.blocked), sum(palace.Terrain(lv["terrain"]).blocked))
        self.assertEqual(palace.Terrain.unbits(base64.b64encode(palace.zlib.compress(bytes([0b10100001]))[2:-4]).decode(), 8),
                         bytearray([1, 0, 0, 0, 0, 1, 0, 1]))

    def test_ground_y_sees_terrain_edits(self):
        lv, ops = level()
        self.assertEqual(ops.ground_y(lv, 0, 0), 1.0)
        ops.op_terrain({"op": "terrain", "mode": "set", "height": 2, "rect": {"min": [-4, -4], "max": [4, 4]}})
        self.assertEqual(ops.ground_y(lv, 0, 0), 3.0)


class PropIds(unittest.TestCase):
    def test_ids_fill_gaps_and_survive_removals(self):
        lv, ops = level()
        ops.run([{"op": "add_prop", "mesh": "Rock A", "at": [0, 0]} for _ in range(3)] +
                [{"op": "remove_prop", "id": "rock-a-2"}, {"op": "add_prop", "mesh": "Rock A", "at": [0, 0]},
                 {"op": "add_prop", "mesh": "Rock A", "at": [0, 0]}])
        self.assertEqual([p["id"] for p in lv["props"]], ["rock-a-1", "rock-a-3", "rock-a-2", "rock-a-4"])
        with self.assertRaisesRegex(palace.Fail, "exists"):
            ops.run([{"op": "add_prop", "id": "rock-a-4", "mesh": "Rock A", "at": [0, 0]}])


class Tilt(unittest.TestCase):
    def test_add_and_set_tilt(self):
        lv, ops = level()
        ops.run([{"op": "add_prop", "id": "flag", "mesh": "Rock A", "at": [0, 0], "rotY": 30, "rotX": 90},
                 {"op": "add_prop", "id": "rock", "mesh": "Rock A", "at": [2, 0]}])
        flag, rock = lv["props"]
        self.assertEqual(list(flag), ["id", "base", "pos", "rotY", "rotX", "scale", "solid"])
        self.assertNotIn("rotX", rock)
        ops.run([{"op": "set_prop", "ids": ["flag", "rock"], "rotX": 0, "rotZ": 270}])
        self.assertEqual((flag.get("rotX"), flag["rotZ"], rock["rotZ"]), (None, -90, -90))
        with self.assertRaisesRegex(palace.Fail, "no prop 'nope'"):
            ops.run([{"op": "set_prop", "id": "nope", "rotX": 1}])

    def test_footprint_follows_tilt(self):
        ref = FakeRef()
        ref._map["scenery"] = [{"base": "mesh:Banner", "size": [2.0, 10.0, 0.5]}]   # 10 m tall, 2 m wide, thin
        ref.scenery = {"meshes": [{"name": "Disc", "size": [20.0, 20.0, 1.0], "upright": [-0.70711, 0, 0, 0.70711]}]}
        lv = {"host": "Test"}
        r = lambda p: palace.prop_radius(ref, lv, dict({"scale": 1}, **p))
        self.assertAlmostEqual(r({"base": "mesh:Banner"}), 1.0)
        self.assertAlmostEqual(r({"base": "mesh:Banner", "rotX": 90}), 5.0, places=4)    # lying on its back
        self.assertAlmostEqual(r({"base": "mesh:Banner", "rotZ": 90}), 5.0, places=4)    # on its side
        self.assertAlmostEqual(r({"base": "mesh:Disc"}), 10.0, 2)                           # library mesh, z up
        self.assertAlmostEqual(r({"base": "mesh:Disc", "rotX": 90}), 10.0, places=3)     # stood on edge: 20 m wide still
        self.assertAlmostEqual(r({"base": "mesh:Disc", "rotX": 90, "rotZ": 90}), 10.0, places=3)


class LogicPlacesRender(unittest.TestCase):
    PACK = {
        "entities": [{"id": "door", "kind": "prop", "body": {"box": [4, 0.6]}, "mover": {"pose": {"open": {"rotY": 90}, "closed": {"rotY": 0}}}},
                     {"id": "cart", "kind": "prop", "body": {"radius": 1.5}, "mover": {"path": "@road"}}],
    }
    PLACES = [
        {"kind": "area", "id": "pit", "pos": [10, 0, 0], "area": {"shape": {"circle": {"radius": 4}}, "show": "fill", "color": "#0020ff"}},
        {"kind": "area", "id": "strip", "pos": [0, 0, 0], "rotY": 90, "area": {"shape": {"rect": {"size": [10, 2]}}}},
        {"id": "road", "kind": "path", "points": [[0, 0], [10, 0]]},
        {"id": "gate", "entity": "door", "pos": [5, 0, 5], "rotY": 0},
        {"id": "c1", "name": "wagon", "entity": "cart", "pos": [0, 0, 0]},
        {"id": "plate", "preset": "pressure-plate", "with": {"size": 2}, "pos": [-10, 0, 0]},
        {"id": "spot", "kind": "point", "pos": [3, 0, -3], "active": False},
    ]

    def places(self):
        lv = {"id": "t", "host": "Test", "logic": {"places": self.PLACES}}
        return {q["id"]: q for q in palace.logic_places(dict(self.PACK, levels=[lv]), lv)}, lv

    def test_resolves_templates_presets_and_paths(self):
        q, _ = self.places()
        self.assertEqual(q["pit"]["area"]["color"], (0, 32, 255))
        self.assertEqual(q["pit"]["area"]["shape"], ("circle", (10.0, 0.0, 4.0)))
        # rotY 90 turns the 10 m side from x onto z.
        xs = [round(x, 6) for x, _ in q["strip"]["area"]["shape"][1]]
        zs = [round(z, 6) for _, z in q["strip"]["area"]["shape"][1]]
        self.assertEqual((min(xs), max(xs), min(zs), max(zs)), (-1, 1, -5, 5))
        self.assertEqual(q["gate"]["kind"], "prop")
        self.assertEqual(len(q["gate"]["poses"]), 1)                 # the open pose; closed is where it stands
        self.assertEqual(q["c1"]["path"], [(0, 0), (10, 0)])        # mover path through @road
        self.assertEqual(q["c1"]["label"], "wagon")
        self.assertEqual(q["plate"]["kind"], "area")                 # from the preset
        self.assertEqual(q["plate"]["area"]["color"], (0x8a, 0x7a, 0x5a))
        self.assertFalse(q["spot"]["active"])

    def test_docks(self):
        places = [{"id": "ferry", "kind": "prop", "pos": [0, 0, 0], "rotY": 90, "body": {"box": [4, 8], "walkable": True},
                   "mover": {"docks": {"west": {"offset": [0, 0, 0]}, "east": {"pos": [20, 5], "rotY": 0}, "sunk": {"offset": [0, -9, 0]}}}}]
        lv = {"id": "t", "host": "Test", "logic": {"places": places}}
        docks = palace.logic_places({"levels": [lv]}, lv)[0]["docks"]
        self.assertEqual([(d["name"], d["at"], d["y"], d["start"]) for d in docks],
                         [("west", (0, 0), 0, True), ("east", (20, 5), None, False), ("sunk", (0, 0), -9, False)])
        xs = [x for x, _ in docks[0]["shape"][1]]
        self.assertAlmostEqual(max(xs) - min(xs), 8)         # turned as placed
        xs = [x for x, _ in docks[1]["shape"][1]]
        self.assertAlmostEqual(max(xs) - min(xs), 4)         # turned as the dock says
        places[0]["mover"]["at"] = "sunk"
        docks = palace.logic_places({"levels": [lv]}, lv)[0]["docks"]
        self.assertEqual([d["name"] for d in docks if d["start"]], ["sunk"])

    def test_dock_edges_are_where_dry_ground_is(self):
        class Field:     # dry for z < 0 at height 0, water beyond
            ox, oz, cell, w, h = -20, -20, 1, 40, 40
            water = [j >= 20 for j in range(40) for _ in range(40)]
            def height_at(self, x, z): return 0.0
        shape = palace._shape({"box": [4, 10]}, 0, 0, 0, 1)    # half over the bank
        runs = palace.dock_edges(Field(), shape, 1.0)
        self.assertEqual(len(runs), 3)                         # its near end and the near half of both sides
        self.assertTrue(all(z <= 0.5 for r in runs for _, z in r), runs)
        self.assertEqual(palace.dock_edges(Field(), shape, -8.0), [])   # sunk
        self.assertIsNone(palace.dock_edges(None, shape, 0))

    def test_render_draws_them(self):
        import tempfile
        ref = FakeRef()
        ref._map["slots"][0].update(kind="Castle", upgrades=[])
        ref._map["spawnLines"] = []

        def pixel(places):
            lv, _ = level()
            lv["logic"] = {"places": places}
            with tempfile.TemporaryDirectory() as d:
                res = palace.render(ref, dict(self.PACK, levels=[lv]), lv, Path(d) / "r.png", labels="none", px=400)
                img = palace.read_png(res["written"])
            w = res["world"]
            x = int((10 - w["minX"]) / (w["maxX"] - w["minX"]) * img.w)
            y = int(img.h - (0 - w["minZ"]) / (w["maxZ"] - w["minZ"]) * img.h) + 6   # inside the pit, off the road
            return tuple(img.px[(y * img.w + x) * 3:(y * img.w + x) * 3 + 3])

        bare, drawn = pixel([{"id": "far", "kind": "point", "pos": [-15, 0, 0]}]), pixel(self.PLACES)   # same framing
        self.assertGreater(drawn[2] - drawn[0], bare[2] - bare[0] + 40, (bare, drawn))   # tinted by the pit's blue fill


def shared_library():
    """The blind test's case: level "snail" has $next and the path @snail-route; unit siege-snail follows it and the
    entity slime-pool names the snail; level "plain" uses neither; level "pillars" uses the entity pillar, which reads
    $next but the level doesn't declare it."""
    return {
        "format": "palace-builder", "version": 3, "id": "library", "name": "My library", "assets": {},
        "units": [{"id": "siege-snail", "side": "enemy", "base": "vanilla:E Melee", "name": "Snail", "movement": {"path": "@snail-route"}},
                  {"id": "grunt", "side": "enemy", "base": "vanilla:E Melee", "name": "Grunt"}],
        "entities": [{"id": "slime-pool", "kind": "prop", "rules": [{"when": {"on": "every", "seconds": 1}, "do": [
                         {"do": "applyStatus", "status": "mired", "target": "all('enemy and not is:siege-snail', 3)"}]}]},
                     {"id": "pillar", "kind": "prop", "rules": [{"when": "spawn", "if": "$next == 1", "do": []}]}],
        "statuses": [{"id": "mired", "duration": 4}],
        "presets": [],
        "waveSets": [{"id": "plain-nights", "host": "Nordfels", "nights": [{"spawns": [{"unit": "grunt", "line": "north"}]}]}],
        "levels": [
            {"id": "snail", "host": "Nordfels", "logic": {"vars": {"next": 1}, "places": [{"id": "snail-route", "kind": "path", "points": [[0, 0], [9, 0]]}],
                                                          "rules": [{"when": "dusk", "do": [{"do": "spawn", "entity": "siege-snail"}, {"do": "spawn", "entity": "slime-pool"}]}]}},
            {"id": "plain", "host": "Nordfels", "waveSet": "plain-nights"},
            {"id": "pillars", "host": "Nordfels", "logic": {"places": [{"id": "p1", "entity": "pillar", "pos": [0, 0, 0]}]}},
        ],
    }


class SlotTemplates(unittest.TestCase):
    def test_make_place_rename_and_remove(self):
        lv, ops = level()
        data = ops.data
        ops.run([{"op": "slot_template", "id": "gate", "name": "Gate", "levels": [{"cost": 2}], "pair": {"offset": [6, 0, 0]}},
                 {"op": "add_slot", "id": "a", "template": "gate", "at": [0, 0], "costs": [5]},
                 {"op": "add_slot", "id": "b", "template": "gate", "at": [6, 0], "pair": "a"},
                 {"op": "rename_slot_template", "from": "gate", "to": "portal"}])
        adds = lv["buildSlots"]["add"]
        self.assertEqual([a["template"] for a in adds], ["portal", "portal"])
        self.assertEqual([a.get("pair") for a in adds], [None, "a"])
        self.assertEqual(adds[0]["upgrades"], [{"cost": 5}])
        self.assertEqual(adds[0]["requires"], {"slot": "castle", "level": 0})
        with self.assertRaisesRegex(palace.Fail, "is used by level"):
            ops.run([{"op": "remove_slot_template", "id": "portal"}])
        ops.run([{"op": "remove_slot_template", "id": "portal", "force": True}])
        self.assertEqual(data["slotTemplates"], [])

    def test_unknown_template(self):
        lv, ops = level()
        with self.assertRaisesRegex(palace.Fail, "no slot template 'nope'"):
            ops.run([{"op": "add_slot", "id": "a", "template": "nope", "at": [0, 0]}])


class SharedItems(unittest.TestCase):
    def test_level_uses_is_transitive(self):
        data = shared_library()
        used = palace.level_uses(data, data["levels"][0])
        self.assertEqual(used["units"], {"siege-snail"})
        self.assertEqual(used["entities"], {"slime-pool"})
        self.assertEqual(used["statuses"], {"mired"})
        self.assertEqual(palace.level_uses(data, data["levels"][1])["units"], {"grunt"})

    def test_other_levels_templates_dont_break_a_level(self):
        data = shared_library()
        for lid in ("plain", "snail"):
            errors = [i for i in palace.logic_issues(palace.level_scope(data, lid)) if i["severity"] == "error"]
            self.assertEqual(errors, [], lid)

    def test_template_checked_in_using_level_and_attributed(self):
        data = shared_library()
        scoped = palace.level_scope(data, "pillars")
        issues = [palace.attribute(scoped, i, level="pillars") for i in palace.logic_issues(scoped) if i["severity"] == "error"]
        nxt = [i for i in issues if "$next" in i["message"]]
        self.assertTrue(nxt, issues)
        self.assertEqual(nxt[0]["file"], "entities/pillar.json")
        self.assertEqual(nxt[0]["level"], "pillars")
        self.assertTrue(nxt[0]["path"].startswith("entities[id=pillar]."), nxt[0])
        # The path is one the set op takes.
        ops = palace.Ops(None, None, data, "pillars")
        ops.op_set({"op": "set", "path": nxt[0]["path"].split(".")[0] + ".rules[0].if", "value": "true"})
        self.assertEqual(data["entities"][1]["rules"][0]["if"], "true")

    def test_remove_refuses_while_used(self):
        data = shared_library()
        ops = palace.Ops(None, None, data, None)
        with self.assertRaises(palace.Fail) as e:
            ops.run([{"op": "remove_unit", "id": "siege-snail"}])
        self.assertIn("level snail", str(e.exception))
        self.assertIn("entity slime-pool", str(e.exception))
        ops.run([{"op": "remove_entity", "id": "slime-pool", "force": True}, {"op": "remove_unit", "id": "siege-snail", "force": True}])
        self.assertEqual([u["id"] for u in data["units"]], ["grunt"])
        self.assertEqual([e["id"] for e in data["entities"]], ["pillar"])

    def test_rename_rewrites_references(self):
        data = shared_library()
        ops = palace.Ops(None, None, data, None)
        ops.run([{"op": "rename_unit", "from": "siege-snail", "to": "snail-king"},
                 {"op": "rename_status", "from": "mired", "to": "stuck"},
                 {"op": "rename_unit", "from": "grunt", "to": "brute"}])
        self.assertEqual(data["units"][0]["id"], "snail-king")
        self.assertEqual(data["levels"][0]["logic"]["rules"][0]["do"][0]["entity"], "snail-king")
        act = data["entities"][0]["rules"][0]["do"][0]
        self.assertEqual(act["target"], "all('enemy and not is:snail-king', 3)")
        self.assertEqual(act["status"], "stuck")
        self.assertEqual(data["waveSets"][0]["nights"][0]["spawns"][0]["unit"], "brute")
        with self.assertRaises(palace.Fail):
            ops.run([{"op": "rename_entity", "from": "pillar", "to": "slime-pool"}])

    def test_entity_with_undeclared_vars_never_blocks_another_level(self):
        """E2's report: bt-world 20's grassfire reads $wind/$fires; plain levels must check clean whether a level uses it
        or none does, and partest must copy what a level uses (entities and statuses too, not only enemies)."""
        import tempfile
        data = shared_library()
        data["entities"].append({"id": "grassfire", "kind": "prop", "rules": [{"when": {"on": "every", "seconds": 1.5}, "if": "$fires < 70",
                                 "do": [{"do": "spawn", "entity": "grassfire", "at": "self.pos + dir($wind) * 4"}]}]})
        for used in (True, False):
            if used:
                data["levels"].append({"id": "fire", "host": "Nordfels", "logic": {"vars": {"wind": 0, "fires": 0},
                                       "places": [{"id": "f", "entity": "grassfire", "pos": [0, 0, 0]}]}})
            else:
                data["levels"] = [l for l in data["levels"] if l["id"] != "fire"]
            errs = [i for i in palace.logic_issues(palace.level_scope(data, "plain")) if i["severity"] == "error"]
            self.assertEqual(errs, [], used)
            rest = palace.unused_scope(data)
            self.assertFalse([i for i in palace.logic_issues(rest) if "$wind" in i["message"]], used)
        with tempfile.TemporaryDirectory() as d:
            ref = palace.LibraryRef(d)
            palace.save_library(ref, shared_library())
            spec = importlib.util.spec_from_file_location("partest", Path(__file__).resolve().parents[2] / "scripts" / "partest.py")
            partest = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(partest)
            names = sorted(f"{f.parent.name}/{f.name}" for f in partest.level_files(Path(d), "snail"))
            self.assertEqual(names, ["enemies/siege-snail.json", "entities/slime-pool.json", "levels/snail.json", "statuses/mired.json"])

    def test_rename_refuses_what_it_cant_rewrite(self):
        data = shared_library()
        data["entities"].append({"id": "mired", "kind": "prop"})   # a status and an entity share the id
        data["levels"][2]["logic"]["rules"] = [{"when": "dusk", "do": [{"do": "spawn", "entity": "mired"}]}]
        ops = palace.Ops(None, None, data, None)
        with self.assertRaises(palace.Fail) as e:
            ops.run([{"op": "rename_status", "from": "mired", "to": "stuck"}])
        self.assertIn("same id", str(e.exception))


class ContentTests(unittest.TestCase):
    """Scenery and colours come from the list the game writes; a DLC's carry their map."""

    def setUp(self):
        self.lv, self.ops = level()
        self.ops.ref.scenery = {
            "maps": [{"scene": "Totend", "name": "Totend", "colors": "Totend"},
                     {"scene": "Craaghelm_map01", "name": "Widerhall", "colors": "Craaghelm_map01", "dlc": "Craaghelm"}],
            "meshes": [{"name": "Rock A", "ref": "mesh:Rock A", "dlc": None, "home": "Totend", "maps": {"Totend": 2}},
                       {"name": "Pillar", "ref": "mesh:Pillar@Craaghelm_map01", "dlc": "Craaghelm", "home": "Craaghelm_map01", "maps": {"Craaghelm_map01": 1}},
                       {"name": "Lamp", "ref": "mesh:Lamp@Craaghelm_map01", "dlc": "Craaghelm", "home": "Craaghelm_map01", "maps": {"Craaghelm_map01": 1}},
                       {"name": "Lamp", "ref": "mesh:Lamp@Craaghelm_map01#12ab34cd", "dlc": "Craaghelm", "home": "Craaghelm_map01", "maps": {"Craaghelm_map01": 1}}]}

    def test_base_mesh_keeps_its_plain_name(self):
        self.assertEqual(self.ops.prop_base(self.lv, "Rock A"), "mesh:Rock A")
        self.assertEqual(self.ops.prop_base(self.lv, "mesh:Rock A@Totend"), "mesh:Rock A@Totend")

    def test_dlc_mesh_is_saved_with_its_map(self):
        self.assertEqual(self.ops.prop_base(self.lv, "Pillar"), "mesh:Pillar@Craaghelm_map01")
        self.assertEqual(self.ops.prop_base(self.lv, "Pillar@Widerhall"), "mesh:Pillar@Craaghelm_map01")
        with self.assertRaises(palace.Fail):
            self.ops.prop_base(self.lv, "Lamp")

    def test_a_fingerprint_must_match(self):
        self.assertIsNone(palace.find_mesh(self.ops.ref.scenery, "mesh:Lamp@Craaghelm_map01#00000000"))
        self.assertIsNotNone(palace.find_mesh(self.ops.ref.scenery, "mesh:Lamp@Craaghelm_map01#12ab34cd"))

    def test_colours(self):
        self.assertEqual(self.ops.prop_colors(self.lv, "mesh:Rock A", "Widerhall"), "Craaghelm_map01")
        self.assertEqual(self.ops.prop_colors(self.lv, "mesh:Pillar@Craaghelm_map01", "original"), "Craaghelm_map01")
        with self.assertRaises(palace.Fail):
            self.ops.prop_colors(self.lv, "mesh:Rock A", "Craaghelm_map02")
        self.assertEqual(palace.colors_value({}, "Neuland(Tutorial)"), "Neuland")


if __name__ == "__main__":
    unittest.main()
