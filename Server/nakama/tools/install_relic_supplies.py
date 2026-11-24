#!/usr/bin/env python3
"""Append the relic and supplies definitions and offers without replacing live entries."""

import argparse
import json
from copy import deepcopy
from pathlib import Path

from storage_admin import AdminError, Console, RECORDS, SYSTEM_USER_ID, read_json, write_json_new


TIERS = ("green", "blue", "purple", "gold")
RELICS = ("capacitor", "bastion", "echo")
SUPPLIES = ("scroll_pve_frenzy", "mead_tournament", "avicenna_postulates")
EQUIPMENT = {f"relic_{family}_{tier}" for family in RELICS for tier in TIERS}
RECIPES = {"recipe_" + item for item in EQUIPMENT}
OFFERS = set(SUPPLIES) | {f"recipe_relic_{family}_green" for family in RELICS}
OLD_RACE = "Бомбочка снимает у соперника 2 маны плюс ещё 1 за каждые 5 ходов игрока"
NEW_RACE = "Бонус к мане(каждые 5 ходов) распространяется и на бомбочки"


def offers_by_id(offers):
    if not isinstance(offers, list):
        raise AdminError("Expected a list of shop offers")
    result = {}
    for offer in offers:
        if not isinstance(offer, dict) or not isinstance(offer.get("id"), str) or offer["id"] in result:
            raise AdminError("Shop offer identifiers are missing or duplicated")
        result[offer["id"]] = offer
    return result


def merge_items(current, canonical):
    definitions = current.get("items")
    if type(current.get("version")) is not int or not isinstance(definitions, dict) or not definitions:
        raise AdminError("The live item catalog is missing or malformed")
    result = deepcopy(current)
    sources = canonical["items"]
    added = []
    for item_id in sorted(EQUIPMENT | RECIPES | set(SUPPLIES)):
        definition = sources.get(item_id)
        expected_kind = "equipment" if item_id in EQUIPMENT else "recipe" if item_id in RECIPES else "consumable"
        if not isinstance(definition, dict) or definition.get("kind") != expected_kind:
            raise AdminError(f"Missing or incompatible release item {item_id}")
        if item_id in definitions:
            if definitions[item_id] != definition:
                raise AdminError(f"The live definition for {item_id} differs")
        else:
            result["items"][item_id] = deepcopy(definition)
            added.append(item_id)
    if added:
        result["version"] = max(current["version"] + 1, canonical["version"])
    return result, added


def merge_shop(current, canonical):
    if current.get("schema") != 1 or canonical.get("schema") != 1:
        raise AdminError("The live or release shop catalog has an incompatible schema")
    previous = offers_by_id(current["offers"])
    sources = offers_by_id(canonical["offers"])
    if not previous:
        raise AdminError("Refusing to replace an empty live shop")
    result = deepcopy(current)
    result_by_id = offers_by_id(result["offers"])
    changed = []
    for offer in canonical["offers"]:
        offer_id = offer["id"]
        if offer_id not in OFFERS:
            continue
        if offer_id in previous:
            existing = result_by_id[offer_id]
            if offer_id == "mead_tournament" and existing.get("title") == "Медовуха" and offer.get("title") == "Медок":
                existing["title"] = offer["title"]
                changed.append(offer_id)
            if existing != offer:
                raise AdminError(f"The live offer for {offer_id} differs")
        else:
            result["offers"].append(deepcopy(offer))
            changed.append(offer_id)
    if not OFFERS <= sources.keys() or len(result["offers"]) > 64:
        raise AdminError("Missing release offers or oversized shop catalog")
    return result, changed


def update_aura_copy(current):
    result = deepcopy(current)
    for slot in result.get("schedule", []):
        if slot.get("id") == "core-race" and isinstance(slot.get("description"), str) and OLD_RACE in slot["description"]:
            slot["description"] = slot["description"].replace(OLD_RACE, NEW_RACE, 1)
            return result, ["core-race"]
    return result, []


def verified_row(console, name):
    collection, key = RECORDS[name]
    row = console.read(collection, key)
    if (not isinstance(row, dict) or row.get("collection") != collection or row.get("key") != key
            or row.get("user_id", row.get("userId")) != SYSTEM_USER_ID
            or row.get("permission_read", 0) != 0 or row.get("permission_write", 0) != 0
            or not isinstance(row.get("value"), dict) or not row.get("version") or row["version"] == "*"):
        raise AdminError(f"Expected the protected live {name} record")
    return row


def install(console, item_catalog, shop_catalog, expected=None, backups=None):
    records = ("items", "shop", "aura")
    before = {name: verified_row(console, name) for name in records}
    planned = {
        "items": merge_items(before["items"]["value"], item_catalog),
        "shop": merge_shop(before["shop"]["value"], shop_catalog),
        "aura": update_aura_copy(before["aura"]["value"]),
    }
    versions = {name: row["version"] for name, row in before.items()}
    changes = {name: planned[name][1] for name in records}
    if expected is None:
        return {"mode": "preflight", "versions": versions, "changes": changes}
    if versions != expected:
        raise AdminError("Storage changed since preflight")
    for name in records:
        if changes[name]:
            write_json_new(backups / f"{name}-before.json", before[name])
    applied = []
    try:
        for name in records:
            if not changes[name]:
                continue
            console.write(*RECORDS[name], planned[name][0], versions[name])
            applied.append(name)
            if verified_row(console, name)["value"] != planned[name][0]:
                raise AdminError(f"The {name} update could not be confirmed")
    except Exception as error:
        raise AdminError(f"Stopped after confirmed writes {applied}. Keep the backups and re-run preflight.") from error
    return {"mode": "applied", "changes": changes, "verifiedReadback": True}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", required=True)
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--items", type=Path, required=True)
    parser.add_argument("--shop", type=Path, required=True)
    parser.add_argument("--apply-plan", type=Path)
    parser.add_argument("--backup-dir", type=Path)
    args = parser.parse_args()
    if bool(args.apply_plan) != bool(args.backup_dir):
        parser.error("Apply requires a preflight plan and a backup directory.")
    config = read_json(args.config)["console"]
    console = Console(args.url)
    try:
        console.login(config["username"], config["password"])
        expected = read_json(args.apply_plan)["versions"] if args.apply_plan else None
        print(json.dumps(install(console, read_json(args.items), read_json(args.shop), expected, args.backup_dir)))
    finally:
        console.close()


if __name__ == "__main__":
    try:
        main()
    except (AdminError, KeyError, TypeError, ValueError, OSError) as error:
        raise SystemExit(str(error))
