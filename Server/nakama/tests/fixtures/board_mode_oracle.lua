-- Resolve the same action through the two production code paths.
local E=dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local nk=package.loaded.nakama

local function copy(value)
  if type(value)~="table" then return value end
  local clone={}
  for key,item in pairs(value) do clone[key]=copy(item) end
  return clone
end

local function compare(a,b,path)
  if type(a)~="table" then assert(a==b,path.." expected "..tostring(a)..", got "..tostring(b));return end
  assert(type(b)=="table",path.." is missing")
  for key,value in pairs(a) do compare(value,b[key],path.."."..key) end
  for key in pairs(b) do assert(a[key]~=nil,path.." extra field "..key) end
end

return function(mode, id, worker, fault)
  local seed=id*367+1
  local select_bot = mode:sub(1,4)=="bot-"
  if select_bot then mode=mode:sub(5) end
  math.random=function(low,high)
    seed=(seed*48271)%2147483647
    local fraction=(seed-1)/2147483646
    if not low then return fraction end
    if not high then high=low;low=1 end
    return low+math.floor(fraction*(high-low+1))
  end
  local state=E.init_state({max_hp=1250,base_damage=97,base_crit=.25},
    {max_hp=1320,base_armor=15,base_damage=87,base_crit=.5})
  local hero,peer="hero",state.bot_user_id
  local h,b=state.stats[hero],state.stats[peer]
  h.hp,h.mana,h.base_heal=540,100,21
  b.hp,b.mana,b.shield_t1=810,100,2
  state.presences={}
  E.Runtime.send_board_sync=function()end
  E.Runtime.arena_mirror_commit=function()end
  E.Runtime.settle_combat_end=function(_,s,outcome)s.test_outcome=outcome end
  E.Runtime.apply_result_rewards=function(s,w,draw)s.test_reward={winner=w,draw=draw} end
  E.Runtime.record_match_finish=function()end
  E.Runtime.emit_game_over=function(_,s,outcome)s.test_outcome=outcome end
  local actor,opponent=hero,peer
  if mode=="boss" then
    state._boss_config={max_turns=30,bot_hidden_rows=id%3}
    -- Both ordinary hero hits and boss casts; the boss must not heal from capsules.
    if id%2==0 then actor,opponent=peer,hero end
  elseif mode=="mine" then
    state.global_boss=nil
    state.mine_turn=true
    state.pve_run.affix=({"monster_rage","energy_block","acid","regeneration","stone_skin","instability","frozen","mana_vampire"})[1+(id-1)%8]
    state.affix_bot_turns=2
    if math.floor((id-1)/8)%2==1 then actor,opponent=peer,hero end
  elseif mode=="tournament" then
    state.global_boss=nil
    state.arena_mirror={round="final",bot_hidden_rows=id%3}
    state.arena_human_like_bot=true
    if id%2==0 then actor,opponent=peer,hero end
  else
    if not select_bot then
      state.mode,state.global_boss,state.bot_user_id="pvp",nil,nil
      state.stats.peer,state.stats[peer]=b,nil
      state.players_sorted={hero,"peer"}
      actor,opponent=hero,"peer"
    else state.global_boss=nil end
    if mode=="pro" then
      state.pvp_pro=true
      h.relic=E.Runtime.Relics.effect(id%2==0 and "capacitor" or "echo",20)
      b.relic=E.Runtime.Relics.effect("bastion",30)
    else
      assert(mode=="descent")
      state.pvp_race,state.race_bomb_turn_bonus=true,true
      state.race_goal_mana,state.race_max_mana,state.race_actions=id%2==0 and 60 or 200,240,{hero=9}
      state.race_first_user_id=actor
      if id%4==1 then state.race_last_turn_user_id=actor;state.race_threshold_user_id=opponent end
      state.pvp_aura_affix=id%2==0 and "mana_vampire" or "bare_current"
    end
  end
  state.spawn_queues={}
  for x=0,5 do
    local q={}
    for j=1,10 do q[j]=math.random(1,5) end
    state.spawn_queues[state.mine_turn and x+1 or x]=q
  end
  if select_bot then
    actor,opponent=peer,hero
    b.hp=({23,65,810})[id%3+1]
    b.mana=({0,22,47,92,55,80})[id%6+1]
    b.race_petard_bank=(id*5)%40
    b.petard_cd=id%2
    b.shield_cd=id%3
    b.fury_active=id%4==0
    state.bot_survival_mode=id%2==0
    state.admin_bot_hidden_rows=id%3
    if id%5==0 then state.bot_kill_plan="petard" end
    if id%4==0 then state.bot_fury_open_mana=80 end
  end
  state.active_user_id=actor
  if not select_bot and mode~="boss" and mode~="descent" and id%11==0 then
    state.stats[opponent].hp=1
  end
  local kind=(id-1)%(mode=="descent" and 4 or 6)+1
  local action={actionType=kind,cx=math.random(0,5),cy=math.random(0,5)}
  if kind==1 then
    local swaps=E.Runtime.enumerate_valid_swaps(state.board)
    action=swaps[math.random(#swaps)]
  end
  local reference,native=copy(state),copy(state)
  local before=seed
  local function play(s)
    if select_bot then
      local chosen,why=E.choose(s,actor,opponent)
      assert(chosen,why or "expected a playable bot field")
      return chosen
    end
    local ok,why,extra,keep,frames=E.resolve(s,action,actor,opponent,true)
    assert(ok,(why or "").." in "..mode.." case "..id)
    if mode~="boss" then E.finish_turn({},s,action,extra,keep,80,E.CFG.TICK_RATE,frames)
    else s._native_boss_finish=nil end -- boss lifecycle checked by the dedicated battle suite
    return {extra=extra,keep=keep,frames=frames}
  end
  local expected=play(reference)
  local after=seed
  seed=before
  native.duel_board_worker="offline-worker"
  local calls=0
  nk.match_signal=function(target,payload)
    assert(target=="offline-worker")
    local reply,next_seed=worker(payload,seed)
    seed=next_seed
    assert(reply.ok)
    calls=calls+1
    if fault=="mana" then reply.actor.mana=reply.actor.mana+1 end
    if fault=="cooldown" then reply.abilityCooldown=99 end
    return reply
  end
  local actual=play(native)
  assert(calls==1,"expected one native decision")
  native.duel_board_worker=nil
  compare(expected,actual,"action")
  assert(after==seed,mode.." case "..id.." consumed a different random stream")
  -- Per-action scratch totals are reset on the next action. Their observable
  -- effects, including rewards, block/crit statistics and drains, are compared.
  for _,s in ipairs({reference,native}) do
    s._action_damage_flat=nil;s._action_ankh_count=nil;s._monster_rage_bombs_action=nil
  end
  compare(reference,native,"state")
  return {kind=kind,frames=actual.frames and #actual.frames or 0,ended=native.ended}
end
