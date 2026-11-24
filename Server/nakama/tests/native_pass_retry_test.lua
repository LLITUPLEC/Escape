-- Exercise the real room loop and bridge. Only the worker, clock and client
-- broadcast are substituted so a lost or incomplete reply can be repeated.
local E = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local R = {ModeStep=E.Runtime.ModeStep, NativeTurn=E.Runtime.NativeTurn, Rounds=E.Runtime.Rounds}
local nk = package.loaded.nakama
local f = assert(io.open("Server/nakama/modules/duel_match3.lua"))
local src = f:read("*a")
f:close()
local signals, choices, syncs, cleared = 0, 0, 0, {}
local choice, pass_reply
local env = setmetatable({Runtime=R, CFG=E.CFG, nk=nk,
  Ach={clear_five_plus_streak=function(_,uid) cleared[#cleared+1] = uid end},
  broadcast_sync=function() syncs = syncs+1 end,
  other_player_id=function(_,uid) return uid=="hero" and "bot" or "hero" end,
  choose_bot_action=function(s)
    choices = choices+1
    s.bot_kill_plan = "after"
    return choice
  end,
  resolve_action=function() return false,"invalid_swap" end}, {__index=_G})
local function span(first, after)
  local p = assert(src:find(first,1,true))
  return src:sub(p,assert(src:find(after,p,true))-1)
end
local chunk = assert(loadstring(span("function Runtime.native_pass(", "--- Race") ..
  span("local function match_loop(", "local function match_terminate(") .. "\nreturn match_loop"))
setfenv(chunk,env)
local loop = chunk()
nk.match_signal = function(_,request)
  signals = signals+1
  if pass_reply then return {engine="go",ok=true,modeStep={pass=pass_reply(request.modeStep.pass)}} end
  error("test worker unavailable")
end
local function room(active)
  local actor,bot = E.new_stats(),E.new_stats()
  actor.fury_active,bot.fury_active = true,true
  actor.shield_t1,bot.shield_t1,actor.cross_cd,bot.cross_cd = 3,2,4,3
  return {started=true, arena_mirror={}, mode="pve", active_user_id=active, owner_user_id="hero", bot_user_id="bot",
    turn_deadline_tick=active=="hero" and 100 or 200, turn_deadline_paused=false, stats={hero=actor,bot=bot},
    duel_board_worker="local", bot_turn_pending=active=="bot", bot_kill_plan="before"}
end
local first = {shields={2,0,0},cooldowns={2,0,0,0,0}}
local mirror = {shields={1,0,0},cooldowns={3,0,0,0,0}}
local s = room("hero")
loop({}, {}, 100,s,{})
assert(signals==1 and not s.missed_turns and not s.turn_deadline_paused and syncs==0 and #cleared==0)
pass_reply = function() return {next="switch",misses=1,clearStreak=true,switch=first,mirror={}} end
loop({}, {}, 101,s,{})
assert(signals==2 and not s.missed_turns and s.stats.hero.shield_t1==3 and s.stats.bot.cross_cd==3)
pass_reply = function(p)
  assert(p.timeout and p.tournament and p.nextIsPveBot and not p.actorIsPveBot and p.priorMisses==0)
  return {next="switch",misses=1,clearStreak=true,switch=first,mirror=mirror}
end
loop({}, {}, 102,s,{})
assert(syncs==1 and choices==0 and s.missed_turns.hero==1 and #cleared==2 and s.active_user_id=="hero"
  and s.turn_deadline_paused and not s.bot_turn_pending and not s.stats.hero.fury_active and not s.stats.bot.fury_active
  and s.stats.hero.cross_cd==3 and s.stats.bot.cross_cd==2 and s.stats.hero.shield_t1==2 and s.stats.bot.shield_t1==1)
print("PASS lost and partial timeout replies preserve both sides until one complete mirrored pass")

for _,has_candidate in ipairs({false,true}) do
  local prior_choices,prior_syncs,prior_signals = choices,syncs,signals
  choice = has_candidate and {actionType=1} or nil
  pass_reply = nil
  s = room("bot")
  loop({}, {}, 20,s,{})
  assert(choices==prior_choices+1 and syncs==prior_syncs and s.active_user_id=="bot" and s.bot_kill_plan=="before"
    and s.stats.bot.shield_t1==2 and s.stats.hero.cross_cd==4 and s._pending_bot_pass)
  pass_reply = function(p)
    assert(not p.timeout and p.actorIsPveBot and not p.nextIsPveBot)
    return {next="switch",clearStreak=false,switch=mirror}
  end
  loop({}, {}, 21,s,{})
  assert(signals==prior_signals+1)
  loop({}, {}, 26,s,{})
  assert(choices==prior_choices+1 and signals==prior_signals+2 and syncs==prior_syncs+1 and s.active_user_id=="hero"
    and s.bot_kill_plan=="after" and not s._pending_bot_pass and not s.missed_turns and s.stats.bot.shield_t1==1
    and s.stats.hero.cross_cd==3)
end
print("PASS lost pass replies after an empty or rejected bot choice retry without rerolling or charging a move")
