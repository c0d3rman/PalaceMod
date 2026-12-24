"""Level resources in palace.py: the offline checks (the same cases as the C# validator) and the ops."""
import json
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from test_palace_behaviour import ROOT, fresh, logic_issues, palace  # noqa: E402

CASES = json.loads((ROOT / "tests" / "resource-cases.json").read_text())


class Checks(unittest.TestCase):
    def test_good_pack_is_clean(self):
        self.assertEqual([i for i in logic_issues(CASES["good"])], [])

    def test_bad_pack_reports_every_problem(self):
        issues = logic_issues(CASES["bad"])
        self.assertEqual(sorted(i["path"] for i in issues if i["severity"] == "error"), CASES["errors"])
        self.assertEqual(sorted(i["path"] for i in issues if i["severity"] == "warning"), CASES["warnings"])


class ResourceOps(unittest.TestCase):
    def test_ops(self):
        data, ops = fresh()
        level = data["levels"][0]
        slot = "Castle"
        ops.run([{"op": "resource", "id": "cores", "name": "Core", "cap": 20},
                 {"op": "set_slot", "slot": slot, "costs": [3, None, 10]},
                 {"op": "set_slot", "slot": slot, "pay": [None, {"cores": 2}], "income": [{"cores": 1}]}])
        self.assertEqual(level["logic"]["resources"], [{"id": "cores", "name": "Core", "cap": 20}])
        entry = level["buildSlots"]["edit"][0]
        self.assertEqual(entry["upgrades"], [{"cost": 3, "income": {"cores": 1}}, {"pay": {"cores": 2}}, {"cost": 10}])
        ops.run([{"op": "set_slot", "slot": slot, "costs": [4]}])   # prices change, the rest stays
        self.assertEqual(entry["upgrades"], [{"cost": 4, "income": {"cores": 1}}, {"pay": {"cores": 2}}])
        ops.run([{"op": "attach", "key": "slot:" + slot, "boosts": [{"id": "v", "status": "s", "pay": {"cores": 1}}]}])
        self.assertEqual(level["logic"]["attach"]["slot:" + slot]["boosts"][0]["id"], "v")
        self.assertEqual(ops.night({"spawns": [{"unit": "vanilla:x", "line": "Spawn 1", "drops": [{"resource": "cores"}]}]})["spawns"][0]["drops"], [{"resource": "cores"}])
        ops.run([{"op": "resource", "id": "cores", "remove": True}])
        self.assertEqual(level["logic"]["resources"], [])


if __name__ == "__main__":
    unittest.main()
