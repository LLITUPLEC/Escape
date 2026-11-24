-- Exercise the live bot loop and turn completion; fixed actions isolate the scheduling rule.
local E = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local Abilities = E.Runtime.MineAbilities
local Rounds = E.Runtime.Rounds
E.Runtime.Pvp = { cache_player_levels=function() end }

local snapshots = {}
local dispatcher = { broadcast_message=function(_, msg) snapshots[#snapshots + 1] = msg end }
local function fixture(floor, first)
  local s = E.init_state({ max_hp=30000, base_armor=337, shield_t1=3 }, { max_hp=30000, base_damage=200, mana=100 })
  s.global_boss = nil
  s.pve_run.floor = floor
  s.bot_id = "mine_" .. floor
  s.presences = {hero={user_id="hero"}}
  s.turn_deadline_tick = 200
  s.turn_deadline_paused = false
  Rounds.start(s, first or s.bot_user_id)
  s.bot_turn_pending = true
  s.bot_turn_ready_tick = 12
  Abilities.initialize(s)
  return s
end

local file = assert(io.open("Server/nakama/modules/duel_match3.lua"))
local source = file:read("*a")
file:close()
local start = assert(source:find("local function match_loop", 1, true))
local finish = assert(source:find("local function match_terminate", start, true))
local chosen = {}
local actions = {
  {actionType=4, keep=true},
  {actionType=1, extra=true},
  {actionType=1},
  {actionType=1},
}
local env = setmetatable({
  Runtime={Rounds=Rounds, MineAbilities=Abilities, ModeStep=E.Runtime.ModeStep,
    TestAccounts=E.Runtime.TestAccounts,
    Presence={expired=function() return {} end, filter_messages=function(_, list) return list end},
    RateLimit={filter_match_messages=function(_, list) return list end}},
  CFG=E.CFG, nk={time=function() return 100000 end,json_encode=function(v) return v end},
  Ach={clear_five_plus_streak=function() end},
  other_player_id=function(s, actor) return actor == "hero" and s.bot_user_id or "hero" end,
  tick_buffs_end_turn=E.tick_buffs, tick_cooldowns=E.tick_cooldowns,
  try_finish_race_on_last_turn_forfeit=function() return false end,
  turn_seconds_for_state=function() return 30 end, bot_think_delay_ticks=function() return 12 end,
  make_sync_msg=E.make_sync, action_mana_cost=E.action_cost,
  broadcast_sync=function(_, s, action, extra, steps, tick) dispatcher.broadcast_message(nil, E.make_sync(s, action, extra, steps, nil, tick, "")) end,
  choose_bot_action=function(s, bot)
    local actor = s.stats[bot]
    chosen[#chosen + 1] = {damage=actor.base_damage, mana=actor.mana, round=s.round_number}
    return actions[#chosen]
  end,
  resolve_action=function(s, action, actor, opponent, charge)
    if action.actionType == 4 then return E.resolve(s, action, actor, opponent, charge) end
    return true, nil, action.extra, action.keep, {}
  end,
  finish_turn_and_broadcast=E.finish_turn,
}, {__index=_G})
dofile("Server/nakama/tests/core_combat_rules_fixture.lua")(env)
local board_sync = assert(loadstring(assert(source:match("(function Runtime%.send_board_sync.-)local function broadcast_sync"))))
setfenv(board_sync, env)()
local chunk = assert(loadstring(source:sub(start, finish - 1) .. "\nreturn match_loop"))
setfenv(chunk, env)
local loop = chunk()
local function run(tick, s, messages)
  return loop({}, dispatcher, tick, s, messages or {})
end
local function message(code)
  return {sender={user_id="hero"}, op_code=code}
end

local s = fixture(10)
run(11, s, {message(E.CFG.OP_SNAPSHOT_REQUEST)})
assert(#chosen == 0 and s.stats[s.bot_user_id].base_damage == 200 and snapshots[#snapshots].boardPopup == "")
run(12, s)
assert(chosen[1].damage == 220 and chosen[1].mana == 90 and s.stats[s.bot_user_id].mana == 60)
assert(s.active_user_id == s.bot_user_id and s.turn_deadline_tick == 200)
assert(snapshots[#snapshots].actionType == 4 and snapshots[#snapshots].boardPopup:find("Липкая ярость", 1, true))
print("PASS Lopun applies the passive before ordinary AI and leaves Petard and its timer intact")

run(13, s, {message(17), message(E.CFG.OP_SNAPSHOT_REQUEST)})
assert(#chosen == 1 and snapshots[#snapshots].boardPopup == "")
run(s.bot_turn_ready_tick, s)
assert(chosen[2].damage == 220 and chosen[2].mana == 60 and chosen[2].round == 1)
assert(s.turn_deadline_paused and s.active_user_id == s.bot_user_id and snapshots[#snapshots].boardPopup == "")
run(s.turn_pause_started_tick + 1, s, {message(17), message(17), message(E.CFG.OP_SNAPSHOT_REQUEST)})
run(s.bot_turn_ready_tick, s)
assert(chosen[3].damage == 242 and chosen[3].mana == 50 and chosen[3].round == 1)
assert(s.active_user_id == "hero")
print("PASS Free moves, duplicate readiness and reconnect snapshots cannot recast, but an earned extra turn can")

E.finish_turn(dispatcher, s, {actionType=1}, false, false, s.turn_pause_started_tick + 1, E.CFG.TICK_RATE, {})
run(s.turn_pause_started_tick + 1, s, {message(17)})
run(s.bot_turn_ready_tick, s)
assert(chosen[4].damage == 267 and chosen[4].mana == 40 and chosen[4].round == 2)
print("PASS Lopun repeatedly scales current rather than initial damage on later rounds")

s = fixture(10)
local bot = s.stats[s.bot_user_id]
bot.mana = 9
assert(not Abilities.prepare_turn(s) and bot.base_damage == 200 and bot.mana == 9)
bot.mana = 10
assert(not Abilities.prepare_turn(s) and bot.mana == 10)
Rounds.set_active(s, "hero")
Rounds.set_active(s, s.bot_user_id)
assert(Abilities.prepare_turn(s) and bot.base_damage == 220 and bot.mana == 0)
print("PASS Lopun skips an unaffordable cast for the turn and accepts exactly 10 mana on the next")

for _, first in ipairs({"hero", "zz-bot-global"}) do
  s = fixture(11, first)
  local hero = s.stats.hero
  s.stats[s.bot_user_id].mana = 0
  Rounds.set_active(s, s.bot_user_id)
  for cast = 1, 10 do
    local popup = Abilities.prepare_turn(s)
    assert(popup and popup:find("Тихая коррозия", 1, true))
    assert(hero.base_armor == math.floor(337 * (10 - cast) / 10 + 0.5) and hero.shield_t1 == 3)
    assert(not Abilities.prepare_turn(s) and s.stats[s.bot_user_id].mana == 0)
    Rounds.set_active(s, "hero")
    Rounds.set_active(s, s.bot_user_id)
  end
  assert(not Abilities.prepare_turn(s) and hero.base_armor == 0 and hero.shield_t1 == 3)
end
print("PASS Shorokh corrodes exactly one tenth of initial armor with zero mana and preserves Shield")

for _, excluded in ipairs({"pvp_race", "arena_mirror", "global_boss"}) do
  s = fixture(10)
  s._mine_ability = nil
  s[excluded] = true
  Abilities.initialize(s)
  assert(not s._mine_ability)
end
s = fixture(10)
s._mine_ability = nil
s.pve_run.arena_suppress_all = true
Abilities.initialize(s)
assert(not s._mine_ability and not Abilities.for_monster("mine_10", 11) and not Abilities.for_monster("mine_12", 12))
print("PASS Ability selection is confined to the two matching mine monsters")
