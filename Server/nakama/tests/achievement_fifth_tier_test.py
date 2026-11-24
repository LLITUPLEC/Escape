from copy import deepcopy
from pathlib import Path
import sys
import unittest

NAKAMA = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(NAKAMA / "tools"))
from extend_achievement_tiers import migrate_catalog
from storage_admin import read_json


class FifthTierTest(unittest.TestCase):
    def setUp(self):
        self.current = read_json(NAKAMA / "data/achievement_catalog.example.json")
        self.before = deepcopy(self.current)
        for row in self.before["chains"]:
            if len(row["steps"]) == 5:
                row["steps"].pop()
        self.before["updated_at"] -= 1

    def test_canonical_and_bundled_targets_and_rewards(self):
        self.assertEqual(read_json(NAKAMA.parents[1] / "Assets/_Project/Resources/Expedition/AchievementCatalog.json"),
                         self.current)
        self.assertEqual(migrate_catalog(self.before, self.current["updated_at"]), self.current)
        self.assertEqual(migrate_catalog(self.current, self.current["updated_at"] + 1), self.current)
        chains = {r["id"]: r["steps"] for r in self.current["chains"]}
        two = chains.pop("dnn.win_1hp")
        self.assertEqual(len(two), 2)
        self.assertEqual(len(chains), 39)
        for chain, steps in chains.items():
            self.assertEqual(len(steps), 5, chain)
            self.assertEqual(steps[4]["threshold_delta"], steps[3]["threshold_delta"] * 10)
            self.assertTrue(all(r["value"] > 0 and not r["type"].startswith("armor") for r in steps[4]["rewards"]))
        self.assertEqual(chains["obs.cross"][4]["rewards"], [{"type": "hp_flat", "value": 300}])
        self.assertEqual(chains["obs.cross"][4]["threshold_delta"], 5000)
        self.assertEqual(sum(s["threshold_delta"] for s in chains["obs.cross"]), 5810)

    def test_armor_fixes_and_operator_edits_are_idempotent(self):
        rows = {r.pop("id"): r for r in self.before["chains"]}
        self.before["chains"] = rows
        for step, value in zip(rows["sl.blocked_damage"]["steps"], (50, 150, 300, .05)):
            step["rewards"][0]["value"] = value
        rows["dnn.triple_extra"]["steps"][1]["rewards"][0]["value"] = 300
        rows["obs.cross"]["steps"][3]["threshold_delta"] = 700
        rows["obs.cross"]["steps"][3]["description_ru"] = "Использовать крест 700 раз"
        self.before["custom"] = ["preserved"]
        old = deepcopy(self.before)
        migrated = migrate_catalog(self.before, 0)
        self.assertEqual(self.before, old)
        self.assertEqual(migrated["custom"], ["preserved"])
        changes = migrated["chains"]
        self.assertEqual(changes["dnn.triple_extra"]["steps"][1]["rewards"][0]["value"], 100)
        self.assertEqual([s["rewards"][0]["value"] for s in changes["sl.blocked_damage"]["steps"][:4]],
                         [10, 50, 150, .03])
        self.assertEqual(changes["obs.cross"]["steps"][4]["threshold_delta"], 7000)
        self.assertEqual(changes["obs.cross"]["steps"][:4], old["chains"]["obs.cross"]["steps"])
        self.assertEqual(migrate_catalog(migrated, migrated["updated_at"] + 30), migrated)


if __name__ == "__main__":
    unittest.main()
