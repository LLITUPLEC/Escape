-- Server-to-server bridge for authoritative duel rules. Workers are
-- stateless, cannot accept clients, and never receive account or session IDs.
local nk = require("nakama")
local M = {}
local cooldown_fields = {"cross_cd", "square_cd", "petard_cd", "shield_cd", "fury_cd"}
local defaults, rule_keys, max_mana, turn_context, boss_context
function M.configure(config, keys, mana_cap, make_turn, make_boss)
  defaults, rule_keys, max_mana, turn_context, boss_context = config, keys, mana_cap, make_turn, make_boss
end
local rule_shards = 4
-- Lifecycle operations can wait on the fixture's sixteen database connections.
-- Keep that concurrency available without allocating a Lua VM per Classic room.
local lifecycle_shards = 16
local prefix = "escape:qa:classic-go:"
local lifecycle = "escape:qa:classic-lifecycle:"
local route_key = "escape:qa:all-realtime-go"

function M.bootstrap(all_modes)
  for i = 1, rule_shards do
    nk.localcache_put(prefix .. i, assert(nk.match_create("escape_classic_rules_go", {})))
  end
  for i = 1, lifecycle_shards do
    nk.localcache_put(lifecycle .. i, assert(nk.match_create("duel_classic_lifecycle", {})))
  end
  if all_modes then nk.localcache_put(route_key,true) end
end

function M.worker(match_id)
  local head = assert(tonumber(match_id:sub(1, 8), 16), "invalid Classic match ID")
  return assert(nk.localcache_get(prefix .. (1 + head % rule_shards)), "local Classic worker unavailable")
end

function M.lifecycle_for(user_id)
  local head = assert(tonumber(user_id:sub(1, 8), 16), "invalid invited user")
  return assert(nk.localcache_get(lifecycle .. (1 + head % lifecycle_shards)), "local Classic lifecycle unavailable")
end

-- Only server-owned admission parameters reach this function. Regular runtime
-- deployments have no Go route installed until explicitly configured.
function M.create(params)
  if nk.localcache_get and nk.localcache_get(route_key) == true then
    local identity = params.owner_user_id
    if not identity then
      local first = assert(params.invited and params.invited[1], "duel has no participant")
      identity = (first.presence or first).user_id
    end
    params.classic_go_bridge = M.lifecycle_for(identity)
    return nk.match_create("escape_duel_room_go", params)
  end
  return nk.match_create("duel_match3", params)
end

-- Only copy rules-relevant statistics. The account, equipment and balance
-- snapshots on the room are not serialized a second time inside each actor.
local function stats(st)
  local frenzy, relic = st.consumable_frenzy, st.relic
  local effect = frenzy and frenzy.effect
  return { hp=st.hp, max_hp=st.max_hp, mana=st.mana, base_damage=st.base_damage,
    base_armor=st.base_armor, base_crit=st.base_crit, shield_t1=st.shield_t1,
    shield_t2=st.shield_t2, shield_t3=st.shield_t3, fury_active=st.fury_active,
    fury_bomb_bonus=st.fury_bomb_bonus, base_heal=st.base_heal,
    cross_cd=st.cross_cd, square_cd=st.square_cd, petard_cd=st.petard_cd,
    shield_cd=st.shield_cd, fury_cd=st.fury_cd, race_petard_bank=st.race_petard_bank,
    relic=relic and {kind=relic.kind,power=relic.power} or nil,
    consumable_damage_mult=st.consumable_damage_mult, consumable_armor_mult=st.consumable_armor_mult,
    consumable_healing_mult=st.consumable_healing_mult, consumable_healing_add=st.consumable_healing_add,
    consumable_crit_add=st.consumable_crit_add, consumable_frenzy=frenzy and {
      started_at=frenzy.started_at, ends_at=frenzy.ends_at, effect=effect and {
        crit=effect.crit,seconds=effect.seconds,turn_seconds=effect.turn_seconds} or nil} or nil }
end

-- parse_action also normalizes unused coordinates supplied by older clients.
-- Go decodes integer coordinates strictly. Leave a validated coordinate alone
-- and normalize only an unused field that cannot be encoded as a safe integer.
local swap_fields = {"fromX", "fromY", "toX", "toY"}
local centre_fields = {"cx", "cy"}
local all_fields = {"fromX", "fromY", "toX", "toY", "cx", "cy"}
local function wire_action(action)
  local ignored = all_fields
  if action.actionType == 1 then ignored = centre_fields
  elseif action.actionType == 2 or action.actionType == 3 then ignored = swap_fields end
  local copy
  for _, key in ipairs(ignored) do
    local value = action[key]
    if value ~= nil and (type(value) ~= "number" or value ~= math.floor(value)
        or math.abs(value) > 9007199254740991) then
      if not copy then
        copy = {}
        for name, original in pairs(action) do copy[name] = original end
      end
      copy[key] = -1
    end
  end
  return copy or action
