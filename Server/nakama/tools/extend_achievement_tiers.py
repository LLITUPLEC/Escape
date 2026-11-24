"""Create the fifth-tier update from the exported Storage catalog, preserving operator edits."""
import argparse
from copy import deepcopy
from decimal import Decimal
import re
import time
from pathlib import Path

from append_achievement_catalog import index_entries
from storage_admin import AdminError, read_json, validate_value, write_json_new


LABELS = {
    "hp_flat": "к здоровью", "damage_flat": "к урону", "heal_flat": "к лечению",
    "armor_flat": "к броне", "hp_pct": "% к здоровью", "armor_pct": "% к броне",
    "damage_pct": "% к урону", "heal_pct": "% к лечению", "crit_flat": " п. п. к шансу критического удара",
    "gold": "золота", "ore": "руды", "matter": "материи",
}


def number(value):
    text = f"{value:,f}"
    if "." in text:
        text = text.rstrip("0").rstrip(".")
    return text.replace(",", "\u00a0").replace(".", ",")


def reward_text(rewards):
    labels = []
    for reward in rewards:
        kind, value = reward["type"], Decimal(str(reward["value"]))
        if kind.endswith("_pct") or kind == "crit_flat":
            labels.append("+" + number(value * 100) + LABELS[kind])
        else:
            labels.append("+" + number(value) + " " + LABELS[kind])
    return "Награда: " + " и ".join(labels)


def fifth_rewards(rewards):
    totals = {}
    for reward in rewards:
        kind = reward["type"]
        amount = Decimal(str(reward["value"]))
        if kind in ("armor_flat", "hp_flat", "damage_flat", "heal_flat"):
            multiplier = 3 if kind == "armor_flat" else 2
            cap = 300 if kind in ("armor_flat", "hp_flat") else 200
            value = min(cap, int(amount * multiplier))
        elif kind.endswith("_pct") and kind in LABELS:
            value = min(Decimal(".05"), amount + Decimal(".01"))
        elif kind == "crit_flat":
            value = min(Decimal(".025"), amount + Decimal(".005"))
        elif kind in ("gold", "ore", "matter"):
            value = int(amount * 2)
        else:
            raise AdminError(f"Unsupported fourth-tier reward: {kind}")
        if value <= 0:
            raise AdminError(f"Expected positive reward: {kind}")
        replacement = {"armor_flat": "hp_flat", "armor_pct": "hp_pct"}.get(kind, kind)
        totals[replacement] = totals.get(replacement, 0) + value
    if not totals:
        raise AdminError("Empty fourth-tier reward")
    return [{"type": kind, "value": float(v) if isinstance(v, Decimal) else v} for kind, v in totals.items()]


def fifth_step(chain):
    previous = chain["steps"][-1]
    threshold = previous["threshold_delta"]
    if type(threshold) is not int or threshold <= 0:
        raise AdminError("Fourth tier requires a positive integer target")
    target = threshold * 10
    required = target if chain.get("threshold_mode") == "absolute_total" else (
        target + sum(step["threshold_delta"] for step in chain["steps"]))
    if required > 2_147_483_647:
        raise AdminError("Tier target exceeds the supported client counter")
    # A description can include a floor, damage per hit or a match length. Replace only the tier count.
    description = previous["description_ru"]
    rendered = f"{target:,}".replace(",", "\u00a0")
    before = re.escape(str(threshold))
    grouped = re.escape(f"{threshold:,}").replace(",", r"[ \u00a0\u202f]")
    pattern = rf"(?<!\d)(?:{before}|{grouped})(?!\d)"
    description, changes = re.subn(pattern, rendered, description, count=1)
    if not changes:
        description += f" ({rendered} раз)"
    rewards = fifth_rewards(previous["rewards"])
    return {"threshold_delta": target, "description_ru": description,
            "reward_text_ru": reward_text(rewards), "rewards": rewards}


def adjust_armor(step, kind, value):
    matches = [reward for reward in step["rewards"] if reward["type"] == kind]
    if len(matches) != 1:
        raise AdminError(f"Expected one {kind} reward in a corrected armor tier")
    matches[0]["value"] = value
    if len(step["rewards"]) == 1:
        step["reward_text_ru"] = reward_text(step["rewards"])
    else:
        # In a customized mixed reward, leave the rest of the description intact.
        correct = reward_text(matches).removeprefix("Награда: ")
        label, count = re.subn(r"\+\d+(?:[.,]\d+)?\s*%?\s*(?:к\s+)?брон[ие]", correct,
                               step["reward_text_ru"], count=1, flags=re.IGNORECASE)
        if not count:
            raise AdminError("Could not identify armor in the mixed reward label")
        step["reward_text_ru"] = label


def migrate_catalog(value, timestamp):
    validate_value("achievements", value)
    result = deepcopy(value)
    chains = index_entries(result["chains"], "chains")
    for name in ("dnn.triple_extra", "sl.blocked_damage"):
        if name not in chains:
            raise AdminError(f"Missing armor achievement: {name}")
    adjust_armor(chains["dnn.triple_extra"]["steps"][1], "armor_flat", 100)
    sturdy = chains["sl.blocked_damage"]["steps"]
    for step, amount in zip(sturdy[:3], (10, 50, 150), strict=True):
        adjust_armor(step, "armor_flat", amount)
    adjust_armor(sturdy[3], "armor_pct", .03)
    for name, chain in chains.items():
        steps = chain["steps"]
        if name in ("obs.cross", "obs.square") and len(steps) >= 4:
            step = steps[3]
            if step["rewards"] == [{"type": "hp_flat", "value": 190}] and step["reward_text_ru"] == "Награда: +140 к здоровью":
                step["reward_text_ru"] = reward_text(step["rewards"])
        if len(steps) == 4:
            steps.append(fifth_step(chain))
    if result != value:
        result["updated_at"] = max(int(value.get("updated_at", 0)) + 1, timestamp)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    value = read_json(args.input)
    migrated = migrate_catalog(value, int(time.time()))
    if migrated != value:
        write_json_new(args.output, migrated)
        print("Updated catalog saved", args.output)
    else:
        print("Catalog is already current")


if __name__ == "__main__":
    main()
