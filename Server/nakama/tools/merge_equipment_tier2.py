#!/usr/bin/env python3
"""Prepare an offline, additive merge of equipment Tier 2 and optionally Tier 3."""

import argparse
from copy import deepcopy
from decimal import Decimal
import json
from pathlib import Path

from storage_admin import AdminError, read_json, strict_json, write_json_new


CATALOG = Path(__file__).resolve().parents[1] / "data/duel_match3_item_defs.json"
QUALITIES = {"normal", "rare", "epic", "legendary"}
SLOTS = {"Helmet", "Shoulders", "Chest", "Gloves", "Legs", "Feet", "WeaponLeft", "WeaponRight"}
IDENTITY = ("kind", "tier", "quality", "slot")
INTEGER_STATS = ("hp", "damage", "armor", "healing")
RATIO_STAT = "crit_chance"


def promoted_definitions(items, target_tier):
    source_tier = target_tier - 1
    source_prefix, target_prefix = f"eq_t{source_tier}_", f"eq_t{target_tier}_"
    sources = {key: item for key, item in items.items() if key.startswith(source_prefix)}
    combinations = {(item["quality"], item["slot"]) for item in sources.values()}
    if len(sources) != 32 or combinations != {(quality, slot) for quality in QUALITIES for slot in SLOTS}:
        raise AdminError(f"Expected the 32 canonical Tier {source_tier} equipment definitions")
    targets = {}
    for key, item in sources.items():
        if item["kind"] != "equipment" or item["tier"] != source_tier:
            raise AdminError(f"Unexpected equipment identity for {key}")
        if any(type(item[stat]) is not int or item[stat] < 0 for stat in INTEGER_STATS):
            raise AdminError(f"Invalid integer stat for {key}")
        targets[target_prefix + key.removeprefix(source_prefix)] = {
            "kind": "equipment",
            "slot": item["slot"],
            "tier": target_tier,
            "quality": item["quality"],
            **{stat: (item[stat] * 3 + 1) // 2 for stat in INTEGER_STATS},
            RATIO_STAT: float(Decimal(str(item[RATIO_STAT])) * Decimal("1.5")),
            "sale_price": item["sale_price"],
        }
    return targets


def merge_catalog(current, canonical, *, through_tier=2):
    if not isinstance(current, dict) or not isinstance(current.get("items"), dict):
        raise AdminError("Expected an existing item catalog")
    if through_tier not in (2, 3):
        raise AdminError("Promotion catalog supports Tier 2 or 3")

    merged, added = deepcopy(current), []
    for tier in range(2, through_tier + 1):
        targets = promoted_definitions(canonical, tier)
        prefix = f"eq_t{tier}_"
        stored_targets = {key: item for key, item in canonical.items() if key.startswith(prefix)}
        if stored_targets != targets:
            raise AdminError(f"The canonical Tier {tier} definitions disagree with Tier {tier - 1}")

        for key, target in targets.items():
            source_id = f"eq_t{tier - 1}_" + key.removeprefix(prefix)
            source = merged["items"].get(source_id)
            if not isinstance(source, dict) or any(source.get(field) != canonical[source_id][field] for field in IDENTITY):
                raise AdminError(f"Unexpected equipment identity for {source_id}")
            if any(source.get(stat, 0) != canonical[source_id][stat] for stat in (*INTEGER_STATS, RATIO_STAT)):
                raise AdminError(f"Existing combat stats differ for {source_id}")

            if key in merged["items"]:
                if merged["items"][key] != target:
                    raise AdminError(f"Existing definition differs for {key}")
            else:
                merged["items"][key] = target
                added.append(key)
    return merged, sorted(added)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="Value or Storage export of the existing item catalog")
    parser.add_argument("--through-tier", type=int, choices=(2, 3), default=2, help="Highest equipment tier to include")
    parser.add_argument("--output", type=Path, help="New file for the merged catalog value")
    args = parser.parse_args()
    try:
        current = read_json(args.input)
        if isinstance(current, dict) and "value" in current:
            current = current["value"]
        if isinstance(current, str):
            current = strict_json(current)
        merged, added = merge_catalog(current, read_json(CATALOG)["items"], through_tier=args.through_tier)
        if args.output:
            write_json_new(args.output, merged)
    except (AdminError, OSError, TypeError, ValueError, KeyError) as error:
        parser.exit(1, f"ERROR: {error}\n")
    print(json.dumps({"added_ids": added, "output_written": args.output is not None}))


if __name__ == "__main__":
    main()
