package.path = "Server/nakama/?.lua;" .. package.path

local record, version = nil, "*"
local clock = 1700000000000
local nk = {
  time = function() return clock end,
  storage_read = function()
    if not record then return {} end
    local values = {}
    for key, value in pairs(record.values) do values[key] = value end
    return {{value = {values = values}, version = version}}
  end,
  storage_write = function(writes)
    assert(writes[1].version == version)
    record = writes[1].value
    version = "v" .. tostring((tonumber(version:sub(2)) or 0) + 1)
  end,
}
package.loaded.nakama = nk
local Settings = require("modules.duel_server_settings")
local boss = {
  name = "Проверочный босс", max_hp = 550000, base_damage = 3500, base_armor = 1000,
  base_crit = .05, max_turns = 30, attempts_total = 3, eligibility_min_damage = 1,
  think_seconds = 2, rewards = {}, reward_items = {},
}
local described = Settings.describe(boss, {}, "*")
local specs, count = {}, 0
for _, group in ipairs(described.sections) do
  for _, spec in ipairs(group.fields) do
    assert(not specs[spec.key], "duplicate key " .. spec.key)
    specs[spec.key] = spec
    count = count + 1
    if spec.kind == "number" or spec.kind == "rows" then
      assert(type(spec.value) == "number" and spec.value >= spec.min and spec.value <= spec.max, spec.key)
    end
  end
end
assert(count >= 180)
assert(#Settings.COMBAT_KEYS >= 30 and #Settings.AI_KEYS == 13)
print("PASS settings catalog keys are unique and numeric defaults are valid")

assert(Settings.save("*", {["bots.enabled"] = false, ["bots.race.enabled"] = false}))
assert(Settings.current("bots.enabled") == false and Settings.current("bots.race.enabled") == false)
local after = Settings.describe(boss, record.values, version)
for _, group in ipairs(after.sections) do
  for _, spec in ipairs(group.fields) do
    if spec.key == "bots.enabled" then assert(spec.value == false and spec.default == true) end
  end
end
print("PASS disabled bots survive storage and admin serialization")

assert(select(2, Settings.save("*", {["bots.enabled"] = true})) == "settings_conflict")
assert(select(2, Settings.save(version, {["bots.enabled"] = "false"})) == "bad_settings")
assert(select(2, Settings.save(version, {["fixed.pve_energy_max_base"] = "1"})) == "bad_settings")
assert(select(2, Settings.save(version, {["unknown.setting"] = 1})) == "bad_settings")
assert(select(2, Settings.save(version, {["ai.bot_think_seconds_human_like_min"] = 30})) == "bad_bot_think_interval")
assert(select(2, Settings.save(version, {["ai.bot_survival_hp_enter"] = 100})) == "bad_bot_survival_interval")
assert(select(2, Settings.save(version, {["game.pve_energy_regen_cap"] = 20000})) == "bad_energy_cap")
print("PASS invalid controls, fixed protocol values and stale revisions are rejected")

record.values.extension_key = "preserved"
assert(Settings.save(version, {["game.pve_energy_regen_seconds"] = 30}))
assert(record.values.extension_key == "preserved")
assert(Settings.config_override("PVE_ENERGY_REGEN_SECONDS", 60) == 30)
record.values["game.pve_energy_regen_seconds"] = 45
clock = clock + 500
assert(Settings.config_override("PVE_ENERGY_REGEN_SECONDS", 60) == 30)
clock = clock + 501
assert(Settings.config_override("PVE_ENERGY_REGEN_SECONDS", 60) == 45)
assert(Settings.save(version, {["game.pve_energy_regen_seconds"] = 15}))
assert(Settings.config_override("PVE_ENERGY_REGEN_SECONDS", 60) == 15)
print("PASS configuration cache expires in one second and saves invalidate it")

local CFG = require("modules.duel_match3_config")
assert(CFG.PVE_ENERGY_REGEN_SECONDS == 15)
assert(CFG.pve_energy_regen_cap(8) == 170)
assert(CFG.SIZE == 6 and CFG.HEIGHT == 8)
print("PASS existing CFG consumers receive overrides while board dimensions stay fixed")

local saved_read, saved_time = nk.storage_read, nk.time
local reads = 0
nk.time = function() clock = clock + 1001; return clock end
nk.storage_read = function()
  reads = reads + 1
  local odd = reads % 2 == 1
  return {{version = version, value = {values = {
    ["game.player_base_crit"] = odd and .99 or 0,
    ["game.player_crit_per_level"] = odd and 0 or .09,
  }}}}
end
local stats = CFG.character_stats_base_for_level(12)
assert(reads == 1 and math.abs(stats.crit_chance - .99) < .0001)
nk.storage_read, nk.time = saved_read, saved_time
print("PASS base stat calculation reads one coherent settings version at the cache boundary")
