-- Exercise the actual barrier initialization and catalog RPC together.
-- Run from repository root: lua Server/nakama/tests/mine_catalog_security_test.lua
package.path = "Server/nakama/?.lua;" .. package.path
local nk = { json_encode = function(v) return v end, logger_error = function() end,storage_read=function()return{}end }
package.preload.nakama = function() return nk end

local file = assert(io.open("Server/nakama/modules/duel_match3.lua", "r"))
local source = file:read("*a"); file:close()
local start = assert(source:find("function get_unlocked_floor(progress, diff)", 1, true))
local finish = assert(source:find("local function try_match_create", start, true))
local catalog = assert(source:find("local function duel_match3_pve_catalog_get", 1, true))
local barriers = assert(source:find("local MineBarriers = Runtime.defer(", 1, true))
assert(barriers < catalog, "barrier instance must exist before catalog callback is defined")
assert(not source:find("local MineBarriers\n", 1, true), "catalog must not capture an uninitialized forward reference")

local difficulty, read_failure, reads = "easy", false, 0
local cfg = {
  PVE_MAX_LEVEL = 12, MINE_DIFFICULTY_DEFAULT = "easy", LEVEL_XP = { 0, 10, 100 },
  MINE_BARRIER_REQUIREMENTS = { [2] = { level = 2, gold = 10, ore = 5, matter = 1, key_id = "miner_key", key_amount = 1 } },
  clamp_int = function(v, lo, hi) return math.max(lo or 0, math.min(hi or math.huge, math.floor(tonumber(v) or 0))) end,
}
local aura
local ServerAura = require("modules.duel_match3_server_aura")({nk=nk,CFG=cfg})
ServerAura.get_active = function() return aura end
local Relics = require("modules.duel_relics")
local MineAbilities = require("modules.duel_mine_abilities")
local WorkshopBoosts = require("modules.duel_workshop_boosts")
local include_final_boss = false
local include_middle_boss = false
local include_abilities = false
local function normalize(v)
  if v == "medium" or v == "hard" then return v end
  return "easy"
end
local env = setmetatable({
  nk = nk, CFG = cfg, Guard = {},
  runtime_lua_require = function(nested) return require(nested) end,
  normalize_mine_difficulty = normalize,
  normalize_mine_unlocked = function(map) return map or { easy = 1, medium = 0, hard = 0 } end,
  make_floor_state_key = function(diff, floor) return diff .. ":" .. tostring(floor) end,
  read_pve_progress = function()
    reads = reads + 1
    if read_failure then error("storage unavailable") end
    return { level = 1, mine = { current_difficulty = difficulty, unlocked = { easy = 1, medium = 0, hard = 0 }, floor_states = {} } }
  end,
  write_pve_progress = function() error("catalog must not write progress") end,
  build_progression_payload_auto = function() return { level = 1 } end,
  build_resource_payload = function() return {} end,
  random_affix_for_floor = function() return "normal" end,
  empty_key_items = function() return {} end,
  Metrics = { bot_dps_ehp_product = function() return 6, 2, 3 end },
  PveMineCost = require("modules.duel_match3_pve_mine_cost")({clamp_int=cfg.clamp_int}),
  ServerAura = ServerAura,
  Runtime = {defer=function(create) return create() end, Relics=Relics, MineAbilities=MineAbilities, WorkshopBoosts=WorkshopBoosts,
    Gameplay=require("modules.duel_server_settings_gameplay"),MineRecipes=require("modules.duel_mine_recipe_drops"),
    relic_recipe_filter=function(sheet) return function(id) return sheet[id] end end},
  get_merged_item_defs = function() return {
    recipe_relic_capacitor_blue = {kind="recipe"}, recipe_relic_bastion_blue = {kind="recipe"},
  } end,
  read_character_sheet = function() return {recipe_relic_capacitor_blue=true} end,
  get_merged_bots = function()
    local bots = {
      boss = { id = "mine_4", floor = 4, is_boss = true },
      regular = { id = "mine_1", floor = 1, is_boss = false },
    }
    if include_middle_boss then bots.middle_boss = {id="mine_8",floor=8,is_boss=true} end
    if include_final_boss then bots.final_boss = {id="mine_12",floor=12,is_boss=true} end
    if include_abilities then
      bots.lomun = {id="mine_10",floor=10,name="Липкий ломун"}
      bots.shorokh = {id="mine_11",floor=11,name="Тихий шорох"}
    end
    return bots
  end,
  floor_respawn_left_seconds = function() return 0 end,
  mine_reward_multiplier=function(diff)return require("modules.duel_server_settings_gameplay").mine_multiplier(diff,({easy=1,medium=1.5,hard=2})[diff])end,
}, { __index = _G })
local chunk = assert(loadstring(source:sub(start, finish - 1) .. "\nreturn duel_match3_pve_catalog_get"))
setfenv(chunk, env)
local get_catalog = chunk()

