local M = {}
M.MAX_BATCH = 5000
local ok, Gameplay=pcall(require,"modules.duel_server_settings_gameplay")
if not ok then Gameplay=require("duel_server_settings_gameplay") end
local by_floor = { [4] = "craft_boost_15", [8] = "craft_boost_30", [12] = "craft_boost_60" }
local drops = { easy = 1, medium = 2, hard = 3 }
local specs = {
  craft_boost_15 = { seconds = 900, name = "Кузнечная искра", quality = "normal" },
  craft_boost_30 = { seconds = 1800, name = "Маятник горна", quality = "rare" },
  craft_boost_60 = { seconds = 3600, name = "Хронометр горна", quality = "epic" },
}

function M.seconds(id,rules)
  return specs[id] and Gameplay.number(rules or Gameplay.snapshot(),"workshop.boost."..id..".seconds",specs[id].seconds) or nil
end

function M.drop(floor, is_boss, difficulty,rules)
  local id = is_boss and by_floor[floor] or nil
  return id, id and drops[difficulty] and Gameplay.number(rules or Gameplay.snapshot(),"workshop.boost.drop."..difficulty,drops[difficulty]) or nil
end

function M.terms(rules)
  rules=rules or Gameplay.snapshot()
  local terms={schema=1,boosts={},max_boost_count=M.MAX_BATCH,max_gold_count=M.MAX_BATCH}
  for _,id in ipairs({"craft_boost_15","craft_boost_30","craft_boost_60"}) do
    terms.boosts[#terms.boosts+1]={def_id=id,seconds=M.seconds(id,rules)}
  end
  return terms
end

-- Existing installations keep their larger catalog in Storage. Fill only the new IDs.
function M.merge_defs(defs)
  for id, spec in pairs(specs) do
    if defs[id] == nil then
      defs[id] = { name = spec.name, kind = "material", quality = spec.quality, tier = 1, max_stack = 99, sale_price = 0 }
    elseif defs[id].name == nil then defs[id].name = spec.name end
  end
end

function M.read_receipts(value)
  return type(value) == "table" and value or {}
end

function M.remember(sheet, request_id, receipt)
  local entries = M.read_receipts(sheet.workshop_rush_receipts)
  for i = #entries, 32, -1 do table.remove(entries, 1) end
  receipt.request_id = request_id
  entries[#entries + 1] = receipt
  sheet.workshop_rush_receipts = entries
end

function M.receipt(sheet, request_id)
  for _, row in ipairs(M.read_receipts(sheet.workshop_rush_receipts)) do
    if type(row) == "table" and row.request_id == request_id then return row end
  end
end

return M
