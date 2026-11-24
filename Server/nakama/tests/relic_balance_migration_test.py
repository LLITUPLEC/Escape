"""Exercise a versioned relic rebalance with simulated protected Storage."""

import sys
import tempfile
import unittest
from copy import deepcopy
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from install_relic_balance import POWERS, TIERS, install, merge
from storage_admin import AdminError, RECORDS, SYSTEM_USER_ID, read_json


class ConsoleFixture:
    def __init__(self, value):
        collection, key = RECORDS["items"]
        self.row = {"collection": collection, "key": key, "user_id": SYSTEM_USER_ID,
                    "permission_read": 0, "permission_write": 0, "version": "baseline", "value": deepcopy(value)}
        self.writes = []
        self.drop_write = False

    def read(self, collection, key):
        assert (collection, key) == RECORDS["items"]
        return deepcopy(self.row)

    def write(self, collection, key, value, expected):
        assert (collection, key) == RECORDS["items"] and expected == self.row["version"]
        self.writes.append(deepcopy(value))
        if not self.drop_write:
            self.row["value"] = deepcopy(value)
            self.row["version"] = "next"


class RelicBalanceMigrationTest(unittest.TestCase):
    def setUp(self):
        self.target = read_json(ROOT / "data" / "duel_match3_item_defs.json")
        self.initial = deepcopy(self.target)
        self.initial["version"] = 12
        for family, (old, _) in POWERS.items():
            for tier, amount in zip(TIERS, old, strict=True):
                self.initial["items"][f"relic_{family}_{tier}"]["relic_power"] = amount
        self.initial["items"]["relic_echo_gold"]["craft_gold"] = 9876
        self.initial["items"]["item_custom"] = {"kind": "material"}
        self.console = ConsoleFixture(self.initial)

    def test_applies_only_changes_and_verifies_readback(self):
        plan = install(self.console, self.target)
        self.assertEqual(len(plan["changes"]), 6)
        self.assertEqual(plan["catalog_version"], 13)
        self.assertEqual(self.console.writes, [])
        with tempfile.TemporaryDirectory() as directory:
            backup = Path(directory) / "before.json"
            result = install(self.console, self.target, plan, backup)
            self.assertTrue(result["verifiedReadback"])
            self.assertEqual(read_json(backup)["value"], self.initial)
        live = self.console.row["value"]["items"]
        self.assertEqual(live["relic_echo_gold"]["craft_gold"], 9876)
        self.assertEqual(live["item_custom"], {"kind": "material"})
        self.assertEqual(live["relic_bastion_purple"]["relic_power"], 25)
        self.assertEqual(live["relic_echo_gold"]["relic_power"], 80)
        self.assertEqual(install(self.console, self.target)["changes"], {})

    def test_unexpected_live_or_target_values_fail(self):
        live = deepcopy(self.initial)
        live["items"]["relic_bastion_purple"]["relic_power"] = 21
        with self.assertRaisesRegex(AdminError, "Unexpected live power"):
            merge(live, self.target)
        self.target["items"]["relic_bastion_gold"]["relic_power"] = 90
        with self.assertRaisesRegex(AdminError, "Wrong target power"):
            merge(self.initial, self.target)

    def test_changed_storage_version_prevents_backup_and_write(self):
        plan = install(self.console, self.target)
        self.console.row["version"] = "concurrent"
        with tempfile.TemporaryDirectory() as directory:
            backup = Path(directory) / "before.json"
            with self.assertRaisesRegex(AdminError, "changed since preflight"):
                install(self.console, self.target, plan, backup)
            self.assertFalse(backup.exists())
        self.assertEqual(self.console.writes, [])

    def test_readback_disagreement_preserves_backup(self):
        self.console.drop_write = True
        plan = install(self.console, self.target)
        with tempfile.TemporaryDirectory() as directory:
            backup = Path(directory) / "before.json"
            with self.assertRaisesRegex(AdminError, "could not be confirmed"):
                install(self.console, self.target, plan, backup)
            self.assertEqual(read_json(backup)["value"], self.initial)


if __name__ == "__main__":
    unittest.main()
