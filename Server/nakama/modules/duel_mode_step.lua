-- Only room-owned state reaches the private worker. Lua applies completed
-- transitions and retains the durable action sequence and settlement journal.
local nk = require("nakama")
local M = {}
local cooldowns = {"cross_cd", "square_cd", "petard_cd", "shield_cd", "fury_cd"}

function M.active(state)
  return M.bridge.uses_native(state)
end

local function request(state, step)
  local ok, reply = pcall(function()
    local worker = assert(M.bridge.native_worker(state))
    return nk.json_decode(nk.match_signal(worker, nk.json_encode({modeStep=step})))
  end)
  if not ok or type(reply) ~= "table" or not reply.ok or reply.engine ~= "go" or type(reply.modeStep) ~= "table" then
    nk.logger_warn("native combat mode step unavailable")
    return nil, "combat_unavailable"
  end
  return reply.modeStep
end

function M.race_goal(state, actor, goal)
  return {goal=goal or M.goal_for(state), actorFirst=state.race_first_user_id == actor,
    hasLast=state.race_last_turn_user_id ~= nil, actorLast=state.race_last_turn_user_id == actor,
    thresholdActor=state.race_threshold_user_id == actor}
end

local function pass_stats(st)
  local cds = {}
  for i, key in ipairs(cooldowns) do cds[i] = st[key] or 0 end
  return {cooldowns=cds, shields={st.shield_t1 or 0, st.shield_t2 or 0, st.shield_t3 or 0}}
end

local function valid_switch(s)
  if type(s) ~= "table" or type(s.shields) ~= "table" or type(s.cooldowns) ~= "table"
      or #s.shields ~= 3 or #s.cooldowns ~= 5 then return false end
  for _, values in ipairs({s.shields, s.cooldowns}) do
    for _, n in ipairs(values) do if type(n) ~= "number" then return false end end
  end
  return true
end

function M.turn_pass(state, actor, opponent, timeout)
  local a, b = state.stats[actor], state.stats[opponent]
  local step = request(state, {pass={timeout=timeout, pvp=state.mode=="pvp", tournament=state.arena_mirror~=nil,
    actorIsPveBot=state.mode=="pve" and actor==state.bot_user_id,
    nextIsPveBot=state.mode=="pve" and opponent==state.bot_user_id, priorMisses=(state.missed_turns or {})[actor] or 0,
    actor=pass_stats(a), opponent=pass_stats(b),
    race=state.pvp_race and {goal=M.race_goal(state,actor), actorMana=a.mana, opponentMana=b.mana} or nil}})
  local p = step and step.pass
  if type(p) ~= "table" or (p.misses ~= nil and type(p.misses) ~= "number") then return nil end
  if p.next == "race" and (p.raceDecision == "actor" or p.raceDecision == "opponent" or p.raceDecision == "draw") then return p end
  if p.next == "forfeit" and p.misses ~= nil then return p end
  if p.next == "switch" and type(p.clearStreak) == "boolean" and valid_switch(p.switch) and
      (p.mirror == nil or valid_switch(p.mirror)) then return p end
end

function M.prepare_mine(state)
  local skill = state._mine_ability
  if state.active_user_id ~= state.bot_user_id or not skill or not state.round_number then return end
  if skill.checked_round == state.round_number then return skill.pending_popup end
  local def = skill.definition
  local bot, hero = state.stats[state.bot_user_id], state.stats[state.owner_user_id]
  local step = request(state, {mine={ability=def.id, cost=def.mana_cost,
    round=state.round_number, checkedRound=skill.checked_round, casts=skill.casts,
    initialArmor=skill.initial_armor, armor=hero.base_armor, mana=bot.mana, damage=bot.base_damage}})
  local result = step and step.mine
  if not result then return nil, "combat_unavailable" end
  local armor_lost = hero.base_armor - result.armor
  skill.checked_round, skill.casts = result.checkedRound, result.casts
  bot.mana, bot.base_damage, hero.base_armor = result.mana, result.damage, result.armor
  skill.pending_popup = nil
  if result.triggered then
    skill.pending_popup = def.title .. (def.id == "sticky_wrath" and "\n+10% к урону" or ("\n−" .. armor_lost .. " к броне"))
  end
  return skill.pending_popup
end

function M.boss_context(state, actor, opponent)
  local g, st, other = state.global_boss, state.stats[actor], state.stats[opponent]
  local cds = {}
  for i, key in ipairs(cooldowns) do cds[i] = other[key] or 0 end
  return {actorIsBoss=actor == state.bot_user_id, playerTurns=g.player_turns or 0,
    maxTurns=state._boss_config.max_turns, bossPrepared=g.boss_turn_prepared == true,
    actorShields={st.shield_t1 or 0, st.shield_t2 or 0, st.shield_t3 or 0}, opponentCooldowns=cds}
end

function M.boss_step(state, actor, opponent, pass)
  local bot, hero = state.stats[state.bot_user_id], state.stats[state.owner_user_id]
  local g, cfg = state.global_boss, state._boss_config
  local step = request(state, {boss={turn=M.boss_context(state,actor,opponent), pass=pass == true,
    ownTurn=g.boss_own_turn or 0, nextScreamTurn=g.next_scream_turn or 1,
    damage=bot.base_damage, crit=bot.base_crit, heroHP=hero.hp, heroInitialHP=hero.initial_hp or hero.max_hp or 1,
    bastionPercent=hero.relic and hero.relic.kind == "bastion" and hero.relic.power or 0,
    adaptationDamagePercent=cfg.adaptation_damage_percent or 1, adaptationCritPercent=cfg.adaptation_crit_percent or 1,
    screamHPPercent=cfg.scream_hp_percent or 20, screamCooldown=cfg.scream_cooldown_turns or 2}})
  local b = step and step.boss
  if not b then return nil, "combat_unavailable" end
  if b.kind == "adapt" then
    g.adaptation_triggered, g.boss_own_turn = true, b.ownTurn
    bot.base_damage, bot.base_crit, bot.base_heal = b.damage, b.crit, 0
  elseif b.kind == "scream" then
    g.scream_triggered, g.scream_damage, g.next_scream_turn = true, b.screamDamage, b.nextScreamTurn
    hero.hp = b.heroHP
  end
  return b
end

function M.boss_switch(state, actor, opponent, finish)
  local st, other = state.stats[actor], state.stats[opponent]
  st.shield_t1, st.shield_t2, st.shield_t3 = finish.actorShields[1], finish.actorShields[2], finish.actorShields[3]
  st.fury_active, st.fury_bomb_bonus = false, 0
  for i, key in ipairs(cooldowns) do other[key] = finish.opponentCooldowns[i] end
end

return M
