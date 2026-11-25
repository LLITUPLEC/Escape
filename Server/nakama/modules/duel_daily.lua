-- Server-owned Moscow-day rewards. No client counter, clock, item or user ID
-- is accepted. Receipt, wallet and full-inventory pending loot commit together.
local nk = require("nakama")
local function load(nested, root) local ok, m = pcall(require, nested); if ok then return m end return require(root) end
local CFG = load("modules.duel_match3_config", "duel_match3_config")
local Inventory = load("modules.duel_match3_inventory", "duel_match3_inventory")
local ResourceMedals = load("modules.duel_resource_medals", "duel_resource_medals")
local Gameplay = load("modules.duel_server_settings_gameplay", "duel_server_settings_gameplay")
local M = { COLLECTION = "duel_daily", KEY = "v1" }
local deps = {}
function M.configure(d) deps = assert(d) end
function M.day(now) return math.floor(((now or os.time()) + 10800) / 86400) end
local function count(n) return math.max(0, math.floor(tonumber(n) or 0)) end
local function reward(gold, ore, matter, id, amount)
  return {gold=gold or 0, ore=ore or 0, matter=matter or 0,
    items=id and {{def_id=id,amount=amount or 1}} or nil}
end
local function completion_reward(matter, rules)
  return reward(0,0,matter,"scroll_pve_bounty",Gameplay.number(rules,"daily.complete.scroll_pve_bounty",1))