for _, pair in ipairs({ { "easy", 1 }, { "medium", 3 }, { "hard", 5 } }) do
  difficulty = pair[1]
  local result = get_catalog({ user_id = "player" }, "{}")
  assert(result.ok and result.mine_difficulty == difficulty and result.barrier_cost_multiplier == pair[2])
  local req = result.barrier_requirements[2]
  assert(req.gold == 10 * pair[2] and req.ore == 5 * pair[2] and req.matter == pair[2])
  assert(req.level == 2 and req.key_amount == 1)
  assert(#result.bots == 2 and result.bots[1].id == "mine_1" and result.bots[2].is_boss)
  assert(#result.mine_floors == 2 and result.mine_floors[1].unlocked)
end
assert(reads == 3)
assert(get_catalog({}, "{}").err == "unauthorized" and reads == 3)
aura = {source="schedule",mine_attack_discount_pct=30}
local discounted = get_catalog({ user_id = "player" }, "{}")
assert(discounted.ok and discounted.bots[1].cost_attack[1].amount == 11)
assert(discounted.bots[1].cost_banish[1].amount == 5)
include_final_boss, include_middle_boss = true, true
for amount,mode in ipairs({"easy","medium","hard"}) do
  difficulty=mode
  local result=get_catalog({user_id="player"},"{}")
  assert(result.ok and #result.bots==4)
  assert(result.bots[1].craft_boost_id==nil and result.bots[1].craft_boost_amount==nil)
  for i, minutes in ipairs({15,30,60}) do
    local boss=result.bots[i+1]
    assert(boss.is_boss and boss.floor==i*4)
    assert(boss.craft_boost_id=="craft_boost_"..minutes and boss.craft_boost_amount==amount)
  end
end
include_middle_boss = false
print("PASS Catalog reports the matching boost on floors 4, 8 and 12 for every mine difficulty")
difficulty, include_final_boss = "easy", true
local final_boss = get_catalog({user_id="player"}, "{}").bots[3]
assert(final_boss.id == "mine_12" and final_boss.relic_recipe_chance == 25 and final_boss.relic_recipe_rarity == "blue")
assert(#final_boss.relic_recipe_ids == 1 and final_boss.relic_recipe_ids[1] == "recipe_relic_bastion_blue")
include_abilities = true
for _, mode in ipairs({"easy", "medium", "hard"}) do
  difficulty = mode
  local bots = assert(get_catalog({user_id="player"}, "{}").bots)
  assert(bots[3].mine_ability_id == "sticky_wrath" and bots[3].mine_ability_mana_cost == 10)
  assert(bots[4].mine_ability_id == "quiet_corrosion" and bots[4].mine_ability_mana_cost == 0)
  for i = 3, 4 do assert(bots[i].mine_ability_title ~= "" and bots[i].mine_ability_description ~= "") end
  assert(not bots[2].mine_ability_id and not bots[5].mine_ability_id)
end
read_failure = true
assert(get_catalog({ user_id = "player" }, "{}").err == "server_error")
print("mine catalog security: 10 cases passed")
