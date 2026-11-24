#!/usr/bin/env python3
"""Update the three shipped green relic recipe titles in the protected shop catalog."""

import argparse
import json
from copy import deepcopy
from pathlib import Path

from install_relic_supplies import offers_by_id, verified_row
from storage_admin import AdminError, Console, RECORDS, read_json, write_json_new


RECIPE_NAMES = {
    "recipe_relic_capacitor_green": "Конденсатор",
    "recipe_relic_bastion_green": "Печать бастиона",
    "recipe_relic_echo_green": "Эхо жизни",
}


def update_titles(console, expected_version=None, backup=None):
    row = verified_row(console, "shop")
    value = deepcopy(row["value"])
    if value.get("schema") != 1:
        raise AdminError("Incompatible shop catalog schema")
    offers = offers_by_id(value["offers"])
    changes = []
    for offer_id, name in RECIPE_NAMES.items():
        if offer_id not in offers:
            raise AdminError(f"Missing green relic recipe {offer_id}")
        offer = offers[offer_id]
        old_title, new_title = f"Рецепт «{name}»", f"Рецепт «{name} I»"
        if offer["title"] == old_title:
            offer["title"] = new_title
            changes.append(offer_id)
        elif offer["title"] != new_title:
            raise AdminError(f"Review the custom title for green relic recipe {offer_id}")
    if not changes:
        return {"mode": "unchanged", "changes": changes}
    if expected_version is None:
        return {"mode": "planned", "changes": changes, "version": row["version"]}
    if expected_version != row["version"]:
        raise AdminError("Shop catalog changed since preflight")
    write_json_new(backup, row)
    console.write(*RECORDS["shop"], value, expected_version)
    if verified_row(console, "shop")["value"] != value:
        raise AdminError("Green relic recipe titles could not be confirmed")
    return {"mode": "updated", "changes": changes, "verifiedReadback": True}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", required=True)
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--expect-version")
    parser.add_argument("--backup", type=Path)
    args = parser.parse_args()
    if bool(args.expect_version) != bool(args.backup):
        parser.error("Apply requires the preflight version and a new backup path.")
    config = read_json(args.config)["console"]
    console = Console(args.url)
    try:
        console.login(config["username"], config["password"])
        print(json.dumps(update_titles(console, args.expect_version, args.backup)))
    finally:
        console.close()


if __name__ == "__main__":
    try:
        main()
    except (AdminError, KeyError, TypeError, ValueError, OSError) as error:
        raise SystemExit(str(error))
