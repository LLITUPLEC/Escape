#!/usr/bin/env python3
"""Update the shipped Mead description in the protected shop catalog."""

import argparse
import json
from copy import deepcopy
from pathlib import Path

from install_relic_supplies import offers_by_id, verified_row
from storage_admin import AdminError, Console, RECORDS, read_json, write_json_new


OFFER_ID = "mead_tournament"
DESCRIPTIONS = {
    percent: f"В следующем турнире награда за победу на {percent}% больше после прогнозов. При поражении действие заканчивается."
    for percent in (30, 60)
}


def update_description(console, target_percent, expected_version=None, backup=None):
    target = DESCRIPTIONS.get(target_percent)
    if target is None:
        raise AdminError("Expected a shipped Mead percentage (30 or 60)")
    row = verified_row(console, "shop")
    value = deepcopy(row["value"])
    if value.get("schema") != 1:
        raise AdminError("Incompatible shop catalog schema")
    offer = offers_by_id(value["offers"]).get(OFFER_ID)
    if offer is None:
        raise AdminError("The live shop catalog does not contain Mead")
    description = offer.get("description")
    version = row["version"]
    if description == target:
        return {"mode": "unchanged", "version": version}
    if description not in DESCRIPTIONS.values():
        return {"mode": "preserved_custom_description", "version": version}
    if expected_version is None:
        return {"mode": "planned", "version": version}
    if expected_version != version:
        raise AdminError("Shop catalog changed since preflight")
    offer["description"] = target
    write_json_new(backup, row)
    console.write(*RECORDS["shop"], value, version)
    if verified_row(console, "shop")["value"] != value:
        raise AdminError("The Mead description update could not be confirmed")
    return {"mode": "updated", "verifiedReadback": True}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", required=True)
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--target-percent", type=int, choices=tuple(DESCRIPTIONS), required=True)
    parser.add_argument("--expect-version")
    parser.add_argument("--backup", type=Path)
    args = parser.parse_args()
    if bool(args.expect_version) != bool(args.backup):
        parser.error("Apply requires the preflight version and a new backup path.")
    config = read_json(args.config)["console"]
    console = Console(args.url)
    try:
        console.login(config["username"], config["password"])
        print(json.dumps(update_description(console, args.target_percent, args.expect_version, args.backup)))
    finally:
        console.close()


if __name__ == "__main__":
    try:
        main()
    except (AdminError, KeyError, TypeError, ValueError, OSError) as error:
        raise SystemExit(str(error))
