"""Unit tests for agent-kit/palace_schedule.py and what palace.py does with it."""
import json
import unittest
from pathlib import Path

from test_palace import FakeRef, palace

ps = palace.schedule_module()
ROOT = Path(__file__).resolve().parents[2]


def pack(places=(), attach=None, nights=4, line="south", river=True):
    """A flat field 60 x 80 m, castle at the origin, a river (z -24..-16) between it and the south line."""
    ref = FakeRef()
    ref.map("").update(spawnLines=[], slots=[{"name": "Castle", "castle": True, "kind": "castle", "pos": [0, 1, 0], "upgrades": []}])
    ref.host = lambda h: None
    lv = {"id": "t", "host": "Test", "base": "flat", "waveSet": "w"}
    data = {"format": "palace-builder", "id": "p", "levels": [lv], "entities": [],
            "waveSets": [{"id": "w", "nights": [{"spawns": [{"unit": "vanilla:E Melee", "count": 2, "line": line}]} for _ in range(nights)]}]}
    ops = palace.Ops(None, ref, data, "t")
    ops.op_terrain_init({"op": "terrain_init", "origin": [-30, -50], "size": [30, 40], "cell": 2, "y": 1})
    if river:
        ops.op_water({"op": "water", "level": -1, "rect": {"min": [-30, -24], "max": [30, -16]}})
    lv["spawnLines"] = {"add": [{"id": "south", "pos": [0, 1, -40], "width": 8}]}
    lv["logic"] = {"places": list(places), "attach": attach or {}}
    return ref, data, lv, ops


SPAN = {"id": "span", "kind": "prop", "pos": [0, 0.6, -20], "body": {"box": [10, 16], "height": 0.4, "walkable": True},
        "mover": {"pose": {"sunk": {"offset": [0, -8, 0]}, "up": {"offset": [0, 0, 0]}}}}


def reach(ref, data, lv):
    slots, castle, _ = palace.effective_slots(ref, lv)
    return " ".join("closed" if "south" in c["closed"] else "yes" if c["routes"][0]["reachable"] else "NO"
                    for c in palace.night_routes(ref, data, lv, slots, castle))


class Timeline(unittest.TestCase):
    def test_shared_timelines(self):
        for c in json.loads((ROOT / "tests" / "schedule-timelines.json").read_text()):
            o = ps.objects(c["pack"], c["level"])[0]
            self.assertEqual(" ".join(ps.word(s) for s in o.timeline(10)), c["words"], c["name"])
            self.assertEqual("; ".join(ps.when(e) for e in o.entries), c["when"], c["name"])


class Routes(unittest.TestCase):
    def test_a_span_that_sinks_cuts_the_line_off(self):
        self.assertEqual(reach(*pack()[:3]), "NO NO NO NO", "no bridge at all")
        self.assertEqual(reach(*pack([SPAN])[:3]), "yes yes yes yes", "a bridge with no schedule")
        self.assertEqual(reach(*pack([{**SPAN, "schedule": [{"afterNight": 1, "do": "sunk"}, {"beforeNight": 4, "do": "up"}]}])[:3]), "yes NO NO yes")
        self.assertEqual(reach(*pack([{**SPAN, "schedule": [{"beforeNight": 3, "do": "disable"}]}])[:3]), "yes yes NO NO")

    def test_a_gate_and_a_closed_line(self):
        gate = {"id": "gate", "kind": "prop", "pos": [0, 1, -20], "body": {"box": [60, 2], "solid": True}, "schedule": [{"afterNight": 2, "do": "disable"}]}
        ref, data, lv, _ = pack([gate], {"line:south": {"schedule": [{"beforeNight": 4, "do": "disable"}]}}, river=False)
        self.assertEqual(reach(ref, data, lv), "NO NO yes closed")

    def test_two_decks_in_a_row(self):
        a = {**SPAN, "id": "a", "pos": [0, 0.6, -23], "body": {"box": [10, 6], "height": 0.4, "walkable": True}, "mover": None}
        b = {**a, "id": "b", "pos": [0, 0.6, -17], "schedule": [{"beforeNight": 2, "do": "disable"}]}
        self.assertEqual(reach(*pack([a, b], nights=2)[:3]), "yes NO", "both halves are needed")


