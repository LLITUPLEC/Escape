"""Regression checks for the delta-threshold migration and canonical game data."""
from copy import deepcopy
from itertools import accumulate
from pathlib import Path
import sys
import unittest

NAKAMA = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(NAKAMA / "tools"))
from migrate_achievement_thresholds import CHAIN_IDS, migrate_catalog
from storage_admin import AdminError, read_json


CANONICAL = read_json(NAKAMA / "data/achievement_catalog.example.json")


class AchievementThresholdMigrationTest(unittest.TestCase):
    def setUp(self):
        self.old = deepcopy(CANONICAL)
        self.old["updated_at"] = 10
        self.old["chains"].append(dict(self.old["chains"][0], id="custom.medal", threshold_mode="absolute_total"))
        for chain in self.old["chains"]:
            if chain["id"] in CHAIN_IDS:
                chain["threshold_mode"] = "absolute_total"

    def test_all_canonical_chains_count_each_tier_separately(self):
        self.assertEqual(len(CANONICAL["chains"]), 40)
        for chain in CANONICAL["chains"]:
            self.assertEqual(chain["threshold_mode"], "cumulative_delta", chain["id"])
        steps = next(chain["steps"] for chain in CANONICAL["chains"] if chain["id"] == "dnn.petard_50")
        self.assertEqual(list(accumulate(step["threshold_delta"] for step in steps)), [1, 11, 61, 311, 2811])

    def test_only_17_modes_and_catalog_timestamp_change(self):
        before = deepcopy(self.old)
        migrated, changed = migrate_catalog(self.old, 15)
        self.assertEqual(changed, list(CHAIN_IDS))
        self.assertEqual(self.old, before)
        expected = dict(CANONICAL, updated_at=15, chains=CANONICAL["chains"] + [self.old["chains"][-1]])
        self.assertEqual(migrated, expected)
        self.assertEqual(migrate_catalog(migrated, 16), (migrated, []))

    def test_keeps_operator_values_and_old_object_storage(self):
        self.old["chains"] = {chain.pop("id"): chain for chain in self.old["chains"]}
        self.old["chains"]["dnn.petard_50"]["steps"][0]["threshold_delta"] = 2
        self.old["operator_data"] = {"owner": True}
        migrated, _ = migrate_catalog(self.old, 9)
        self.assertEqual(migrated["updated_at"], 11)
        self.assertEqual(migrated["chains"]["dnn.petard_50"]["steps"][0]["threshold_delta"], 2)
        self.assertEqual(migrated["operator_data"], self.old["operator_data"])

    def test_missing_chain_and_unknown_mode_fail_closed(self):
        del self.old["chains"][next(i for i, chain in enumerate(self.old["chains"]) if chain["id"] == "dnn.petard_50")]
        with self.assertRaisesRegex(AdminError, "Missing achievement chains"):
            migrate_catalog(self.old, 15)
        self.old["chains"].append(dict(CANONICAL["chains"][0], id="dnn.petard_50", threshold_mode="unrecognized"))
        with self.assertRaisesRegex(AdminError, "Unexpected threshold mode"):
            migrate_catalog(self.old, 15)


if __name__ == "__main__":
    unittest.main(verbosity=2)
