-- Apply the Go transition only after the final cascade. Achievements observe
-- both the post-hit and post-affix HP, and animations keep their original field.
local function load_module(name)
  local ok, mod = pcall(require, "modules." .. name)
  if ok then return mod end
  return require(name)
end
local CFG = load_module("duel_match3_config")
local ModeStep = load_module("duel_mode_step")
local M = {}
local cooldowns = {"cross_cd", "square_cd", "petard_cd", "shield_cd", "fury_cd"}

function M.input(state, actor_id, opponent_id)
  if state.global_boss or state._sim_metrics then return nil end
  local actor, opponent = state.stats[actor_id], state.stats[opponent_id]
  local cds = {}
  for i, key in ipairs(cooldowns) do cds[i] = opponent[key] or 0 end
  local rules = state.combat_rules or CFG
  return {pve=state.mode=="pve", botActing=actor_id==state.bot_user_id,
    initialHp=actor.initial_hp or actor.max_hp or CFG.MAX_HP, botTurns=state.affix_bot_turns or 0,
    acidFraction=rules.ACID_HP_LOSS_PCT or CFG.ACID_HP_LOSS_PCT,
    regenFraction=rules.REGEN_HP_PCT or CFG.REGEN_HP_PCT,
    opponentCDs=cds, raceGoal=state.pvp_race and ModeStep.race_goal(state,actor_id) or nil}
end

function M.switch(state, actor_id, opponent_id, turn)
  if not turn then return false end
  local next_stats = assert(turn.switch, "missing native switch")
  local actor, opponent = state.stats[actor_id], state.stats[opponent_id]
  local shields = next_stats.shields
  actor.shield_t1, actor.shield_t2, actor.shield_t3 = shields[1], shields[2], shields[3]
  actor.fury_active, actor.fury_bomb_bonus = false, 0
  for i, key in ipairs(cooldowns) do opponent[key] = next_stats.cooldowns[i] end
  return true
end

return M
