-- Equipment-triggered relic effects and the independent floor-12 recipe roll.
local M = {}
local ok,Gameplay=pcall(require,"modules.duel_server_settings_gameplay")
if not ok then Gameplay=require("duel_server_settings_gameplay") end
local families = { "capacitor", "bastion", "echo" }
local effect_limits = { capacitor = 30, bastion = 40, echo = 80 }
local boss_recipes = { easy = "blue", medium = "purple", hard = "gold" }

function M.effect(kind, value)
  local limit = effect_limits[kind]
  if not limit or type(value) ~= "number" or value < 1 or value > limit or value ~= math.floor(value) then
    return nil
  end
  return { kind = kind, power = value }
end

function M.relic_for_sheet(sheet, defs, slot_index)
  local equipped_id = sheet.equipment and sheet.equipment[slot_index]
  local definition = equipped_id and defs[equipped_id]
  if not definition or definition.kind ~= "equipment" or definition.slot ~= "Relic" then return nil end
  return M.effect(definition.relic_effect, definition.relic_power)
end

function M.finish_mana(actor, mana_before, maximum)
  local relic = actor.relic
  if relic and relic.kind == "capacitor" and actor.mana > mana_before then
    actor.mana = math.min(maximum, actor.mana + relic.power)
  end
end

function M.block_damage(actor, remaining)
  local relic = actor.relic
  if not relic or relic.kind ~= "bastion" or remaining <= 0 then return 0 end
  return math.floor(remaining * relic.power / 100 + 0.5)
end

function M.healing(actor, amount)
  local relic = actor.relic
  if relic and relic.kind == "echo" then
    return math.floor(amount * (100 + relic.power) / 100 + 0.5)
  end
  return amount
end

function M.boss_recipe_pool(floor, boss, difficulty)
  local color = boss_recipes[difficulty]
  if not boss or floor ~= 12 or not color then return nil end
  local result = {}
  for i, family in ipairs(families) do
    result[i] = "recipe_relic_" .. family .. "_" .. color
  end
  return result, color, Gameplay.number(Gameplay.snapshot(),"mine.relic_recipe_chance_percent",25)
end

function M.eligible_boss_recipes(floor, boss, difficulty, known_or_owned, available)
  local pool, color, chance = M.boss_recipe_pool(floor, boss, difficulty)
  if not pool then return nil end
  local eligible = {}
  for _, id in ipairs(pool) do
    if available[id] and available[id].kind == "recipe" and not known_or_owned(id) then
      eligible[#eligible + 1] = id
    end
  end
  if #eligible > 0 then return eligible, color, chance end
end

function M.pick_boss_recipe(floor, boss, difficulty, known_or_owned, available, random)
  local eligible, color, chance = M.eligible_boss_recipes(floor, boss, difficulty, known_or_owned, available)
  if not eligible then return nil end
  random = random or math.random
  if random() < chance / 100 then return eligible[random(#eligible)], color end
end

function M.shop_offers()
  local names = { capacitor = "Конденсатор", bastion = "Печать бастиона", echo = "Эхо жизни" }
  local offers = {}
  for i, family in ipairs(families) do
    local id = "recipe_relic_" .. family .. "_green"
    offers[i] = {
      id = id, tab = "supplies", title = "Рецепт «" .. names[family] .. " I»",
      description = "Чертёж зелёной реликвии. Изучите рецепт и изготовьте реликвию в мастерской.",
      badge = "РЕЛИКВИЯ", currency = "matter", price = 40, enabled = true, featured = false,
      items = { { def_id = id, amount = 1 } },
    }
  end
  return offers
end

return M
