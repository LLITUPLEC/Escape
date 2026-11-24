#!/usr/bin/env python3
"""Prepare an offline catalog merge limited to the 32 T1 equipment durations."""

import argparse
from copy import deepcopy
import json
from pathlib import Path

from storage_admin import AdminError, read_json, strict_json, write_json_new

DATA = Path(__file__).resolve().parents[1] / "data"


def merge_catalog(current):
    if not isinstance(current, dict) or not isinstance(current.get("items"), dict):
        raise AdminError("Expected an existing item catalog")
    canonical = read_json(DATA / "duel_match3_item_defs.json")["items"]
    policy = read_json(DATA / "equipment_craft_time_policy.json")
    step = policy["step_minutes"]
    durations = policy["minutes_by_quality"]
    targets = {key: item for key, item in canonical.items() if key.startswith("eq_t1_")}
    if len(targets) != 32:
        raise AdminError("Expected exactly 32 T1 equipment definitions in the source catalog")

    merged, changed = deepcopy(current), []
    for key, target in targets.items():
        item = merged["items"].get(key)
        identity = ("kind", "tier", "quality", "slot", "craft_recipe_id")
        if not isinstance(item, dict) or any(item.get(field) != target[field] for field in identity):
            raise AdminError(f"Unexpected equipment identity for {key}")
        old = durations[target["quality"]]["previous"]
        new = target["craft_minutes"]
        current_minutes = item.get("craft_minutes")
        if type(new) is not int or new < old or new % step:
            raise AdminError(f"Invalid target duration for {key}")
        if type(current_minutes) is not int or current_minutes not in (old, new):
            raise AdminError(f"Unknown/custom duration for {key}, merge stopped before writing")
        if current_minutes != new:
            item["craft_minutes"] = new
            changed.append(key)
    return merged, sorted(changed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="Value or Storage export of the current item catalog")
    parser.add_argument("--output", type=Path, help="New file for the merged catalog value")
    args = parser.parse_args()
    try:
        current = read_json(args.input)
        if isinstance(current, dict) and "value" in current:
            current = current["value"]
        if isinstance(current, str):
            current = strict_json(current)
        merged, changed = merge_catalog(current)
        if args.output:
            write_json_new(args.output, merged)
    except (AdminError, OSError, TypeError, ValueError, KeyError) as error:
        parser.exit(1, f"ERROR: {error}\n")
    print(json.dumps({"changed_ids": changed, "output_written": args.output is not None}))


if __name__ == "__main__":
    main()
