"""Read-only audit of all shipping recipe costs and their Unity mirrors. No network."""
import argparse
import json
import math
import re
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Server/nakama/tools'))
from merge_equipment_tier2 import promoted_definitions

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--output', type=Path, default=ROOT / '.cache/qa/equipment-20261028/recipe-audit.json')
args = parser.parse_args()
data = ROOT / 'Server/nakama/data'
items = json.loads((data / 'duel_match3_item_defs.json').read_text(encoding='utf-8-sig'))['items']
policy = json.loads((data / 'equipment_ingot_policy.json').read_text())
craft_time_policy = json.loads((data / 'equipment_craft_time_policy.json').read_text())
qualities = ['normal', 'rare', 'epic', 'legendary']
colors = ['green', 'blue', 'purple', 'gold']
slot_order = ['Helmet', 'Shoulders', 'Chest', 'Gloves', 'Legs', 'Feet', 'WeaponLeft', 'WeaponRight']
recipe_floors = [slot['recipe_floor'] for slot in policy['slots'].values()]
first_floor, last_floor = min(recipe_floors), max(recipe_floors)
mine_drop_source = (ROOT / 'Server/nakama/modules/duel_mine_recipe_drops.lua').read_text(encoding='utf-8-sig')
actual_drop_floors = {slot: int(floor) for floor, slot in re.findall(r'floor\s*=\s*(\d+),\s*slot\s*=\s*"(\w+)"', mine_drop_source)}
assert actual_drop_floors == {slot: budget['recipe_floor'] for slot, budget in policy['slots'].items()}
rows = []
mirrors = {'craftOre': 'craft_ore', 'craftGold': 'craft_gold', 'craftIngotDef': 'craft_ingot_def',
           'craftIngotN': 'craft_ingot_n', 'craftTesseractN': 'craft_tesseract_n',
           'craftItemId': 'craft_item_id', 'craftRecipeId': 'craft_recipe_id', 'craftMinutes': 'craft_minutes'}
for slot, budget in policy['slots'].items():
    previous = None
    for qi, quality in enumerate(qualities):
        matches = [(key, item) for key, item in items.items() if item.get('kind') == 'equipment' and
                   item.get('tier') == 1 and item.get('slot') == slot and item.get('quality') == quality]
        assert len(matches) == 1, (slot, quality, 'equipment count')
        key, item = matches[0]
        recipe_id = f'recipe_drop_t1_{colors[qi]}_{slot}'
        recipe = items[recipe_id]
        assert item['craft_recipe_id'] == recipe_id and recipe['kind'] == 'recipe'
        assert recipe['quality'] == quality and recipe['tier'] == 1 and recipe['recipe_target_slot'] == slot
        assert item.get('craft_item_id', '') == (previous[0] if previous else ''), (key, 'prerequisite')
        duration = craft_time_policy['minutes_by_quality'][quality]
        floor_progress = (budget['recipe_floor'] - first_floor) / (last_floor - first_floor)
        step = craft_time_policy['step_minutes']
        expected_minutes = math.ceil((duration['first'] + (duration['last'] - duration['first']) * floor_progress) / step) * step
        assert item['craft_minutes'] == expected_minutes and expected_minutes >= duration['previous'], (key, 'craft duration')
        assert item['craft_ingot_n'] == budget.get(quality, 0), (key, 'policy')
        assert item.get('craft_ingot_def', '') == (f'ingot_{colors[qi]}' if qi < 3 else '')
        assert item['craft_tesseract_n'] == (1 if qi == 3 else 0)
        if previous:
            assert item['craft_ore'] > previous[1]['craft_ore'] and item['craft_gold'] > previous[1]['craft_gold']
            assert item['craft_minutes'] > previous[1]['craft_minutes'], (key, 'craft duration by quality')
        if quality in ('rare', 'epic'):
            assert item['craft_ingot_n'] > previous[1]['craft_ingot_n']
            assert item['craft_ingot_n'] / policy['floor10_rewards'][quality] > previous[1]['craft_ingot_n'] / policy['floor10_rewards'][qualities[qi - 1]]
        if quality == 'epic':
            expected = math.ceil(budget['rare'] * (28 / 20) * policy['epic_effort_multiplier'] / 10 - 1e-9) * 10
            assert budget['epic'] == expected, (key, 'reward-adjusted effort')
        text = (ROOT / f'Assets/_Project/Data/Character/Items/{key}.asset').read_text(encoding='utf-8-sig')
        for unity, server in mirrors.items():
            value = re.search(r'^  ' + unity + r': *(.*)$', text, re.M).group(1).strip().strip('"')
            assert value == str(item.get(server, '')), (key, unity, 'client/server mismatch')
        assert int(re.search(r'^  slot: (\d+)$', text, re.M).group(1)) == slot_order.index(slot)
        assert int(re.search(r'^  quality: (\d+)$', text, re.M).group(1)) == qi
        rows.append({'id': key, 'slot': slot, 'recipe_floor': budget['recipe_floor'], 'quality': quality, 'recipe': recipe_id,
                     'ingots': item['craft_ingot_n'], 'floor10_wins_equivalent': round(item['craft_ingot_n'] / policy['floor10_rewards'][quality], 3) if qi < 3 else None,
                     'ore': item['craft_ore'], 'gold': item['craft_gold'], 'tesseracts': item['craft_tesseract_n'],
                     'prerequisite': item.get('craft_item_id', ''), 'minutes': item['craft_minutes']})
        previous = key, item
