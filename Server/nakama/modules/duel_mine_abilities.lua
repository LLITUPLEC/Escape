-- Mine-only abilities run before ordinary AI and never consume the turn.
local M = {}
local abilities = {
  mine_10 = {
    floor = 10, id = "sticky_wrath", title = "Липкая ярость", mana_cost = 10,
    description = "В начале своего хода увеличивает текущий урон на 10%. Каждый раз прибавка считается от уже усиленного урона и действует до конца боя.",
  },
  mine_11 = {
    floor = 11, id = "quiet_corrosion", title = "Тихая коррозия", mana_cost = 0,
    description = "В начале своего хода снимает 10% от начальной брони героя. После десяти срабатываний базовая броня равна нулю. Временная броня от «Щита» сохраняется.",
  },
}

function M.for_monster(bot_id, floor)
  local ability = abilities[bot_id]
  if ability and ability.floor == floor then return ability end
end

function M.initialize(state)
  local run = state.pve_run
  if state.mode ~= "pve" or state.pvp_race or state.arena_mirror or state.global_boss
      or not run or run.arena_suppress_all then return end
  local ability = M.for_monster(state.bot_id, run.floor)
  if not ability then return end
  state._mine_ability = {
    definition = ability,
    initial_armor = math.max(0, tonumber(state.stats[state.owner_user_id].base_armor) or 0),
    casts = 0,
  }
end

function M.prepare_turn(state)
  local skill = state._mine_ability
  if not skill or state.active_user_id ~= state.bot_user_id then return end
  local round = state.round_number
  if not round or skill.checked_round == round then return end
  skill.checked_round = round

  local actor = state.stats[state.bot_user_id]
  local def = skill.definition
  if actor.mana < def.mana_cost then return end
  if def.id == "sticky_wrath" then
    actor.mana = actor.mana - def.mana_cost
    actor.base_damage = math.ceil(actor.base_damage * 110 / 100)
    return def.title .. "\n+10% к урону"
  end

  if skill.casts >= 10 or skill.initial_armor == 0 then return end
  skill.casts = skill.casts + 1
  local target = state.stats[state.owner_user_id]
  local previous_armor = target.base_armor
  target.base_armor = math.floor(skill.initial_armor * (10 - skill.casts) / 10 + 0.5)
  return def.title .. "\n−" .. (previous_armor - target.base_armor) .. " к броне"
end

function M.start_extra_turn(state, actor)
  if state._mine_ability and actor == state.bot_user_id then
    -- An earned extra turn shares the displayed round. Free actions do not reset it.
    state._mine_ability.checked_round = nil
  end
end

return M