end

function M.uses_native(state)
  return state.classic_go_worker or state.duel_board_worker
    or (state.mine_turn and nk.localcache_get and nk.localcache_get(route_key) == true)
end

-- On-demand mines survive process restarts. The current worker is looked up
-- by owner; its process-local instance ID must never enter the saved snapshot.
function M.native_worker(state)
  return state.classic_go_worker or state.duel_board_worker or
    (state.mine_turn and M.worker(state.owner_user_id))
end

local function combat_rules(state)
  local source = state.combat_rules or {}
  if not defaults then return source end
  local rules = source
  local function fill(key)
    if source[key] == nil and defaults[key] ~= nil then
      if rules == source then
        rules = {}
        for k,v in pairs(source) do rules[k] = v end
      end
      rules[key] = defaults[key]
    end
  end
  for _,key in ipairs(rule_keys) do fill(key) end
  fill("GEM_MANA")
  return rules
end

function M.combat_input(state, action, actor_id, opponent_id, charge_ability)
  local queues = state.spawn_queues
  if not action then
    queues = nil -- Simulations must never see the real upcoming pieces.
  elseif not state.mine_turn then
    queues = {}
    for x = 0, 5 do queues[x+1] = state.spawn_queues[x] end
  end
  local boss, race = state.global_boss, state.pvp_race == true
  local combat = {race=race, pro=state.pvp_pro==true, pve=state.mode=="pve",
    globalBoss=not not boss, actorIsBot=actor_id==state.bot_user_id,
    now=os.time(), chargeAbility=charge_ability==true}
  if race then
    combat.raceActions = (state.race_actions or {})[actor_id] or 0
    combat.raceMaxMana = max_mana and max_mana(state) or state.race_max_mana
    combat.raceBombTurnBonus = state.race_bomb_turn_bonus == true
  end
  return {board=state.board, queues=queues, action=action and wire_action(action),
    actor=stats(state.stats[actor_id]), opponent=stats(state.stats[opponent_id]),
    affix=state.pvp_aura_affix or (state.pve_run and state.pve_run.affix) or "",
    rules=combat_rules(state), combat=combat,
    turn=charge_ability and not boss and turn_context and turn_context(state,actor_id,opponent_id) or nil,
    bossTurn=charge_ability and boss and boss_context(state,actor_id,opponent_id) or nil}
end

function M.choose_bot(state, bot_id, opponent_id, options)
  local input = M.combat_input(state, nil, bot_id, opponent_id, false)
  input.bot = options
  local reply = nk.json_decode(nk.match_signal(M.native_worker(state), nk.json_encode(input)))
  assert(reply.combatVersion == 1 and reply.ok == true and type(reply.bot) == "table" and not reply.error,
    "invalid native bot result")
  local choice = reply.bot
  assert(type(choice.survival) == "boolean" and type(choice.killPlan) == "string"
    and (choice.action == nil or (type(choice.action) == "table" and type(choice.action.actionType) == "number"
      and choice.action.actionType >= 1 and choice.action.actionType <= 6)), "incomplete native bot choice")
  state.bot_survival_mode = choice.survival
  state.bot_kill_plan = choice.killPlan ~= "" and choice.killPlan or nil
  return choice.action
end