assert len(rows) == 32
for quality in qualities:
    drop_order = sorted((row for row in rows if row['quality'] == quality), key=lambda row: row['recipe_floor'])
    minutes = [row['minutes'] for row in drop_order]
    assert minutes == sorted(minutes) and minutes[0] < minutes[-1], (quality, 'craft duration by recipe floor')

unity_items = ROOT / 'Assets/_Project/Data/Character/Items'
catalog = (unity_items / 'MainItemCatalog.asset').read_text(encoding='utf-8-sig')
linked_guids = re.findall(r'guid: ([a-f0-9]{32}), type: 2', catalog)


def unity_value(text, field):
    return re.search(rf'^  {field}:[ \t]*(.*)$', text, re.M).group(1).strip().strip('"')

promotion_counts = {}
for tier in (2, 3):
    targets = promoted_definitions(items, tier)
    prefix = f'eq_t{tier}_'
    assert {key: item for key, item in items.items() if key.startswith(prefix)} == targets
    promotion_counts[tier] = len(targets)
    for key, item in targets.items():
        source = f'eq_t{tier - 1}_' + key.removeprefix(prefix)
        text = (unity_items / f'{key}.asset').read_text(encoding='utf-8-sig')
        base_text = (unity_items / f'{source}.asset').read_text(encoding='utf-8-sig')
        meta = (unity_items / f'{key}.asset.meta').read_text(encoding='utf-8-sig')
        guid = re.search(r'^guid: ([a-f0-9]{32})$', meta, re.M)[1]
        assert linked_guids.count(guid) == 1, (key, 'catalog reference')
        assert unity_value(text, 'itemId') == key and unity_value(text, 'tier') == str(tier)
        for field in ('kind', 'quality', 'slot', 'icon', 'salePrice', 'displayName', 'equippable'):
            assert unity_value(text, field) == unity_value(base_text, field), (key, field)
        for unity, server in {'hp': 'hp', 'damage': 'damage', 'armor': 'armor', 'healing': 'healing', 'critChance': 'crit_chance'}.items():
            assert float(unity_value(text, unity)) == item[server], (key, unity)
        for field in ('craftRecipeId', 'craftIngotDef', 'craftItemId'):
            assert unity_value(text, field) == '', (key, field)
        for field in ('craftOre', 'craftGold', 'craftIngotN', 'craftTesseractN', 'craftMinutes'):
            assert unity_value(text, field) == '0', (key, field)
for tier, expected in [(2, (1010, 71, 47)), (3, (1515, 107, 71))]:
    assert tuple(items[f'eq_t{tier}_normal_helmet'][stat] for stat in ('hp', 'damage', 'armor')) == expected

for quality, diff, multiplier in [('normal', 'easy', 1), ('rare', 'medium', 1.5), ('epic', 'hard', 2)]:
    bots = json.loads((data / f'duel_match3_bots_catalog_{diff}.json').read_text(encoding='utf-8-sig'))['bots']
    floor10 = [bot for bot in bots.values() if bot['floor'] == 10]
    assert len(floor10) == 1
    actual_reward = math.floor(floor10[0]['reward_ingots'] * multiplier + .5)
    assert actual_reward == policy['floor10_rewards'][quality], (quality, 'floor10 reward drift')
report = {'passed': True, 'network_actions': False, 'account_writes': False, 'recipes': len(rows),
          'tier2_items': promotion_counts[2], 'tier3_items': promotion_counts[3], 'fields_mirrored_per_recipe': len(mirrors),
          'floor10_rewards': policy['floor10_rewards'], 'rows': rows}
args.output.parent.mkdir(parents=True, exist_ok=True)
args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
print(f'PASS {len(rows)} recipes and {sum(promotion_counts.values())} Tier 2/3 items match the Unity and server catalogs. {args.output}')
