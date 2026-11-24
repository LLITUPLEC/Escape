-- Server-owned promotion rules. The economy RPC commits the sheet and receipt together.
local inventory_ok, Inventory = pcall(require, "modules.duel_match3_inventory")
if not inventory_ok then Inventory = require("duel_match3_inventory") end

local M = {}
local boss_floor = { normal = "easy:12", rare = "medium:12", epic = "hard:12" }
local prior_quality = { rare = "normal", epic = "rare", legendary = "epic" }

function M.tier3_access(qualification, uid, progress, sheet)
  local rank, has_skin = qualification(uid, "beastbreaker", "sl.blacksmith", progress, sheet)
  return rank >= 3, has_skin == true
end

function M.unlocked(progress, quality)
  if quality == "legendary" then return true end
  local mine = type(progress.mine) == "table" and progress.mine
  local states = mine and type(mine.floor_states) == "table" and mine.floor_states
  local state = states and states[boss_floor[quality]]
  return type(state) == "table" and (tonumber(state.wins) or 0) >= 1
end

local function item_matches(def, source, tier, quality)
  return type(def) == "table" and def.kind == "equipment" and def.slot == source.slot
    and def.tier == tier and def.quality == quality
end

local function find_item(sheet, id)
  local stacked
  for i = 1, Inventory.capacity(sheet) do
    if sheet.inventory[i] == id then
      local amount = sheet.inventory_counts[i]
      if amount == 1 then return i end
      if amount > 1 then stacked = stacked or i end
    end
  end
  return stacked
end

local function consume_one(sheet, index)
  local remaining = sheet.inventory_counts[index] - 1
  sheet.inventory_counts[index] = remaining
  if remaining == 0 then sheet.inventory[index] = "" end
end

local function replace_in_chest(sheet, index, output_id)
  if sheet.inventory[index] ~= "" then
    -- Old saves may stack equipment. Preserve those remaining copies together
    -- while keeping the promoted item in the cell the player selected.
    local free_index
    for i = 1, Inventory.capacity(sheet) do
      if sheet.inventory[i] == "" then free_index = i; break end
    end
    if not free_index then return false end
    sheet.inventory[free_index], sheet.inventory_counts[free_index] = sheet.inventory[index], sheet.inventory_counts[index]
  end
  sheet.inventory[index], sheet.inventory_counts[index] = output_id, 1
  return true
end

-- The selected item is one of the two copies. Every other item comes from
-- the chest. Replacing equipment touches only the selected slot.
function M.apply(sheet, progress, defs, slots, source, index, expected, check_tier3)
  local equipped = source == "equipment"
  local current = (equipped and sheet.equipment or sheet.inventory)[index]
  if current ~= expected then return nil, "item_changed" end
  local def = defs[current]
  if type(def) ~= "table" then return nil, "tier_upgrade_catalog_unavailable" end
  local tier, quality = def.tier, def.quality
  if (tier ~= 1 and tier ~= 2) or (not boss_floor[quality] and quality ~= "legendary")
      or def.kind ~= "equipment" or def.slot == "Relic"
      or (equipped and def.slot ~= slots[index]) then return nil, "tier_upgrade_unavailable" end
  local slot_suffix = current:match("^eq_t" .. tier .. "_" .. quality .. "_([%w_]+)$")
  if not slot_suffix then return nil, "tier_upgrade_unavailable" end
  local target_tier = tier + 1
  local target_id = "eq_t" .. target_tier .. "_" .. quality .. "_" .. slot_suffix
  if not item_matches(defs[target_id], def, target_tier, quality) then return nil, "tier_upgrade_catalog_unavailable" end
  if tier == 1 then
    if not M.unlocked(progress, quality) then return nil, "tier_boss_required" end
  else
    local smith, skin = check_tier3()
    if not smith then return nil, "tier3_smith_iii_required" end
    if not skin then return nil, "tier3_beastbreaker_required" end
  end

  local lower_quality = prior_quality[quality]
  local lower_id, lower_index
  if lower_quality then
    lower_id = "eq_t" .. target_tier .. "_" .. lower_quality .. "_" .. slot_suffix
    if not item_matches(defs[lower_id], def, target_tier, lower_quality) then return nil, "tier_upgrade_catalog_unavailable" end
  end

  -- Remove the selected chest copy in this uncommitted snapshot first, then
  -- find the actual second copy. This also handles legacy stacks.
  if not equipped then consume_one(sheet, index) end
  local spare = find_item(sheet, current)
  if not spare then return nil, "tier_same_item_required" end
  if lower_id then
    lower_index = find_item(sheet, lower_id)
    if not lower_index then return nil, "tier_previous_quality_required" end
  end
  consume_one(sheet, spare)
  if lower_index then consume_one(sheet, lower_index) end
  if equipped then
    sheet.equipment[index] = target_id
  elseif not replace_in_chest(sheet, index, target_id) then
    return nil, "inventory_full"
  end
  return target_id
end

return M
