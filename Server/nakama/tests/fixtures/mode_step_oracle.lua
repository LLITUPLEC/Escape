-- Exercise the real Lua adapters and paid/practice boss state machine across
-- the JSON Go rules boundary. Supply the same pipe worker as board_mode_oracle.
local E = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local nk, mode = package.loaded.nakama, E.Runtime.ModeStep
local battle = require("modules.duel_global_boss_battle")
local function clone(v)
  if type(v) ~= "table" then return v end
  local out = {}
  for key,item in pairs(v) do out[key]=clone(item) end
  return out
end

return function(worker)
  local seed, offline, calls = 3049, false, 0
  nk.match_signal = function(id, request)
    assert(id == "mode-worker")
    if offline then error("worker unavailable") end
    local result, after = worker(request,seed)
    seed,calls = after,calls+1
    result.engine = "go" -- added by MatchSignal after classic.Resolve
    return result
  end
  local function state()
    local s=E.init_state({max_hp=1001, base_armor=137, mana=100},
      {max_hp=550000,base_damage=51,base_crit=0.05,mana=100})
    s.duel_board_worker = "mode-worker"
    for y=0,7 do
      for x=0,5 do s.board[y*6+x+1]=(x+2*y)%5+1 end
    end
    for x=0,5 do
      local q={}
      for i=1,10 do q[i]=(x+i)%5+1 end
      s.spawn_queues[x]=q
    end
    return s
  end

  local mine = state()
  mine.global_boss=nil
  mine.active_user_id=mine.bot_user_id
  mine.round_number=1
  for _,floor in ipairs({10,11}) do
    mine.bot_id,mine.pve_run.floor="mine_"..floor,floor
    E.Runtime.MineAbilities.initialize(mine)
    local bot,hero=mine.stats[mine.bot_user_id],mine.stats.hero
    if floor==10 then
      bot.mana=9
      assert(not mode.prepare_mine(mine) and mine._mine_ability.checked_round==1)
      bot.mana=10
      assert(not mode.prepare_mine(mine) and bot.mana==10)
      E.Runtime.MineAbilities.start_extra_turn(mine,mine.bot_user_id)
      offline=true
      local _,err=mode.prepare_mine(mine)
      assert(err=="combat_unavailable" and not mine._mine_ability.checked_round and bot.mana==10)
      offline=false
      local popup=mode.prepare_mine(mine)
      assert(popup and mode.prepare_mine(mine)==popup and bot.base_damage==57 and bot.mana==0)
    else
      for i=1,10 do
        mine.round_number=i
        assert(mode.prepare_mine(mine) and hero.base_armor==math.floor(137*(10-i)/10+0.5))
      end
      mine.round_number=11
      assert(not mode.prepare_mine(mine) and mine._mine_ability.casts==10)
    end
  end

  local race=state()
  race.global_boss=nil
  race.pvp_race=true
  race.race_goal_mana=200
  race.race_threshold_user_id,race.race_last_turn_user_id=race.bot_user_id,"hero"
  race.stats.hero.mana,race.stats[race.bot_user_id].mana=199,150
  assert(mode.turn_pass(race,"hero",race.bot_user_id,true).raceDecision=="opponent")
  race.stats.hero.mana,race.stats[race.bot_user_id].mana=200,200
  assert(mode.turn_pass(race,"hero",race.bot_user_id,true).raceDecision=="draw")
  race.stats.hero.mana=201
  assert(mode.turn_pass(race,"hero",race.bot_user_id,true).raceDecision=="actor")

  for _,practice in ipairs({false,true}) do
    local event={id="local",hp=550000,max_hp=550000,ends_at=os.time()+3600,config={think_seconds=1,max_turns=1}}
    local commits, fail, ordinary= {},false,0
    local api={get_event=function() return event end, get_player=function() return {} end}
    api.practice_api=function() assert(practice);return api end
    api.commit=function(_,_,seq,damage,snapshot,player,reason)
      commits[#commits+1]={seq=seq,hp=snapshot.stats.hero.hp,player=player,reason=reason,damage=damage}
      if fail then return nil,"storage_unavailable" end
      return {event=event, attempt={sequence=seq,snapshot=clone(snapshot),
        status=reason and "finished" or "bound",end_reason=reason}}
    end
    battle.configure({CFG=E.CFG, native_steps=mode, api=api,
      choose=function() ordinary=ordinary+1;return {actionType=2,cx=1,cy=1} end,
      validate=E.validate,resolve=E.resolve, now_ms=function() return 1000 end,
      filter_messages=function(_,m) return m end, stale=function() return false end,parse=function(v) return v end,
      reject=function(_,_,why) error(why) end, emit=function(_,s) s._terminal_delivered=true end,
      broadcast=function() end})
    local s=state()
    s.active_user_id,s.presences=s.bot_user_id,{hero={user_id="hero"}}
    s.global_boss.event_id,s.global_boss.attempt_id,s.global_boss.practice="local","attempt",practice
    s.stats.hero.relic={kind="bastion",power=25}
    s.stats[s.bot_user_id].shield_t1=3
    s.stats.hero.shield_cd=2
    s._boss_config,s._boss_sequence,s.bot_turn_ready_tick,s.turn_deadline_unix_ms=event.config,0,1,100000
    offline=true
    battle.loop({},s,1,{})
    assert(#commits==0 and s.global_boss.boss_own_turn==0)
    offline=false
    battle.loop({},s,s.bot_turn_ready_tick,{})
    assert(#commits==1 and commits[1].seq==1 and s.global_boss.adaptation_triggered and
      s.stats[s.bot_user_id].base_damage==51.51 and ordinary==0)
    fail=true
    battle.loop({},s,s.bot_turn_ready_tick,{})
    assert(s._boss_pending and commits[2].hp==850 and s.global_boss.scream_damage==151)
    fail=false
    battle.loop({},s,s._boss_next_retry,{})
    assert(s._boss_sequence==2 and commits[3].seq==2 and s.stats.hero.hp==850 and ordinary==0)
    battle.loop({},s,s.bot_turn_ready_tick,{})
    assert(s._boss_sequence==3 and ordinary==1 and not s.global_boss.boss_turn_prepared)
    if s.active_user_id~=s.owner_user_id then
      -- An earned extra turn is legal for the seeded cross. Finish the
      -- segment with a timeout and verify the ordinary switch in either case.
      s.turn_deadline_paused=false;s.turn_deadline_unix_ms=1
      battle.loop({},s,s.bot_turn_ready_tick+1,{})
    end
    assert(s.active_user_id=="hero" and s.stats.hero.shield_cd==1 and s.stats[s.bot_user_id].shield_t1==2)
    s.turn_deadline_paused=false;s.turn_deadline_unix_ms=1
    battle.loop({},s,100,{})
    assert(s.ended and commits[#commits].reason=="turn_limit" and s.global_boss.player_turns==1)
  end
  return calls
end
