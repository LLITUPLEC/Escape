-- Full Go/Lua parity uses the offline rules binary. These cases exercise actual
-- routing when that binary is absent, outdated or returns an invalid reply.
local E = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local nk = package.loaded.nakama
local function copy(v)
  if type(v) ~= "table" then return v end
  local r = {}
  for k,x in pairs(v) do r[k] = copy(x) end
  return r
end
local function equal(a,b,path)
  if type(a) ~= "table" then assert(a == b, path); return end
  assert(type(b) == "table", path)
  for k,v in pairs(a) do equal(v,b[k],path .. "." .. k) end
  for k in pairs(b) do assert(a[k] ~= nil, path .. "." .. k) end
end
local modes = {"classic","pro","descent","friendly","arena","arena_bot","mine","boss","practice"}
for _,mode in ipairs(modes) do
  local state = E.init_state({max_hp=300},{max_hp=400})
  local actor, opponent = "hero",state.bot_user_id
  state.stats[actor].mana = 100
  state.race_goal_mana,state.race_max_mana = 200,240
  state._boss_config={max_turns=30}
  if mode ~= "boss" and mode ~= "practice" then state.global_boss=nil end
  if mode == "practice" then state.global_boss.practice=true end
  if mode == "arena" or mode == "arena_bot" then state.arena_mirror={} end
  state.pvp_pro = mode == "pro"
  state.pvp_race = mode == "friendly" or mode == "descent"
  state.friendly_match = mode == "friendly"
  state.mine_turn = mode == "mine"
  if not state.global_boss and not state.mine_turn and mode ~= "arena_bot" then state.mode="pvp" end
  if mode == "classic" then state.classic_go_worker="go"
  elseif state.mine_turn then
    state.owner_user_id="00000001-0000-4000-8000-000000000001"
    nk.localcache_get=function(key) return key=="escape:qa:all-realtime-go" or "go" end
  else state.duel_board_worker="go" end
  -- A rejected new action must preserve effects of the previous action.
  state.last_crit,state._action_damage_flat,state._sync_popup=true,37,"previous"
  local before = copy(state)
  for _,failure in ipairs({"offline","old","partial","cooldown"}) do
    local sent = 0
    nk.match_signal=function(target,req)
      sent=sent+1
      assert(target=="go" and req.combat.chargeAbility and req.action.actionType==4)
      assert(req.combat.race==state.pvp_race and req.combat.globalBoss==(state.global_boss~=nil))
      if failure=="offline" then error("temporarily unavailable") end
      if failure=="old" then return {ok=false,reason="invalid_swap"} end
      if failure=="partial" then return {ok=true,combatVersion=1,board={},frames={}} end
      return {ok=false,combatVersion=1,reason="petard_on_cooldown"}
    end
    local ok,why=E.resolve(state,{actionType=4},actor,opponent,true)
    assert(sent==1 and not ok and why==(failure=="cooldown" and "petard_on_cooldown" or "combat_unavailable"),mode)
    equal(state,before,mode)
  end
  print("PASS "..mode.." preserves the accepted state on native transport, schema and ability rejections")
end

local s = E.init_state({max_hp=100},{max_hp=200})
s.duel_board_worker="go"
s.bot_kill_plan="petard"
local actor,opponent = s.bot_user_id,s.owner_user_id
nk.match_signal=function(target,req)
  assert(target=="go" and req.bot.killPlan=="petard" and req.queues==nil and req.action==nil)
  return {ok=true,combatVersion=1,bot={survival=true,killPlan="",action={actionType=5}}}
end
local action,why=E.choose(s,actor,opponent)
assert(action.actionType==5 and not why and s.bot_survival_mode and s.bot_kill_plan==nil)
nk.match_signal=function() error("unavailable") end
action,why=E.choose(s,actor,opponent)
assert(not action and why=="combat_unavailable" and s.bot_survival_mode)
nk.match_signal=function() return {ok=true,combatVersion=1,bot={survival=false,killPlan=""}} end
action,why=E.choose(s,actor,opponent)
assert(not action and not why and not s.bot_survival_mode)
print("PASS a missing chooser response retries; a valid empty choice passes without disclosing hidden queues")
