-- Read one protected balance snapshot at an operation boundary. Loading the
-- registry lazily avoids a cycle through its tournament reward dependencies.
local M = {}
local function settings()
  local loaded = package.loaded["modules.duel_server_settings"] or package.loaded.duel_server_settings
  if type(loaded) == "table" then return loaded end
  local ok, value = pcall(require, "modules.duel_server_settings")
  if not ok then ok, value = pcall(require, "duel_server_settings") end
  return ok and type(value) == "table" and value or nil
end
function M.snapshot()
  local rules = settings()
  if not rules or type(rules.read) ~= "function" then return {} end
  local values = type(rules.cached_values)=="function" and rules.cached_values() or rules.read()
  assert(type(values)=="table","settings_storage_unavailable")
  return values
end
function M.number(values, key, fallback)
  local rules = settings()
  if not rules or type(rules.value) ~= "function" then return fallback end
  local ok, value = pcall(rules.value, values or {}, key)
  if not ok or type(value) ~= "number" or value ~= value or value == math.huge or value == -math.huge then return fallback end
  return value
end
function M.mine_multiplier(difficulty, fallback)
  return M.number(M.snapshot(), "mine.rewards.multiplier." .. tostring(difficulty), fallback)
end
function M.ingot_chance(floor)
  local cycle=math.max(1,math.min(12,math.floor(tonumber(floor) or 1)))%4
  if cycle==0 then return 1 end
  return M.number(M.snapshot(),"mine.ingot.floor_cycle."..cycle..".chance",cycle*.25)
end
function M.energy_terms(CFG)
  CFG=type(CFG.runtime_snapshot)=="function" and CFG.runtime_snapshot() or CFG
  return {schema=1,matter_cost=CFG.PVE_ENERGY_BUY_MATTER_COST or 1,matter_grant=CFG.PVE_ENERGY_BUY_MATTER_GRANT or 100,
    gold_cost=CFG.PVE_ENERGY_BUY_GOLD_COST or 1000,gold_grant=CFG.PVE_ENERGY_BUY_GOLD_GRANT or 100}
end
function M.rush_terms(CFG,values)
  CFG=type(CFG.runtime_snapshot)=="function" and CFG.runtime_snapshot() or CFG
  local ok,Boosts=pcall(require,"modules.duel_workshop_boosts")
  if not ok then Boosts=require("duel_workshop_boosts") end
  local terms=Boosts.terms(values)
  terms.gold=CFG.WORKSHOP_CRAFT_RUSH_GOLD or 500
  terms.seconds=CFG.WORKSHOP_CRAFT_RUSH_SECONDS or 1200
  return terms
end
-- Missing quote fields identify earlier clients. Keep their original offers
-- usable; changed terms require the player to review an updated offer first.
function M.quote_matches(expected_cost,expected_seconds,cost,seconds,legacy_cost,legacy_seconds)
  if expected_cost==nil and expected_seconds==nil then return cost==legacy_cost and seconds==legacy_seconds end
  return type(expected_cost)=="number" and type(expected_seconds)=="number" and expected_cost==cost and expected_seconds==seconds
end
return M
