-- Actual aura module: start/end boundaries, cached scheduled documents and disable.
local make = dofile("Server/nakama/modules/duel_match3_server_aura.lua")
local now, reads, row, fail = 1000, 0, nil, false
local original_time = os.time
os.time = function(...) if select("#",...)>0 then return original_time(...) end;return now end
local nk = { storage_read=function()
  reads=reads+1;if fail then error("storage offline")end;return row and {row} or {}
end,json_encode=function(v)return v end }
local function fresh(value)
  now,reads,fail=1000,0,false;row=value and {value=value,update_time=1000} or nil
  return make({nk=nk,CFG={SERVER_AURA_CACHE_TTL_SECONDS=30},decode_storage_value=function(r)return r.value end})
end
local count=0
local function test(name,fn)fn();count=count+1;print("PASS "..name)end
test("future start does not apply and cached aura activates exactly at start",function()
 local a=fresh({active=true,started_at_unix=1010,ends_at_unix=1020,xp_bonus_pct=50})
 assert(a.get_active()==nil and reads==1);now=1009;assert(a.get_active()==nil and reads==1)
 now=1010;assert(a.xp_multiplier(a.get_active())==1.5 and reads==1)
end)
test("cached aura expires at exact end second",function()
 local a=fresh({active=true,started_at_unix=990,ends_at_unix=1010})
 assert(a.get_active());now=1009;assert(a.get_active());now=1010;assert(a.get_active()==nil and reads==1)
end)
test("duration is calculated from explicit future start",function()
 local a=fresh({active=true,started_at_unix=1010,duration_hours=1/60})
 assert(a.get_active()==nil);now=1010;assert(a.get_active());now=1069;assert(a.get_active());now=1070;assert(a.get_active()==nil)
end)
test("anchor alias honors future start",function()
 local a=fresh({active=true,anchor_unix=1010,ends_at_unix=1020})
 assert(a.get_active()==nil);now=1010;assert(a.get_active())
end)
test("disable is observed after bounded cache refresh",function()
 local a=fresh({active=true,ends_at_unix=2000});assert(a.get_active())
 row={value={active=false,ends_at_unix=2000}};now=1029;assert(a.get_active());now=1030;assert(a.get_active()==nil)
 now=1031;assert(a.get_active()==nil and reads==2)
end)
test("enabled false and absent aura give no bonuses",function()
 local a=fresh({active=true,enabled=false});assert(a.get_active()==nil)
 a=fresh(nil);assert(a.get_active()==nil);now=1020;assert(a.get_active()==nil and reads==1)
end)
test("invalid inverted interval fails closed",function()
 local a=fresh({active=true,started_at_unix=1020,ends_at_unix=1010});assert(a.get_active()==nil)
end)
test("legacy active aura without explicit start remains compatible",function()
 local a=fresh({active=true,ends_at_unix=1020});assert(a.get_active())
 a=fresh({active=true,duration_hours=1});assert(a.get_active())
 a=fresh({active=true});assert(a.get_active())
end)
test("read failures do not return stale aura or remain negatively cached",function()
 local a=fresh({active=true});assert(a.get_active());now=1030;fail=true;assert(a.get_active()==nil)
 fail=false;assert(a.get_active()and reads==3)
end)
test("public read hides scheduled aura before start and at end",function()
 local a=fresh({active=true,started_at_unix=1010,ends_at_unix=1020,title="scheduled"})
 assert(a.rpc_get({},{}) .active==false);now=1010;assert(a.rpc_get({},{}).active==true)
 now=1020;assert(a.rpc_get({},{}).active==false)
end)
local function slot(id,start,duration,effects)
  local value={id=id,title=id,enabled=true,start_minute=start,duration_minutes=duration}
  for k,v in pairs(effects or{})do value[k]=v end
  return value
end
local function schedule(slots,cycle)
  return {active=false,schedule_enabled=true,schedule_cycle_minutes=cycle or 720,schedule=slots}
