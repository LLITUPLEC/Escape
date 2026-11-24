-- Exercise the live progress reader, resource encoder and energy RPCs without Nakama transport.
package.path = "Server/nakama/?.lua;" .. package.path
local CFG = require("modules.duel_match3_config")
local file = assert(io.open("Server/nakama/modules/duel_match3.lua", "r"))
local source = file:read("*a"); file:close()
local function span(first, last)
  local start = assert(source:find(first, 1, true))
  return source:sub(start, assert(source:find(last, start, true)) - 1)
end

local player = "energy-test-player"
local now = os.time()
local stored, writes = nil, 0
local nk = {
  storage_read = function(keys)
    if keys[1].collection=="duel_server_settings" then return {} end
    return stored and {{value = stored, version = "wallet"}} or {}
  end,
  json_decode = function(value) return value end,
  json_encode = function(value) return value end,
  logger_error = function(message) error(message) end,
}
package.preload.nakama = function() return nk end
local energy_wallet_max = function() return CFG.PVE_ENERGY_MAX_BASE end
local env = setmetatable({
  CFG = CFG, nk = nk, os = {time = function() return now end},
  pve_energy_max_for_user = energy_wallet_max,
  decode_storage_value = function(row) return row.value end,
  empty_key_items = function() return {} end,
  normalize_mine_difficulty = function() return "easy" end,
  normalize_mine_unlocked = function() return {} end,
  read_character_sheet = function() return {inventory = {}, inventory_counts = {}} end,
  get_merged_item_defs = function() return {} end,
  Runtime = {Inventory = require("modules.duel_match3_inventory"), Gameplay=require("modules.duel_server_settings_gameplay")},
}, {__index = _G})
local chunk = assert(loadstring(
  span("local function current_level_from_xp", "function normalize_mine_difficulty") ..
  span("function Runtime.progress_from_row", "function Runtime.shelter_get") ..
  span("local function build_resource_payload", "--- progression + слитки") ..
  "\nreturn read_pve_progress, build_resource_payload, build_progression_payload"))
setfenv(chunk, env)
local read_progress, resources, progression = chunk()

local function check(label, value, level, energy, cap)
  stored = value
  local progress = read_progress(player)
  local resource = resources(progress, player)
  local profile = progression(progress, player)
  assert(progress.level == level and progress.energy == energy, label .. ": incorrect progress")
  for _, reply in ipairs({resource, profile}) do
    assert(reply.energy == energy and reply.energy_max == 20000 and reply.energy_regen_cap == cap,
      label .. ": recovery and storage caps diverged")
  end
  print("PASS " .. label)
  return progress
end

check("new profile begins with level one full recovery energy", nil, 1, 100, 100)
check("level one fills only to 100", {xp = 0, energy = 80, energy_updated_at = now - 6000}, 1, 100, 100)
check("level two fills to 110 using XP over the old stored level",
  {xp = CFG.LEVEL_XP[2], level = 1, energy = 100, energy_updated_at = now - 6000}, 2, 110, 110)
check("level eight fills to 170 using XP over an inflated stored level",
  {xp = CFG.LEVEL_XP[8], level = 12, energy = 150, energy_updated_at = now - 6000}, 8, 170, 170)
check("level twelve fills to 210", {xp = CFG.LEVEL_XP[12], energy = 0, energy_updated_at = now - 18000}, 12, 210, 210)
local fractional = check("one energy per minute retains the unfinished interval",
  {xp = CFG.LEVEL_XP[8], energy = 165, energy_updated_at = now - 125}, 8, 167, 170)
assert(fractional.energy_updated_at == now - 5)
check("old saved overflow stays spendable above the recovery cap",
  {xp = CFG.LEVEL_XP[8], energy = 395, energy_updated_at = now - 6000}, 8, 395, 170)
check("legacy row without an energy field retains its shipped initial wallet",
  {xp = CFG.LEVEL_XP[8], level = 8}, 8, 20000, 170)

local economy = require("modules.duel_match3_economy_rpc")({
  CFG = CFG, Guard = {assert_client_epoch_matches = function() return true end},
  read_pve_progress = read_progress, build_resource_payload = resources,
  pve_energy_max_for_user = energy_wallet_max,
  write_pve_progress = function(uid, progress, version)
    assert(uid == player and version == "wallet")
    stored, writes = progress, writes + 1
  end,
})
local ctx = {user_id = player}
stored = {xp = CFG.LEVEL_XP[8], energy = 170, matter = 5, energy_updated_at = now}
local bought = economy.duel_pve_energy_buy(ctx, {mode = "matter"})
assert(bought.ok and bought.energy == 270 and bought.matter == 4 and bought.energy_regen_cap == 170 and writes == 1)
local spent = economy.duel_player_resources_spend(ctx, {resource = "energy", amount = 110})
assert(spent.ok and spent.energy == 160 and spent.energy_regen_cap == 170 and writes == 2)
now = stored.energy_updated_at + 720
local refilled = economy.duel_player_resources_get(ctx, "{}")
assert(refilled.ok and refilled.energy == 170 and refilled.energy_regen_cap == 170)
print("PASS purchase exceeds natural cap, spends correctly and naturally refills to the new cap")

stored = {xp = CFG.LEVEL_XP[8], energy = 19950, matter = 5, energy_updated_at = now}
local rejected = economy.duel_pve_energy_buy(ctx, {mode = "matter"})
assert(not rejected.ok and rejected.err == "energy_full" and stored.energy == 19950 and stored.matter == 5 and writes == 2)
print("PASS absolute purchase cap still rejects a pack that would overflow the wallet")
