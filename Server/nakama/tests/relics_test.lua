local E = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local Relics = require("modules.duel_relics")
local Rewards = require("modules.duel_match3_pve_rewards")

local function state(kind, power)
  math.randomseed(93)
  local s = E.init_state({max_hp=150}, {max_hp=150})
  s.global_boss = nil
  s.stats.hero.relic = kind and Relics.effect(kind, power)
  return s
end

local function cascade_board(s)
  local function set(x, y, value) s.board[y * E.CFG.SIZE + x + 1] = value end
  for y = 0, E.CFG.HEIGHT - 1 do
    for x = 0, E.CFG.SIZE - 1 do set(x, y, (x + 2 * y) % 5 + 1) end
  end
  set(0, 3, 3); set(1, 3, 3); set(2, 3, 5)
  set(3, 3, 3); set(4, 3, 3); set(5, 3, 1); set(5, 4, 3)
  s.spawn_queues = {}
  for x = 0, E.CFG.SIZE - 1 do
    local queue = {}
    for y = 0, 15 do queue[y + 1] = (x + 2 * y + 2) % 5 + 1 end
    s.spawn_queues[x] = queue
  end
  s.spawn_queues[2][5] = 3
end

local function ability_gains(action_type, relic_power)
  local s = state(relic_power and "capacitor", relic_power)
  cascade_board(s)
  local actor = s.stats.hero
  local action = {actionType=action_type, cx=2, cy=2}
  actor.mana = 35 - E.action_cost(s, action.actionType)
  local start = actor.mana
  local ok, _, _, _, steps = E.resolve(s, action, "hero", s.bot_user_id)
  assert(ok)
  return actor.mana - start, #steps
end

for _, ability in ipairs({2, 3}) do
  local base, steps = ability_gains(ability)
  assert(base > 0 and base < 75)
  if ability == 2 then assert(steps >= 4, "Cross must trigger a real cascade") end
  assert(ability_gains(ability, 5) == base + 5, "one bonus after all mana gains")
end
print("PASS Capacitor grants one bonus to Cross and Square including a real Cross cascade")

local s = state("capacitor", 30)
s.stats.hero.mana = 95
Relics.finish_mana(s.stats.hero, 86, 100)
assert(s.stats.hero.mana == 100)
s.stats.hero.mana = 30
assert(E.resolve(s, {actionType=4}, "hero", s.bot_user_id))
assert(s.stats.hero.mana == 30)
print("PASS Capacitor honors max mana and Petard cannot generate bonus mana")

s = state("bastion", 40)
local actor = s.stats.hero
actor.base_armor = E.CFG.PETARD_DAMAGE
assert(E.resolve(s, {actionType=4}, s.bot_user_id, "hero"))
assert(actor.hp == 150)
actor.base_armor = 5
assert(E.resolve(s, {actionType=4}, s.bot_user_id, "hero"))
assert(actor.hp == 144)
assert(E.resolve(s, {actionType=4}, s.bot_user_id, "hero"))
assert(actor.hp == 138)
print("PASS Bastion reduces every hit after armor and ignores fully blocked damage")

local Rules = require("modules.duel_global_boss_rules")
s = state("bastion", 40)
s.global_boss = {}
s.stats.hero.base_armor = 9999
Rules.begin_turn(s)
local screamed, damage = Rules.scream(s)
assert(screamed and damage == 18 and s.stats.hero.hp == 132 and s.global_boss.scream_damage == damage)
print("PASS Bastion reduces armor-skipping boss Scream and reports the reduced hit")

local function heal(power, hp)
  local match = state(power and "echo", power)
  cascade_board(match)
  local hero = match.stats.hero
  hero.hp, hero.base_heal = hp, 20
  assert(E.resolve(match, {actionType=2, cx=2, cy=2}, "hero", match.bot_user_id))
  return hero.hp - hp
end
local base = heal(nil, 50)
assert(base > 21)
assert(heal(80, 50) == math.floor(base * 1.8 + 0.5))
assert(heal(80, 149) == 1 and heal(80, 150) == 0)
assert(Relics.healing({relic=Relics.effect("echo", 80)}, 0) == 0)
print("PASS Echo scales the aggregate Cross and cascade heal once within the maximum HP")

for difficulty, color in pairs({easy="blue",medium="purple",hard="gold"}) do
  local ids, rarity, chance = Relics.boss_recipe_pool(12, true, difficulty)
  assert(#ids == 3 and rarity == color and chance == 25)
  local defs = {[ids[1]]={kind="recipe"}, [ids[2]]={kind="recipe"}}
  local owned = function(id) return id == ids[1] end
  local function wins(n) if n then assert(n == 1); return 1 end; return 0.24999 end
  assert(Relics.pick_boss_recipe(12, true, difficulty, owned, defs, wins) == ids[2])
  assert(not Relics.pick_boss_recipe(12, true, difficulty, owned, defs, function() return 0.25 end))
  assert(not Relics.pick_boss_recipe(11, true, difficulty, owned, defs, wins))
  assert(not Relics.pick_boss_recipe(12, false, difficulty, owned, defs, wins))
end
print("PASS Floor-12 recipes have an independent 25 percent roll across three difficulties")

local calls = 0
local dummy = function(value) return value end
local rewards = Rewards.new({
  normalize_difficulty=dummy, get_bot_profile=function() return {floor=12,is_boss=true,reward_blueprint="green"} end,
  clamp_floor=dummy, reward_multiplier=function() return 1 end, stat_multiplier=function() return 1 end,
  apply_reward_xp=dummy, respawn_seconds=function() return 10 end, next_affix=function() return "" end,
  ingot_def=function() return "ingot_green" end, uses_recipe_drop=function() return false end,
  pick_relic_recipe=function() calls = calls+1; return "recipe_relic_capacitor_blue", "blue" end,
})
local legacy = rewards.freeze("mine_12", {difficulty="easy"}, "first", "hero")
assert(calls == 0 and #legacy.items == 2 and legacy.blueprint_rarity == "green")
assert(legacy.items[1].def_id == "craft_boost_60" and legacy.items[1].amount == 1)
assert(legacy.items[2].def_id == "recipe_green")
local current = rewards.freeze("mine_12", {difficulty="easy",relic_catalog_version=2}, "second", "hero")
assert(calls == 1 and #current.items == 3 and current.blueprint_rarity == "green")
assert(current.items[1].def_id == "craft_boost_60" and current.items[1].amount == 1)
assert(current.items[2].def_id == "recipe_green")
assert(current.items[3].def_id == "recipe_relic_capacitor_blue" and current.items[3].rarity == "blue")
print("PASS Both mine launch versions freeze the boss boost and keep their existing recipe rewards")
