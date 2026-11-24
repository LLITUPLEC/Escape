-- Generate replay inputs and expected state directly from the live Lua resolver.
local E=dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local counters=require("modules.duel_match3_achievements")
local original_damage=counters.note_combat_damage
local damage
counters.note_combat_damage=function(state,actor,opponent,kind,dealt,blocked,crit)
  damage={dealt=dealt,blocked=blocked,crit=crit}
  original_damage(state,actor,opponent,kind,dealt,blocked,crit)
end

local affixes={"","overload","frozen","scree","bare_current","mana_vampire"}
local keys={"GEM_MANA","ABILITY_BASE_DAMAGE","SKULL_DAMAGE","PETARD_DAMAGE","ANKH_HEAL",
  "FURY_CRIT_CHANCE","SHIELD_MAX_STACKS","SHIELD_DURATION_TURNS","SHIELD_ARMOR_PER_STACK","SHIELD_HEAL_PER_STACK"}
local function clone(obj)
  if type(obj)~="table" then return obj end
  local result={}
  for k,v in pairs(obj) do result[k]=clone(v) end
  return result
end
local function stats(st)
  return {hp=st.hp,max_hp=st.max_hp,mana=st.mana,base_damage=st.base_damage,base_crit=st.base_crit,base_armor=st.base_armor,
    shield_t1=st.shield_t1,shield_t2=st.shield_t2,shield_t3=st.shield_t3,fury_active=st.fury_active,fury_bomb_bonus=st.fury_bomb_bonus}
end
local function queue_array(s)
  local out={}
  for x=0,5 do out[#out+1]=clone(s.spawn_queues[x]) end
  return out
end
return function(id)
  local seed=id*173
  math.random=function(low,high)
    seed=(seed*48271)%2147483647
    local v=(seed-1)/2147483646
    if not low then return v end
    if not high then high=low;low=1 end
    return low+math.floor(v*(high-low+1))
  end
  local s={mode="pvp",stats={hero=E.new_stats(),peer=E.new_stats()},board=E.new_board(),spawn_queues={},
    pvp_aura_affix=affixes[(math.floor((id-1)/7)%#affixes)+1],combat_rules={}}
  for _,k in ipairs(keys) do s.combat_rules[k]=clone(E.CFG[k]) end
  if id%4==0 then
    s.combat_rules.GEM_MANA={0,9,1}
    s.combat_rules.SHIELD_MAX_STACKS=1
    s.combat_rules.ABILITY_BASE_DAMAGE=0
    s.combat_rules.FURY_CRIT_CHANCE=.53
    s.combat_rules.SKULL_DAMAGE=id%13
  end
  local a,b=s.stats.hero,s.stats.peer
  a.hp=math.random(1,150);a.mana=math.random(0,100)
  b.hp=math.random(1,150);b.mana=math.random(0,100)
  a.shield_t1=id%3;b.shield_t1=id%2
  a.shield_t2=id%2;b.shield_t2=id%3
  a.combat_rules=s.combat_rules;b.combat_rules=s.combat_rules
  if id%3==0 then a.base_damage=100;a.base_crit=.2 end
  if id%5==0 then a.fury_active=true;a.fury_bomb_bonus=id%15 end
  for x=0,5 do
    s.spawn_queues[x]={}
    for i=1,10 do s.spawn_queues[x][i]=math.random(1,5) end
  end
  E.ensure_board(s)
  local kind=(id-1)%7+1
  local action={actionType=kind,cx=math.random(0,5),cy=math.random(0,5)}
  if kind==1 then
    local swaps=E.Runtime.enumerate_valid_swaps(s.board)
    action=swaps[math.random(#swaps)]
  elseif kind==7 then
    action={actionType=1,fromX=0,fromY=0,toX=0,toY=1}
  end
  -- A clipped square at upper left leaves a Latin-pattern board with no legal
  -- swap. A square one column over can bring down two complete rows at once.
  -- Both cases pass through the unmodified gravity and safety-shuffle logic.
  local special=id%250
  if special==248 or special==249 then
    local double_six=special==249
    action={actionType=3,cx=double_six and 2 or 0,cy=0}
    local desired={}
    for y=0,7 do for x=0,5 do
      local tile=(x+y)%5+1
      if double_six and y==2 then tile=4 end
      if double_six and y==3 then tile=5 end
      desired[y*6+x+1]=tile
    end end
    s.board=clone(desired)
    local left,right=double_six and 1 or 0,double_six and 3 or 1
    for x=left,right do
      for y=0,1 do
        s.spawn_queues[x][y+1]=desired[y*6+x+1]
        s.board[y*6+x+1]=desired[(y+2)*6+x+1]
        s.board[(y+2)*6+x+1]=(x+y)%3+1
      end
    end
  end
  local input={board=clone(s.board),queues=queue_array(s),action=action,actor=stats(a),opponent=stats(b),
    affix=s.pvp_aura_affix,rules=clone(s.combat_rules)}
  local before=seed
  damage=nil
  local ok,why,extra,keep,frames=E.resolve(s,action,"hero","peer")
  local expected={ok=ok,reason=why,extra=extra,keep=keep,frames=frames}
  if ok then
    local ach=(s._ach_counters or {}).hero or {}
    expected.board=s.board;expected.queues=queue_array(s);expected.actor=stats(a)
    expected.opponent={hp=b.hp,mana=b.mana};expected.crit=s.last_crit
    expected.lines5=ach[counters.stat_key_line5()] or 0
    expected.lines6=ach[counters.stat_key_line6()] or 0
    expected.streakEligible=not keep;expected.shuffled=s._sync_popup~=nil;expected.damage=damage
    if special==248 then assert(expected.shuffled,"fixture should trigger safety shuffle") end
    if special==249 then assert(expected.lines6>=2 and expected.lines5>=2,"fixture should create two lines of six") end
  end
  return {input=input,before=before,after=seed,expected=expected}
end
