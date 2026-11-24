package.path = "Server/nakama/?.lua;" .. package.path
local fixture = dofile("Server/nakama/tests/storage_fault_fixture.lua").new()
fixture.install()
local CFG = require("modules.duel_match3_config")
local Catalog = require("modules.duel_match3_achievement_catalog")

local definition = {
  categories = {{id="obsession"}, {id="resources", min_journal_version=2}, {id="future", min_journal_version=3}},
  chains = {
    {id="obs.old", counter_key="obs.old", steps={{threshold_delta=1}, {threshold_delta=4}}},
    {id="res.new", counter_key="res.new", min_journal_version=2, threshold_mode="absolute_total",
      steps={{threshold_delta=1}, {threshold_delta=5}}},
    {id="res.future", counter_key="res.future", min_journal_version=3, steps={{threshold_delta=1}}},
  },
}
local function seed()
  fixture.put(CFG.ACHIEVEMENT_DEFS_COLLECTION, CFG.ACHIEVEMENT_DEFS_STORAGE_USER_ID, CFG.ACHIEVEMENT_DEFS_KEY, definition)
end
seed()

local function catalog(payload)
  local result = Catalog.rpc_achievement_catalog_get({user_id="player"}, payload)
  assert(result.ok and result.catalog_source == "storage")
  return result
end

for _, request in ipairs({{}, {journal_version=1}, {journal_version="bad"}, {journal_version=1.5}}) do
  local legacy = catalog(request)
  assert(#legacy.categories == 1 and legacy.categories[1].id == "obsession")
  assert(#legacy.chains == 1 and legacy.chains[1].id == "obs.old")
end
print("PASS legacy requests return only the categories and chains their journal supports")

local current = catalog({journal_version=2, force_refresh=true})
assert(#current.categories == 2 and current.categories[2].id == "resources")
assert(#current.chains == 2 and current.chains[2].id == "res.new")
assert(#catalog().chains == 1 and #catalog({journal_version=3}).chains == 3)
print("PASS current clients receive new rows without mutating the shared cache for other clients")

assert(#Catalog.all_chains() == 3)
assert(Catalog.cumulative_need(Catalog.chain_by_id("obs.old"), 1) == 5)
assert(Catalog.cumulative_need(Catalog.chain_by_id("res.new"), 1) == 5)
print("PASS server claim lookups retain both cumulative-delta and absolute totals")

definition.categories = {obsession = {label_ru="Одержимость"}, resources = {label_ru="Ресурсы", min_journal_version=2}}
seed()
assert(catalog({force_refresh=true}).categories.obsession.label_ru == "Одержимость")
assert(catalog().categories.resources == nil and catalog({journal_version=2}).categories.resources.label_ru == "Ресурсы")
print("PASS category objects keep existing keys and visibility rules")

local Achievements = require("modules.duel_match3_achievements")
Achievements.configure({decode_storage_value=function(row) return row.value end, read_pve_progress=function() return {} end})
local berserk = {id="dnn.petard_50", counter_key="dnn.petard_50_pvp", threshold_mode="absolute_total",
  steps={{threshold_delta=1}, {threshold_delta=10}, {threshold_delta=50}, {threshold_delta=250}}}
definition.chains[#definition.chains + 1] = berserk
seed()
Catalog.invalidate_cache()

local function set_total(user_id, count)
  local summary = fixture.get(CFG.STATS_COLLECTION, user_id, CFG.STATS_KEY) or {achievement_claimed={}}
  summary.achievement_stats = {[berserk.counter_key]=count}
  fixture.put(CFG.STATS_COLLECTION, user_id, CFG.STATS_KEY, summary)
end

local function claim(user_id, step)
  return Achievements.rpc_achievement_claim_step({user_id=user_id}, {chain_id=berserk.id, step_index=step})
end

set_total("historical", 10)
assert(claim("historical", 0).ok and claim("historical", 1).ok)
berserk.threshold_mode = "cumulative_delta"
seed()
assert(catalog({journal_version=2, force_refresh=true}).chains[3].threshold_mode == "cumulative_delta")

for step, threshold in ipairs({1, 11, 61, 311}) do
  set_total("player", threshold - 1)
  assert(claim("player", step - 1).err == "threshold_not_met")
  set_total("player", threshold)
  assert(claim("player", step - 1).ok)
end
print("PASS separate Berserk tiers claim at totals 1, 11, 61 and 311")

local historical = Achievements.rpc_achievement_sync({user_id="historical"}, {})
assert(historical.ok and #historical.achievement_claimed == 2
  and historical.achievement_claimed[2] == "dnn.petard_50:1"
  and historical.achievement_stats_flat[1].v == 10)
assert(claim("historical", 2).err == "threshold_not_met")
set_total("historical", 61)
assert(claim("historical", 2).ok)
print("PASS a player keeps old claims and their original count after the catalog update")

local combat = require("modules.duel_match3_combat_bonuses")
local function stat(kind, amount)
  return {threshold_delta=1, rewards={{type=kind, value=amount}}}
end
local extra = {id="dnn.triple_extra", counter_key="streak", steps={stat("hp_flat",1000),stat("armor_flat",300)}}
local sturdy = {id="sl.blocked_damage", counter_key="blocked", steps={stat("armor_flat",50),stat("armor_flat",150),
  stat("armor_flat",300),stat("armor_pct",.05)}}
definition.chains = { extra, sturdy }
seed()
Catalog.invalidate_cache()
local old_tokens = {"dnn.triple_extra:0","dnn.triple_extra:1"}
local all_tokens = {"dnn.triple_extra:1","sl.blocked_damage:0","sl.blocked_damage:1","sl.blocked_damage:2","sl.blocked_damage:3"}
local function armor(tokens)
  local stats = {hp=1000, armor=1000}
  combat.apply_to_merged_stats(stats,tokens)
  return stats.armor
end
assert(armor(old_tokens)==1300 and armor(all_tokens)==1850)
extra.steps[2]=stat("armor_flat",100)
sturdy.steps={stat("armor_flat",10),stat("armor_flat",50),stat("armor_flat",150),stat("armor_pct",.03),stat("hp_pct",.04)}
seed()
Catalog.invalidate_cache()
assert(armor(old_tokens)==1100 and armor(all_tokens)==1340)
assert(armor(old_tokens)==1100 and armor(all_tokens)==1340 and armor({})==1000)
print("PASS repriced historical tokens recompute armor exactly once on every character read")
