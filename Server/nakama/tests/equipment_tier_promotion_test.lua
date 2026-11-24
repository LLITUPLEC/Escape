-- Real promotion RPC, inventory mutation and rule module with version-checked storage.
package.path = "Server/nakama/?.lua;" .. package.path
local Inventory = require("modules.duel_match3_inventory")
local TierPromotion = require("modules.duel_equipment_tier_promotion")
local function copy(value)
  if type(value) ~= "table" then return value end
  local result = {}
  for k, v in pairs(value) do result[k] = copy(v) end
  return result
end

local slots = {"Helmet", "Shoulders", "Chest", "Gloves", "Legs", "Feet", "WeaponLeft", "WeaponRight", "Relic"}
local qualities = {"normal", "rare", "epic", "legendary"}
local def_id = function(tier, quality, slot) return "eq_t" .. tier .. "_" .. quality .. "_" .. string.lower(slot or "Helmet") end
local defs = {
  ore = {kind = "material", max_stack = 100},
  relic_green = {kind = "equipment", tier = 1, quality = "normal", slot = "Relic", max_stack = 1},
}
for i, quality in ipairs(qualities) do
  for _, slot in ipairs({"Helmet", "Feet"}) do
    defs[def_id(1, quality, slot)] = {
      kind = "equipment", tier = 1, quality = quality, slot = slot, max_stack = 1,
      craft_item_id = i > 1 and def_id(1, qualities[i - 1], slot) or "",
    }
    defs[def_id(2, quality, slot)] = {kind = "equipment", tier = 2, quality = quality, slot = slot, max_stack = 1}
    defs[def_id(3, quality, slot)] = {kind = "equipment", tier = 3, quality = quality, slot = slot, max_stack = 1}
  end
end