function M.resolve(state, action, actor_id, opponent_id, charge_ability)
  local input = M.combat_input(state, action, actor_id, opponent_id, charge_ability)
  local reply = nk.json_decode(nk.match_signal(M.native_worker(state), nk.json_encode(input)))
  assert(reply.combatVersion == 1 and type(reply.ok) == "boolean" and not reply.error, "invalid native combat reply")
  if not reply.ok then
    assert(type(reply.reason) == "string", "missing native reject reason")
    return reply
  end
  assert(#reply.board == 48 and #reply.queues == 6 and type(reply.actor.hp) == "number"
    and type(reply.actor.mana) == "number" and type(reply.opponent.hp) == "number"
    and type(reply.opponent.mana) == "number" and type(reply.frames) == "table"
    and type(reply.actor.shield_t1) == "number" and type(reply.actor.shield_t2) == "number"
    and type(reply.actor.shield_t3) == "number" and type(reply.actor.fury_active) == "boolean"
    and type(reply.actor.fury_bomb_bonus) == "number" and type(reply.extra) == "boolean"
    and type(reply.keep) == "boolean" and type(reply.crit) == "boolean"
    and type(reply.lines5) == "number" and type(reply.lines6) == "number"
    and (not charge_ability or not cooldown_fields[action.actionType-1] or type(reply.abilityCooldown)=="number"),
    "incomplete native combat result")
  if input.turn then
    local turn = reply.turn
    assert(type(turn) == "table" and type(turn.actorHp) == "number" and
      (turn.next == "keep" or turn.next == "extra" or (turn.next == "ended" and
       (turn.winner == "actor" or turn.winner == "opponent" or turn.winner == "draw"))
       or (turn.next == "switch" and turn.switch and #turn.switch.shields == 3 and #turn.switch.cooldowns == 5)),
      "incomplete native turn transition")
    if input.turn.raceGoal then
      local decision = turn.raceDecision
      assert(decision == "continue" or (decision == "last" and turn.next == "switch")
        or (turn.next == "ended" and decision == turn.winner), "incomplete native race decision")
    end
  elseif input.bossTurn then
    local finish = reply.bossFinish
    assert(type(finish) == "table" and type(finish.playerTurns) == "number" and type(finish.prepared) == "boolean"
      and type(finish.switchTurn) == "boolean" and (not finish.switchTurn or
        (#finish.actorShields == 3 and #finish.opponentCooldowns == 5)), "incomplete native boss transition")
  end
  return reply
end

function M.apply_board(state, reply)
  state.board = reply.board
  if state.mine_turn then
    state.spawn_queues = reply.queues
  else
    for x=0,5 do state.spawn_queues[x] = reply.queues[x+1] end
  end
end

function M.apply(state, action, actor_id, opponent_id, reply, achievements)
  if not reply.ok then return false, reply.reason, false, false, {} end
  state._action_damage_flat, state._action_ankh_count = 0, 0
  state._monster_rage_bombs_action, state._action_mana_drain = 0, reply.manaDrain or 0
  state._sync_popup = nil
  state._native_turn, state._native_boss_finish = reply.turn, reply.bossFinish

  M.apply_board(state, reply)
  -- Only fields the resolver can change are committed to the live stats.
  local actor, opponent = state.stats[actor_id], state.stats[opponent_id]
  actor.hp, actor.mana = reply.actor.hp, reply.actor.mana
  actor.shield_t1, actor.shield_t2, actor.shield_t3 = reply.actor.shield_t1, reply.actor.shield_t2, reply.actor.shield_t3
  actor.fury_active, actor.fury_bomb_bonus = reply.actor.fury_active, reply.actor.fury_bomb_bonus
  if reply.actor.base_damage ~= nil then actor.base_damage = reply.actor.base_damage end
  if state.pvp_race then actor.race_petard_bank = reply.actor.race_petard_bank or 0 end
  if reply.abilityCooldown ~= nil then actor[cooldown_fields[action.actionType-1]] = reply.abilityCooldown end
  if reply.bossDamageRaw and reply.bossDamageRaw > 0 then
    state._global_boss_damage_raw = (state._global_boss_damage_raw or 0) + reply.bossDamageRaw
  end
  opponent.hp, opponent.mana = reply.opponent.hp, reply.opponent.mana
  state.last_crit = reply.crit
  if reply.shuffled then state._sync_popup = "Нет доступных ходов.\nПеремешиваем поле" end
  if reply.lines5 > 0 then achievements.inc_session(state, actor_id, achievements.stat_key_line5(), reply.lines5) end
  if reply.lines6 > 0 then achievements.inc_session(state, actor_id, achievements.stat_key_line6(), reply.lines6) end
  if reply.lines5 >= 2 then achievements.inc_session(state, actor_id, achievements.stat_key_dnn(), 1) end
  if reply.streakEligible then achievements.note_five_plus_streak(state, actor_id, reply.lines5 > 0) end
  if reply.damage then
    achievements.note_combat_damage(state, actor_id, opponent_id, action.actionType,
      reply.damage.dealt, reply.damage.blocked, reply.damage.crit)
  end
  return true, nil, reply.extra, reply.keep, reply.frames
end

return M