class Op(unittest.TestCase):
    def test_a_docked_deck_is_a_way_only_where_it_lies(self):
        ferry = {**SPAN, "mover": {"docks": {"here": {"offset": [0, 0, 0]}, "sunk": {"offset": [0, -9, 0]}, "side": {"pos": [18, -20]}}, "at": "here"}}
        ref, data, lv, _ = pack([{**ferry, "schedule": [{"beforeNight": 2, "do": "sunk"}, {"beforeNight": 3, "do": "side"}, {"beforeNight": 4, "do": "disable"}]}])
        self.assertEqual("yes NO yes NO", reach(ref, data, lv))

    def test_a_preset_brings_the_docks(self):
        bridge = {"id": "b", "preset": "drawbridge", "pos": [0, 0, -20], "schedule": [{"afterNight": 2, "do": "sunk"}]}
        ref, data, lv, _ = pack([bridge])
        self.assertEqual("yes yes NO NO", reach(ref, data, lv))

    def test_rubble_nobody_has_cleared_closes_the_way(self):
        ref, data, lv, _ = pack([], river=False)
        data["slotTemplates"] = [{"id": "rubble", "empty": {"visual": {"mesh": "mesh:x"}}, "body": {"box": [70, 6]}, "levels": [{"gone": True}]}]
        lv["buildSlots"] = {"add": [{"id": "r", "template": "rubble", "pos": [0, 1, -20]}]}
        self.assertEqual("NO NO NO NO", reach(ref, data, lv))
        data["slotTemplates"][0]["empty"]["solid"] = False
        self.assertEqual("yes yes yes yes", reach(ref, data, lv))

    def test_schedule_op(self):
        _, data, lv, ops = pack([dict(SPAN)])
        self.assertEqual(ops.op_schedule({"op": "schedule", "on": "place:span", "entries": [{"afterNight": 3, "do": "sunk"}]}), "schedule of place:span: after night 3 sunk")
        ops.op_schedule({"op": "schedule", "on": "place:span", "add": [{"every": 2, "do": "toggle"}]})
        self.assertEqual(len(lv["logic"]["places"][0]["schedule"]), 2)
        ops.op_schedule({"op": "schedule", "on": "line:south", "entries": [{"beforeNight": 1, "do": "disable"}]})
        self.assertEqual(lv["logic"]["attach"]["line:south"]["schedule"][0]["do"], "disable")
        ops.op_schedule({"op": "schedule", "on": "place:span", "entries": []})
        self.assertNotIn("schedule", lv["logic"]["places"][0])
        with self.assertRaises(palace.Fail):
            ops.op_schedule({"op": "schedule", "on": "place:nope", "entries": []})


class Checks(unittest.TestCase):
    def issues(self, schedule, **more):
        _, data, _, _ = pack([{**SPAN, "schedule": schedule, **more}])
        return [f"{i['severity']} {i['path']}: {i['message']}" for i in palace.logic_issues(data) if "schedule" in i["path"]]

    def test_same_messages_as_the_mod(self):
        self.assertEqual(self.issues([{"afterNight": 3, "do": "sunk"}, {"every": 2, "from": 1, "until": 3, "do": "toggle", "if": "night > 1"}, {"beforeNight": 1, "do": "stop"}]), [])
        for entry, text in (({"do": "sunk"}, "exactly one of"), ({"afterNight": 1}, "needs what to do"), ({"afterNight": 4, "do": "sunk"}, "never runs"),
                            ({"beforeNight": 0, "do": "sunk"}, "count from 1"), ({"every": 0, "do": "sunk"}, "1 or more"),
                            ({"every": 2, "from": 5, "until": 4, "do": "sunk"}, "it never runs"), ({"afterNight": 1, "do": "sunken"}, 'nothing here answers "sunken" (did you mean "sunk"?)'),
                            ({"afterNight": 1, "do": "sunk", "if": "night +"}, ".if")):
            self.assertTrue(any(text in x for x in self.issues([entry])), f"{entry}: {self.issues([entry])}")

    def test_a_closed_line_with_enemies(self):
        _, data, _, _ = pack([], {"line:south": {"schedule": [{"beforeNight": 1, "do": "disable"}, {"beforeNight": 3, "do": "enable"}]}})
        found = [i["message"] for i in palace.logic_issues(data) if "schedule" in i["path"]]
        self.assertEqual([m[:35] for m in found], ["night 1 sends enemies from south, b", "night 2 sends enemies from south, b"])


if __name__ == "__main__":
    unittest.main()
