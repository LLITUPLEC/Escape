#!/usr/bin/env python3
"""Prepare a versioned Storage update from an exported achievement catalog value.

Export and apply with storage_admin.py. This tool only writes a new local JSON file.
"""
import argparse
from copy import deepcopy
import json
from pathlib import Path
import sys
import time

from append_achievement_catalog import index_entries
from storage_admin import AdminError, read_json, validate_value, write_json_new


CHAIN_IDS = (
    "dnn.flower_bets", "dnn.petard_50", "sl.blocked_damage", "sl.critical_hits",
    "obs.cleanse_fistula", "obs.wipe_soot", "obs.sever_vein",
    "res.ore_earned", "res.gold_earned", "res.matter_earned", "res.gold_spent", "res.ore_spent", "res.matter_spent",
    "res.tournament_ore_earned", "res.tournament_gold_earned", "res.tournament_ore_spent", "res.tournament_gold_spent",
)


def migrate_catalog(value, timestamp):
    validate_value("achievements", value)
    migrated = deepcopy(value)
    chains = index_entries(migrated["chains"], "chains")
    missing = sorted(set(CHAIN_IDS) - chains.keys())
    if missing:
        raise AdminError(f"Missing achievement chains: {', '.join(missing)}")

    changed = []
    for chain_id in CHAIN_IDS:
        chain = chains[chain_id]
        for step in chain["steps"]:
            if not isinstance(step, dict) or type(step.get("threshold_delta")) is not int or step["threshold_delta"] <= 0:
                raise AdminError(f"Invalid threshold in achievement chain: {chain_id}")
        mode = chain.get("threshold_mode", "cumulative_delta")
        if mode == "cumulative_delta":
            continue
        if mode != "absolute_total":
            raise AdminError(f"Unexpected threshold mode in achievement chain: {chain_id}")
        chain["threshold_mode"] = "cumulative_delta"
        changed.append(chain_id)

    if changed:
        previous = migrated.get("updated_at")
        migrated["updated_at"] = max(timestamp, previous + 1) if type(previous) is int else timestamp
    return migrated, changed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="Catalog value exported by storage_admin.py read achievements --out")
    parser.add_argument("--output", type=Path, help="New local file for the migrated catalog")
    args = parser.parse_args()
    migrated, changed = migrate_catalog(read_json(args.input), int(time.time()))
    if args.output is not None and changed:
        write_json_new(args.output, migrated)
    print(json.dumps({"changed_ids": changed, "output_written": bool(args.output and changed)}))


if __name__ == "__main__":
    try:
        main()
    except (AdminError, OSError, ValueError) as error:
        print(f"ERROR: {error}", file=sys.stderr)
        sys.exit(1)