end
local function msk(minute,second) return 4*86400+minute*60-3*3600+(second or 0) end
test("six two-hour slots repeat at midnight and noon with exact cached boundaries",function()
  local slots={}
  for i=1,6 do slots[i]=slot("aura-"..i,720+(i-1)*120,120) end
  local a=fresh(schedule(slots))
  now=msk(1439,59)
  local public=a.rpc_get()
  assert(public.active and public.source=="schedule" and public.scheduleId=="aura-6" and public.endsAtUnix==now+1)
  now=now+1
  assert(a.rpc_get().scheduleId=="aura-1" and reads==1)
  for _,hour in ipairs({0,12}) do
    for i=1,6 do
      now=msk((hour+(i-1)*2)*60)
      local aura,ending=a.get_active()
      assert(aura.id=="aura-"..i and ending==now+7200)
    end
  end
end)
test("daily slot wraps across Moscow midnight without applying at its end",function()
  local a=fresh(schedule({slot("night",1380,120),slot("late",60,60)},1440))
  now=msk(59,59)
  assert(a.get_active().id=="night")
  now=now+1;assert(a.get_active().id=="late" and reads==1)
  now=msk(120);assert(a.get_active()==nil)
  now=msk(720);assert(a.get_active()==nil)
end)
test("active manual event has priority only inside its own window",function()
  local doc=schedule({slot("recurring",0,720)})
  doc.active=true;doc.title="manual";doc.started_at_unix=msk(20,10);doc.ends_at_unix=msk(20,20)
  local a=fresh(doc)
  now=msk(20,9);assert(a.rpc_get().scheduleId=="recurring")
  now=msk(20,10);assert(a.rpc_get().source=="manual" and reads==1)
  now=msk(20,20);assert(a.rpc_get().scheduleId=="recurring" and reads==1)
end)
test("disabled slots are excluded from overlaps and global pause refreshes the cache",function()
  local hidden=slot("hidden",0,720);hidden.enabled=false
  local doc=schedule({slot("on",0,720),hidden})
  local a=fresh(doc)
  now=msk(0);assert(a.get_active().id=="on")
  doc.schedule_enabled=false
  now=now+29;assert(a.get_active().id=="on")
  now=now+1;assert(a.get_active()==nil and reads==2)
end)
test("overlapping, malformed and out-of-bound schedules fail closed while retaining manual aura",function()
  local bad={
    schedule({slot("crosses",710,20),slot("overlap",720,30)}),
    schedule({slot("same",0,30),slot("same",40,30)}),
    schedule({slot("excess",0,30,{xp_bonus_pct=51})}),
    schedule({slot("affix",0,30,{pvp_classic_affix="stone_skin"})}),
    schedule({slot("number",0,30,{race_goal_reduction_pct="15"})}),
    schedule({slot("cycle",0,30)},600),
    schedule({slot("sparse",0,30),[3]=slot("last",60,30)}),
  }
  for _,doc in ipairs(bad) do
    local a=fresh(doc)
    now=msk(0);assert(a.get_active()==nil)
    doc.active=true;doc.title="manual"
    a=fresh(doc);now=msk(0);assert(a.rpc_get().title=="manual")
  end
end)
test("a fight keeps its original rules after aura changes, and the resolver accepts a bracket start time",function()
  local a=fresh(schedule({
    slot("mine",0,120,{xp_bonus_pct=25,gold_bonus_pct=15,mine_respawn_wait_pct=25,hp_pct=-10}),
    slot("race",120,120,{race_goal_reduction_pct=15,pvp_classic_affix="frozen"}),
  }))
  now=msk(119,59)
  local mine=a.get_active()
  now=now+1
  local race=a.get_active()
  assert(reads==1 and race.id=="race" and a.get_active(now-1).id=="mine")
  assert(a.apply_to_pve_reward_xp(100,mine)==125 and a.currency_multiplier(mine,"gold")==1.15)
  assert(a.mine_respawn_duration_seconds(600,mine)==450 and a.mine_respawn_duration_seconds(600,race)==600)
  assert(a.classic_affix(mine)==nil and a.classic_affix(race)=="frozen" and a.race_goal(200,race)==170)
  local stats={hp=200,max_hp=200,base_damage=15}
  a.apply_to_pve_player_stats(stats,mine)
  assert(stats.hp==180 and stats.max_hp==180 and stats.base_damage==15)
end)
test("updated presets keep bounded authoritative effects and legacy/manual isolation",function()
  local a=fresh(schedule({
    slot("rift",0,120,{pvp_affix_mode="random"}),
    slot("race",120,120,{race_bomb_turn_bonus=1}),
    slot("mine",240,120,{mine_respawn_wait_pct=75,hp_pct=-25,mine_attack_discount_pct=30}),
  }))
  now=msk(0)
  local choices={overload=true,frozen=true,scree=true,bare_current=true,mana_vampire=true}
  local rift=a.get_active()
  for i=1,100 do assert(choices[a.pick_pvp_affix(rift,i%2==0)]) end
  assert(a.rpc_get().pvpAffixMode=="random")
  now=msk(120);assert(a.race_bomb_bonus(a.get_active()) and a.rpc_get().raceBombTurnBonus)
  now=msk(240)
  local mine=a.get_active()
  local base={{resource="energy",amount=15},{resource="ore",amount=20},{resource="miner_key",amount=1}}
  local costs=a.attack_costs(base,mine)
  assert(costs[1].amount==11 and costs[2].amount==14 and costs[3].amount==1 and base[1].amount==15)
  assert(a.mine_respawn_duration_seconds(600,mine)==150 and a.rpc_get().mineAttackDiscountPct==30)
  local stats={hp=200,max_hp=200}
  a.apply_to_pve_player_stats(stats,mine)
  assert(stats.hp==150 and stats.max_hp==150)
  a=fresh({active=true,source="schedule",pvp_affix_mode="random",race_bomb_turn_bonus=1,mine_attack_discount_pct=30})
  assert(a.get_active().source=="manual" and a.pick_pvp_affix(a.get_active(),true)==nil)
  assert(not a.race_bomb_bonus(a.get_active()) and a.attack_costs(base,a.get_active())==base)
end)
test("Race bomb drain grows on the same fifth and tenth actions as gem mana",function()
  local file=assert(io.open("Server/nakama/modules/duel_match3.lua","r"))
  local source=file:read("*a");file:close()
  local start=assert(source:find("local function race_mana_bonus_for_actor",1,true))
  local finish=assert(source:find("local function race_drain_mana",start,true))
  local env=setmetatable({Runtime={},CFG={},is_pvp_race=function(state)return state.pvp_race end},{__index=_G})
  dofile("Server/nakama/tests/core_combat_rules_fixture.lua")(env)
  local chunk=assert(loadstring(source:sub(start,finish-1)))
  setfenv(chunk,env);chunk()
  local state={pvp_race=true,race_actions={a=3,b=0},race_bomb_turn_bonus=true}
  assert(env.Runtime.race_bomb_mana_drain(state,"a")==2)
  state.race_actions.a=4
  assert(env.Runtime.race_bomb_mana_drain(state,"a")==3 and env.Runtime.race_bomb_mana_drain(state,"b")==2)
  state.race_actions.a=9
  assert(env.Runtime.race_bomb_mana_drain(state,"a")==4)
  state.race_bomb_turn_bonus=false
  assert(env.Runtime.race_bomb_mana_drain(state,"a")==2)
  state.pvp_aura_affix="bare_current"
  assert(env.Runtime.race_bomb_mana_drain(state,"a")==4)
end)
test("existing Race copy updates only the old bomb sentence", function()
  local prefix = "В Спуске цель против человека ниже на 15%. "
  local old = "Бомбочка снимает у соперника 2 маны плюс ещё 1 за каждые 5 ходов игрока."
  local new = "Бонус к мане(каждые 5 ходов) распространяется и на бомбочки."
  local a = fresh(schedule({slot("core-race", 0, 120, {description=prefix..old})}))
  now = msk(0)
  assert(a.rpc_get().description == prefix..new)
  assert(row.value.schedule[1].description == prefix..old)
end)
os.time=original_time
print("Server aura schedule: "..count.." passed")