local sheet, progress, receipts, sheet_version, progress_version
local reads, writes, before_write, fail_write, lose_ack, epoch_rejected
local smith_rank, skin_owned
local nk = {
  json_encode = copy, json_decode = copy, logger_error = function() end,
  storage_read = function(keys)
    reads = reads + 1
    local key = keys[1]
    assert(#keys == 1 and key.collection == "duel_equipment_promotion_receipts" and key.user_id == "player")
    local value = receipts[key.key]
    return value and {{value = copy(value)}} or {}
  end,
}
package.preload.nakama = function() return nk end

local rpc = require("modules.duel_match3_economy_rpc")({
  CFG = {}, EQUIP_ORDER = slots, Guard = {
    assert_client_epoch_matches = function(uid, payload)
      assert(uid == "player")
      return not epoch_rejected and payload.session_epoch == 7, "session_epoch_mismatch"
    end,
  },
  get_merged_item_defs = function() return defs end,
  tier3_access = function(uid, current_progress, current_sheet)
    return TierPromotion.tier3_access(function(owner, theme, achievement, received_progress, received_sheet)
      assert(owner == "player" and theme == "beastbreaker" and achievement == "sl.blacksmith")
      assert(received_progress == current_progress and received_sheet == current_sheet)
      reads = reads + 1
      return smith_rank, skin_owned
    end, uid, current_progress, current_sheet)
  end,
  read_character_sheet = function()
    reads = reads + 1
    local current = copy(sheet)
    current._storage_version = sheet_version
    return current
  end,
  read_pve_progress = function() return copy(progress), progress_version end,
  write_character_sheet = function(uid, new_sheet, new_progress, version, receipt)
    if before_write then
      local action = before_write
      before_write = nil
      action()
    end
    assert(uid == "player" and new_sheet._storage_version == sheet_version and version == progress_version, "CAS conflict")
    assert(receipt.collection == "duel_equipment_promotion_receipts" and receipt.version == "*"
      and receipt.user_id == uid and receipt.permission_write == 0 and receipt.permission_read == 0)
    assert(not receipts[receipt.key] and not fail_write, "write unavailable")
    receipts[receipt.key] = copy(receipt.value)
    sheet, progress = copy(new_sheet), copy(new_progress)
    sheet_version, progress_version, writes = sheet_version + 1, progress_version + 1, writes + 1
    if lose_ack then lose_ack = false; error("acknowledgement lost") end
  end,
  encode_character_ok_response = function(current, current_progress, uid, promoted_item_id, promotion_replayed)
    assert(uid == "player")
    return {ok = true, equipment = copy(current.equipment), inventory = copy(current.inventory), gold = current_progress.gold,
      promoted_item_id = promoted_item_id, promotion_replayed = promotion_replayed}
  end,
})
local function put(index, id, count)
  sheet.inventory[index], sheet.inventory_counts[index] = id, count or 1
end
local function request(quality, source, index, identifier, tier)
  return {
    source = source, inv_index = index or 0, slot_index = index or 0, session_epoch = 7,
    expected_def_id = def_id(tier or 1, quality), request_id = identifier or "fixture-request-001",
  }
end
local function promote(payload) return rpc.duel_character_promote_tier({user_id = "player"}, payload) end
local function clear_boss(difficulty, floor)
  progress.mine.floor_states[difficulty .. ":" .. tostring(floor or 12)] = {wins = 1}
end
local function equipped_and_spare(quality, tier)
  local item = def_id(tier or 1, quality)
  sheet.equipment[1] = item
  put(1, item)
end
local passed = 0
local function test(label, run)
  sheet = Inventory.normalize({equipment = {}, learned_recipes = {"fixture-recipe"}})
  progress = {gold = 40, ore = 45, matter = 3, mine = {floor_states = {}, unlocked = {easy = 12, medium = 12, hard = 12}}}
  receipts, sheet_version, progress_version = {}, 1, 1
  reads, writes, before_write, fail_write, lose_ack, epoch_rejected = 0, 0, nil, false, false, false
  smith_rank, skin_owned = 0, false
  run()
  print("PASS " .. label)
  passed = passed + 1
end

test("session and input validation precede storage", function()
  local payload = request("normal", "equipment")
  assert(rpc.duel_character_promote_tier({}, payload).err == "unauthorized")
  epoch_rejected = true
  assert(promote(payload).err == "session_epoch_mismatch")
  epoch_rejected = false
  payload.free_output = true
  assert(promote(payload).err == "bad_promotion_request")
  payload.free_output = nil
  payload.tier3_smith_iii_unlocked = true
  assert(promote(payload).err == "bad_promotion_request")
  payload.tier3_smith_iii_unlocked = nil
  payload.slot_index = nil
  assert(promote(payload).err == "bad_slot_index")
  payload.slot_index = 0.5
  assert(promote(payload).err == "bad_slot_index")
  payload.source = "wrong"
  assert(promote(payload).err == "bad_source" and reads == 0 and writes == 0)
end)

for i, quality in ipairs(qualities) do
  local difficulty = ({"easy", "medium", "hard"})[i]
  test(quality .. " consumes exactly one identical spare and the same-slot previous T2 when needed", function()
    equipped_and_spare(quality)
    put(2, def_id(1, quality))
    if i > 1 then
      put(3, def_id(2, qualities[i - 1]))
      put(4, def_id(2, qualities[i - 1], "Feet"))
    end
    sheet.equipment[6] = def_id(1, quality, "Feet")
    local payload = request(quality, "equipment")
    if difficulty then
      clear_boss(difficulty, 11)
      local other = difficulty == "easy" and "hard" or "easy"
      clear_boss(other)
      assert(promote(payload).err == "tier_boss_required" and writes == 0)
      clear_boss(difficulty)
    end
    local result = promote(payload)
    assert(result.ok and result.promoted_item_id == def_id(2, quality) and not result.promotion_replayed)
    assert(sheet.equipment[1] == result.promoted_item_id and sheet.equipment[6] == def_id(1, quality, "Feet"))
    assert(sheet.inventory[1] == "" and sheet.inventory[2] == def_id(1, quality))
    assert(not (i > 1) or sheet.inventory[3] == "" and sheet.inventory[4] == def_id(2, qualities[i - 1], "Feet"))
    assert(progress.gold == 40 and progress.ore == 45 and progress.matter == 3 and #sheet.learned_recipes == 1 and writes == 1)
  end)
end

test("each Tier 3 global lock rejects the request before any equipment is spent", function()
  equipped_and_spare("normal", 2)
  local payload = request("normal", "equipment", 0, nil, 2)
  smith_rank, skin_owned = 2, true
  assert(promote(payload).err == "tier3_smith_iii_required")
  smith_rank, skin_owned = 3, false
  assert(promote(payload).err == "tier3_beastbreaker_required")
  assert(sheet.equipment[1] == def_id(2, "normal") and sheet.inventory[1] == def_id(2, "normal")
    and writes == 0 and not next(receipts))
end)

for i, quality in ipairs(qualities) do
  test(quality .. " Tier 3 spends one spare and its same-slot previous quality T3 without another boss check", function()
    smith_rank, skin_owned = 3, true
    local selected = def_id(2, quality)
    put(2, selected)
    put(7, selected)
    put(8, selected)
    if i > 1 then
      put(4, def_id(2, qualities[i - 1]))
      put(5, def_id(3, qualities[i - 1], "Feet"))
    end
    local payload = request(quality, "inventory", 6, nil, 2)
    if i > 1 then
      assert(promote(payload).err == "tier_previous_quality_required" and writes == 0 and sheet.inventory[7] == selected)
      put(6, def_id(3, qualities[i - 1]))
    end
    local result = promote(payload)
    assert(result.ok and result.promoted_item_id == def_id(3, quality) and not result.promotion_replayed)
    assert(sheet.inventory[7] == result.promoted_item_id and sheet.inventory[2] == "" and sheet.inventory[8] == selected)
    if i > 1 then
      assert(sheet.inventory[4] == def_id(2, qualities[i - 1]) and sheet.inventory[5] == def_id(3, qualities[i - 1], "Feet")
        and sheet.inventory[6] == "")
    end
    smith_rank, skin_owned = 0, false
    assert(promote(payload).promotion_replayed and writes == 1, "Replaying an accepted Tier 3 write must not spend again")
  end)
end

test("a selected chest item keeps its cell when promoted and freed capacity delivers pending loot", function()
  clear_boss("easy")
  local id = def_id(1, "normal")
  for i = 1, 25 do put(i, id) end
  sheet.inventory_pending_loot = {{def_id = "ore", amount = 1}}
  local result = promote(request("normal", "inventory", 6))
  assert(result.ok and sheet.inventory[7] == def_id(2, "normal"))
  assert(sheet.inventory[1] == "ore" and #sheet.inventory_pending_loot == 0 and #sheet.equipment == 0)
  assert(sheet.inventory[2] == id and writes == 1)
end)

test("regular inventory checks exclude an equipped spare and pending loot", function()
  clear_boss("easy")
  sheet.equipment[1] = def_id(1, "normal")
  put(1, def_id(1, "normal"))
  sheet.inventory_pending_loot = {{def_id = def_id(1, "normal"), amount = 1}}
  assert(promote(request("normal", "inventory")).err == "tier_same_item_required")
  assert(sheet.inventory[1] == def_id(1, "normal") and #sheet.inventory_pending_loot == 1 and writes == 0)
  assert(promote(request("normal", "inventory", 25)).err == "bad_inv_index")
end)

test("previous quality must be exact tier, quality, slot and in the chest for legacy recipes too", function()
  clear_boss("medium")
  local payload = request("rare", "inventory")
  put(1, def_id(1, "rare"))
  put(2, def_id(1, "rare"))
  put(3, def_id(1, "normal"))
  put(4, def_id(2, "normal", "Feet"))
  sheet.equipment[1] = def_id(2, "normal")
  assert(promote(payload).err == "tier_previous_quality_required" and writes == 0)
  put(5, def_id(2, "normal"))
  local source = defs[def_id(1, "rare")]
  local previous_recipe_input = source.craft_item_id
  source.craft_item_id = nil
  assert(promote(payload).ok and writes == 1)
  source.craft_item_id = previous_recipe_input
  assert(sheet.equipment[1] == def_id(2, "normal") and sheet.inventory[5] == "" and sheet.inventory[3] == def_id(1, "normal"))
end)

test("legacy stacked equipment units are not lost when the selected stack has other copies", function()
  clear_boss("easy")
  put(1, def_id(1, "normal"), 3)
  local result = promote(request("normal", "inventory"))
  assert(result.ok and sheet.inventory[1] == def_id(2, "normal") and sheet.inventory_counts[1] == 1)
  assert(sheet.inventory[2] == def_id(1, "normal") and sheet.inventory_counts[2] == 1)
end)

test("a full chest rejects a split atomically unless a consumed copy frees a cell", function()
  clear_boss("easy")
  local normal = def_id(1, "normal")
  put(1, normal, 4)
  for i = 2, 25 do put(i, "ore") end
  local payload = request("normal", "inventory")
  assert(promote(payload).err == "inventory_full" and sheet.inventory_counts[1] == 4 and not next(receipts))
  put(25, normal)
  assert(promote(payload).ok and sheet.inventory[1] == def_id(2, "normal") and sheet.inventory_counts[1] == 1)
  assert(sheet.inventory[25] == normal and sheet.inventory_counts[25] == 3 and writes == 1)
end)

test("a stale selection, maximum tier, relic and missing output cannot promote", function()
  clear_boss("easy")
  equipped_and_spare("normal")
  local payload = request("normal", "equipment")
  payload.expected_def_id = def_id(1, "rare")
  assert(promote(payload).err == "item_changed")
  sheet.equipment[1] = def_id(3, "normal")
  payload.expected_def_id = sheet.equipment[1]
  assert(promote(payload).err == "tier_upgrade_unavailable")
  sheet.equipment[9] = "relic_green"
  payload.slot_index, payload.expected_def_id = 8, "relic_green"
  assert(promote(payload).err == "tier_upgrade_unavailable")
  equipped_and_spare("normal")
  local output = def_id(2, "normal")
  local original = defs[output]
  defs[output] = nil
  assert(promote(request("normal", "equipment")).err == "tier_upgrade_catalog_unavailable" and writes == 0)
  defs[output] = original
end)

test("no direct workshop craft for promotion outputs", function()
  for tier = 2, 3 do
    local result = rpc.duel_workshop_craft_start({user_id = "player"}, {
      session_epoch = 7, slot_index = 0, output_def_id = def_id(tier, "normal"),
    })
    assert(result.err == "not_craftable" and reads == 0 and writes == 0)
  end
end)

test("lost acknowledgement replays the receipt and cannot consume another set", function()
  clear_boss("easy")
  equipped_and_spare("normal")
  lose_ack = true
  local payload = request("normal", "equipment")
  local result = promote(payload)
  assert(result.ok and result.promotion_replayed and writes == 1)
  equipped_and_spare("normal") -- the same cell may legitimately hold another tier-one item later
  sheet_version = sheet_version + 1
  assert(promote(payload).ok and sheet.inventory[1] == def_id(1, "normal") and writes == 1)
  payload.expected_def_id = def_id(1, "rare")
  assert(promote(payload).err == "request_id_reused" and writes == 1)
end)

test("sheet and wallet CAS conflict retries preserve unrelated concurrent changes", function()
  clear_boss("easy")
  equipped_and_spare("normal")
  before_write = function()
    put(8, "ore", 4)
    progress.gold, sheet_version, progress_version = 71, sheet_version + 1, progress_version + 1
  end
  local result = promote(request("normal", "equipment"))
  assert(result.ok and not result.promotion_replayed and writes == 1)
  assert(sheet.inventory[8] == "ore" and sheet.inventory_counts[8] == 4 and progress.gold == 71)
end)

test("concurrent identical requests commit exactly one promotion", function()
  clear_boss("easy")
  equipped_and_spare("normal")
  local payload = request("normal", "equipment")
  before_write = function()
    local other = promote(payload)
    assert(other.ok and not other.promotion_replayed)
  end
  local result = promote(payload)
  assert(result.ok and result.promotion_replayed and writes == 1)
  assert(sheet.equipment[1] == def_id(2, "normal") and sheet.inventory[1] == "")
end)

test("unavailable storage does not commit any removal or receipt", function()
  clear_boss("easy")
  equipped_and_spare("normal")
  fail_write = true
  local result = promote(request("normal", "equipment"))
  assert(result.err == "storage_conflict_retry" and writes == 0 and not next(receipts))
  assert(sheet.inventory[1] == def_id(1, "normal") and sheet.equipment[1] == def_id(1, "normal"))
end)

print("Equipment tier promotion: " .. passed .. " authoritative cases passed")
