#!/usr/bin/env python3
"""Change only the published Bastion and Echo powers in the protected item catalog."""

import argparse
import json
from copy import deepcopy
from pathlib import Path

from install_relic_supplies import verified_row
from storage_admin import AdminError, Console, RECORDS, read_json, write_json_new


TIERS = ("green", "blue", "purple", "gold")
POWERS = {
    "bastion": ((10, 15, 20, 25), (10, 15, 25, 40)),
    "echo": ((10, 15, 20, 30), (20, 30, 40, 80)),
}


def power(items, item_id, family):
    definition = items.get(item_id)
    if (not isinstance(definition, dict) or definition.get("kind") != "equipment"
            or definition.get("slot") != "Relic" or definition.get("relic_effect") != family
            or type(definition.get("relic_power")) is not int):
        raise AdminError(f"Missing or incompatible relic definition {item_id}")
    return definition["relic_power"]


def merge(current, canonical):
    if any(type(value.get("version")) is not int or not isinstance(value.get("items"), dict)
           for value in (current, canonical)):
        raise AdminError("Malformed item catalog")
    result = deepcopy(current)
    changes = {}
    for family, (before, after) in POWERS.items():
        for tier, old, new in zip(TIERS, before, after, strict=True):
            item_id = f"relic_{family}_{tier}"
            if power(canonical["items"], item_id, family) != new:
                raise AdminError(f"Wrong target power for {item_id}")
            live = power(current["items"], item_id, family)
            if live == new:
                continue
            if live != old:
                raise AdminError(f"Unexpected live power for {item_id}")
            result["items"][item_id]["relic_power"] = new
            changes[item_id] = {"before": live, "after": new}
    if changes:
        result["version"] = max(current["version"] + 1, canonical["version"])
    return result, changes


def install(console, canonical, expected=None, backup=None):
    row = verified_row(console, "items")
    result, changes = merge(row["value"], canonical)
    plan = {"mode": "preflight", "storage_version": row["version"],
            "catalog_version": result["version"], "changes": changes}
    if expected is None:
        return plan
    if expected != plan:
        raise AdminError("The target or Storage version changed since preflight")
    if changes:
        write_json_new(backup, row)
        console.write(*RECORDS["items"], result, row["version"])
    if verified_row(console, "items")["value"] != result:
        raise AdminError("The item catalog update could not be confirmed")
    return {**plan, "mode": "applied", "verifiedReadback": True}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", required=True)
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--items", type=Path, required=True)
    parser.add_argument("--apply-plan", type=Path)
    parser.add_argument("--backup", type=Path)
    args = parser.parse_args()
    if bool(args.apply_plan) != bool(args.backup):
        parser.error("Apply requires a preflight plan and a new backup path.")
    config = read_json(args.config)["console"]
    console = Console(args.url)
    try:
        console.login(config["username"], config["password"])
        expected = read_json(args.apply_plan) if args.apply_plan else None
        print(json.dumps(install(console, read_json(args.items), expected, args.backup)))
    finally:
        console.close()


if __name__ == "__main__":
    try:
        main()
    except (AdminError, KeyError, TypeError, ValueError, OSError) as error:
        raise SystemExit(str(error))