end
local LOGIN = {
  reward(150,100), reward(0,0,0,"ingot_green",3), reward(0,0,2),
  reward(0,0,0,"elixir_assault",1), reward(300,200),
  {gold=0,ore=0,matter=0,items={{def_id="ingot_blue",amount=3},{def_id="elixir_stone",amount=1}}},
  {gold=0,ore=0,matter=0,items={{def_id="scroll_pve_bounty",amount=1},{def_id="ingot_purple",amount=3},{def_id="elixir_gambit",amount=1},{def_id="global_boss_teleport",amount=1}}},
}
local REWARD_MINES = {
  { id="easy", ingot="ingot_green" },
  { id="medium", ingot="ingot_blue" },
  { id="hard", ingot="ingot_purple" },
}
local LEGACY_QUEST_REWARDS = {
  mine=reward(100,75),
  abilities=reward(75,50),
  pvp=reward(75,0,0,"ingot_green",2),
}
local function login_reward(day,depth,rules)
  local base=LOGIN[day]
  local prefix="daily.login."..day.."."
  local percent=100+depth*Gameplay.number(rules,"daily.login.bonus_percent_per_depth",10)
  local function quantity(id,default)
    local amount=Gameplay.number(rules,prefix..id,default)
    if id=="global_boss_teleport" then return amount end
    return math.floor(amount*percent/100)
  end
  local row=reward(quantity("gold",base.gold),quantity("ore",base.ore),quantity("matter",base.matter))
  for _,item in ipairs(base.items or {}) do
    local amount=quantity(item.def_id,item.amount)
    if amount>0 then
      row.items=row.items or {}
      row.items[#row.items+1]={def_id=item.def_id,amount=amount}
    end
  end
  return row
end
local function reward_progress(progress,rules)
  local mine = type(progress.mine)=="table" and progress.mine or {}
  local unlocked = type(mine.unlocked)=="table" and mine.unlocked or {}
  for index=#REWARD_MINES,1,-1 do
    local tier=REWARD_MINES[index]
    local first_floor=tier.id=="easy" and 1 or 0
    local floor=CFG.clamp_int(unlocked[tier.id],first_floor,CFG.PVE_MAX_LEVEL)
    if floor>0 then
      local completed_tiers=index-1
      return {
        difficulty=tier.id, floor=floor, ingot=tier.ingot,
        depth=completed_tiers*CFG.PVE_MAX_LEVEL+floor-1,
        ingot_amount=Gameplay.number(rules,"daily.pvp.ingot_base",2)+
          completed_tiers*Gameplay.number(rules,"daily.pvp.ingot_per_difficulty",1)+
          math.floor((floor-1)/Gameplay.number(rules,"daily.pvp.ingot_floor_step",4)),
      }
    end
  end
end
local function quests(day, progression,rules)
  local function rule(id,field,default) return Gameplay.number(rules,"daily."..id.."."..field,default) end
  local depth=progression.depth
  local mine_target=rule("mine","target_base",3)+day%rule("mine","target_variants",3)
  local battle_target=rule("pvp","target",2)
  return {
    {id="mine",label="Победить монстров в шахте",counter="mine_wins",target=mine_target,
      reward=reward(rule("mine","gold_base",100)+rule("mine","gold_per_depth",15)*depth,
        rule("mine","ore_base",75)+rule("mine","ore_per_depth",12)*depth)},
    {id="abilities",label="Применить способности в завершённых боях",counter="ability_uses",target=rule("abilities","target_base",4)+day%rule("abilities","target_variants",3),
      reward=reward(rule("abilities","gold_base",75)+rule("abilities","gold_per_depth",12)*depth,
        rule("abilities","ore_base",50)+rule("abilities","ore_per_depth",10)*depth)},
    {id="pvp",label="Завершить бои PvP или победить монстров в шахте",counter="pvp_played",target=battle_target,pve_target=mine_target+battle_target,
      reward=reward(rule("pvp","gold_base",75)+rule("pvp","gold_per_depth",15)*depth,0,0,progression.ingot,progression.ingot_amount)},
  }
end
local function quest_progress(quest, daily)
  local primary=count(daily[quest.counter])
  local pve=quest.pve_target and count(daily.mine_wins)
  return primary, pve, primary>=quest.target or pve~=nil and pve>=quest.pve_target
end
local function row(uid)
  local rows = nk.storage_read({{collection=M.COLLECTION,key=M.KEY,user_id=uid}})
  assert(type(rows)=="table", "daily_storage_unavailable")
  local r = rows[1]
  if r then assert(type(r.value)=="table" and r.value.schema==1, "daily_invalid_record") end
  return r and r.value or {schema=1,total_claimed=0,last_login_day=-1,quest_day=-1,quest_claimed={}}, r and r.version or "*"
end
local function stats(uid)
  local rows = nk.storage_read({{collection=CFG.STATS_COLLECTION,key=CFG.STATS_KEY,user_id=uid}})
  assert(type(rows)=="table", "daily_stats_unavailable")
  local v = rows[1] and rows[1].value or {}
  if type(v)=="string" then v=nk.json_decode(v) end
  assert(type(v)=="table", "daily_invalid_stats")
  return v
end
local function snapshot(value, summary, day, now, progression,rules,completion_prize)
  local progress = type(summary.daily)=="table" and summary.daily.day==day and summary.daily or {}
  local claimed = value.quest_day==day and value.quest_claimed or {}
  local awarded = type(value.quest_rewards)=="table" and value.quest_rewards or {}
  local all = true
  local rows = quests(day,progression,rules)
  for _, q in ipairs(rows) do
    local primary, pve, reached=quest_progress(q,progress)
    if q.pve_target then q.pvp_progress=primary; q.pve_progress=pve end
    q.progress=reached and math.max(primary,q.target) or primary
    q.claimed=claimed[q.id]==true
    q.ready=reached and not q.claimed; q.counter=nil
    if q.claimed then q.reward=awarded[q.id] or LEGACY_QUEST_REWARDS[q.id] end
    all=all and q.claimed
  end
  local total=count(value.total_claimed)
  local completed=total%#LOGIN
  local claimed_today=value.last_login_day==day
  -- The final stop remains visible on its claim day. The next day previews a fresh cycle.
  if claimed_today and completed==0 and total>0 then completed=#LOGIN end
  local login_awards=value.login_cycle_rewards or {}
  local stops={}
  for stop=1,#LOGIN do
    if stop<=completed then
      -- Older cycles had base rewards and no per-stop receipt.
      stops[stop]=login_awards[tostring(stop)] or login_reward(stop,0,rules)
    else
      stops[stop]=login_reward(stop,progression.depth,rules)
    end
  end
  local completion_claimed=value.completion_day==day
  if completion_claimed then
    -- Earlier claims had no matter and did not keep a separate completion reward.
    completion_prize=value.completion_reward or completion_reward(0,rules)
  end
  return {ok=true,day=day,now=now,reset_at=(day+1)*86400-10800,
    login={next_day=total%#LOGIN+1,total_claimed=total,
      can_claim=day>(tonumber(value.last_login_day) or -1),claimed_today=claimed_today,rewards=stops},
    quests=rows,reward_difficulty=progression.difficulty,reward_floor=progression.floor,
    completion_reward=completion_prize,
    completion_ready=all and not completion_claimed,completion_claimed=completion_claimed}
end
local function parse(payload, claim)
  local p = payload
  if p==nil or p=="" then p={} end
  if type(p)=="string" then
    if #p>512 then return nil end
    local ok, decoded=pcall(nk.json_decode,p); if not ok then return nil end; p=decoded
  end
  if type(p)~="table" then return nil end
  local allowed=claim and {kind=true,day=true,quest_id=true,session_epoch=true} or {}
  for k in pairs(p) do if not allowed[k] then return nil end end
  return p
end
local function grant(uid, value, version, prize, day, now, progress, pv)
  progress.gold=count(progress.gold)+prize.gold
  progress.ore=count(progress.ore)+prize.ore
  progress.matter=count(progress.matter)+prize.matter
  ResourceMedals.earned(progress, prize.gold, prize.ore, prize.matter)
  local receipt={day=day,gold=prize.gold,ore=prize.ore,matter=prize.matter,delivered_items={},pending_items={}}
  local writes={}
  if prize.items then
    local sheet=deps.read_sheet(uid); local defs=deps.get_defs()
    for _, item in ipairs(prize.items) do
      assert(type(defs[item.def_id])=="table", "daily_missing_item:"..item.def_id)
      local r=Inventory.add_or_queue(sheet,item.def_id,item.amount,defs)
      assert(r.delivered+r.pending==item.amount,"daily_inventory_mismatch")
      if r.delivered>0 then receipt.delivered_items[#receipt.delivered_items+1]={def_id=item.def_id,amount=r.delivered} end
      if r.pending>0 then receipt.pending_items[#receipt.pending_items+1]={def_id=item.def_id,amount=r.pending} end
    end
    Inventory.sync_resource_counters(sheet,progress,defs)
    writes[#writes+1]=deps.build_sheet_write(uid,sheet)
  end
  writes[#writes+1]=deps.build_progress_write(uid,progress,pv)
  -- Empty Lua tables encode as objects on Nakama; omit empty optional arrays
  -- so Unity's typed JSON parser receives arrays only when entries exist.
  if #receipt.delivered_items==0 then receipt.delivered_items=nil end
  if #receipt.pending_items==0 then receipt.pending_items=nil end
  value.updated_at=now; value.last_receipt=receipt
  writes[#writes+1]={collection=M.COLLECTION,key=M.KEY,user_id=uid,value=value,version=version,permission_read=0,permission_write=0}
  nk.storage_write(writes)
  return receipt
end
local function handle(ctx,payload,claim)
  local uid=ctx and ctx.user_id
  if type(uid)~="string" or uid=="" then return nk.json_encode({ok=false,err="unauthorized"}) end
  local ok,result=pcall(function()
    local p=parse(payload,claim); if not p then return {ok=false,err="bad_payload"} end
    if claim and deps.guard_epoch then
      local allowed,err=deps.guard_epoch(uid,payload)
      if not allowed then return {ok=false,err=err or "session_stale"} end
    end
    local now=os.time(); local today=M.day(now); local rules=Gameplay.snapshot()
    if claim and (type(p.day)~="number" or p.day~=today) then return {ok=false,err="day_changed"} end
    if claim and p.kind~="login" and p.kind~="quest" and p.kind~="completion" then return {ok=false,err="bad_kind"} end
    if claim and (p.kind=="quest" and type(p.quest_id)~="string" or p.kind~="quest" and p.quest_id~=nil) then return {ok=false,err="bad_payload"} end
    for attempt=1,5 do
      local value,version=row(uid); local summary=stats(uid)
      local progress,pv=deps.read_progress(uid)
      assert(type(progress)=="table", "daily_invalid_progress")
      local progression=reward_progress(progress,rules)
      local level=CFG.clamp_int(progress.level,1,CFG.PVE_MAX_LEVEL)
      local completion_prize=completion_reward(3+level,rules)
      if not claim then return snapshot(value,summary,today,now,progression,rules,completion_prize) end
      if today<(tonumber(value.quest_day) or -1) or today<(tonumber(value.last_login_day) or -1) then return {ok=false,err="clock_regression"} end
      local prize
      if p.kind=="login" then
        if value.last_login_day==today then local r=snapshot(value,summary,today,now,progression,rules,completion_prize);r.already_claimed=true;return r end
        local stop=count(value.total_claimed)%#LOGIN+1
        prize=login_reward(stop,progression.depth,rules)
        if stop==1 or not value.login_cycle_rewards then value.login_cycle_rewards={} end
        value.login_cycle_rewards[tostring(stop)]=prize
        value.total_claimed=count(value.total_claimed)+1; value.last_login_day=today
      else
        if value.quest_day~=today then
          value.quest_day=today
          value.quest_claimed={}
          value.quest_rewards={}
        end
        if p.kind=="quest" then
          local selected
          for _,q in ipairs(quests(today,progression,rules)) do if q.id==p.quest_id then selected=q end end
          if not selected then return {ok=false,err="unknown_quest"} end
          if value.quest_claimed[p.quest_id]==true then local r=snapshot(value,summary,today,now,progression,rules,completion_prize);r.already_claimed=true;return r end
          local daily=type(summary.daily)=="table" and summary.daily.day==today and summary.daily or {}
          local _, _, reached=quest_progress(selected,daily)
          if not reached then return {ok=false,err="quest_incomplete"} end
          prize=selected.reward
          value.quest_claimed[p.quest_id]=true
          value.quest_rewards=value.quest_rewards or {}
          value.quest_rewards[p.quest_id]=prize
        else
          if value.completion_day==today then local r=snapshot(value,summary,today,now,progression,rules,completion_prize);r.already_claimed=true;return r end
          for _,q in ipairs(quests(today,progression,rules)) do if not value.quest_claimed[q.id] then return {ok=false,err="quests_unclaimed"} end end
          prize=completion_prize
          value.completion_day=today
          value.completion_reward=prize
        end
      end
      local committed,response=pcall(grant,uid,value,version,prize,today,now,progress,pv)
      if committed then
        local result=snapshot(value,summary,today,now,progression,rules,completion_prize)
        result.receipt=response
        return result
      end
      if not tostring(response):find("version",1,true) or attempt==5 then error(response) end
    end
  end)
  if not ok then nk.logger_error("duel_daily: "..tostring(result));result={ok=false,err="daily_unavailable"} end
  return nk.json_encode(result)
end
function M.rpc_get(ctx,payload) return handle(ctx,payload,false) end
function M.rpc_claim(ctx,payload) return handle(ctx,payload,true) end
return M
