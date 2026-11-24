-- Account-scoped onboarding. Starter transitions join the actual reward and crafting writes.
local nk = require("nakama")
local function load(nested, root) local ok,m=pcall(require,nested);if ok then return m end;return require(root) end
local CFG=load("modules.duel_match3_config","duel_match3_config")
local Inventory=load("modules.duel_match3_inventory","duel_match3_inventory")
local Gameplay=load("modules.duel_server_settings_gameplay","duel_server_settings_gameplay")
local M={COLLECTION="duel_player_guidance",KEY="v1"}
M.STARTER_RECIPE="recipe_drop_t1_green_Helmet"
M.STARTER_ITEM="eq_t1_normal_helmet"
M.STARTER_PROMOTED_ITEM="eq_t2_normal_helmet"
M.STARTER_TIER3_ITEM="eq_t3_normal_helmet"
M.STARTER_CRAFT_SECONDS=30
local starter_helmets={M.STARTER_ITEM,M.STARTER_PROMOTED_ITEM,M.STARTER_TIER3_ITEM}
local deps={}
function M.configure(d) deps=assert(d) end
local function value(row)
  if not row then return {} end
  local v=row.value;if type(v)=="string" then v=nk.json_decode(v) end
  assert(type(v)=="table","guidance_invalid_source");return v
end
local function read(uid)
  local rows=nk.storage_read({{collection=M.COLLECTION,key=M.KEY,user_id=uid}})
  assert(type(rows)=="table","guidance_storage_unavailable")
  local row=rows[1]
  if row then
    local v=value(row)
    assert(v.schema==1 and (v.tutorial=="pending" or v.tutorial=="completed" or v.tutorial=="skipped"),"guidance_invalid_record")
    row.value=v
  end
  return row
end
-- Called only by trusted Authenticate* after-hooks when Nakama says created=true.
-- This write joins the initial identity CAS batch, so an old account never opts in.
function M.new_account_write(uid)
  if read(uid) then return nil end
  return {collection=M.COLLECTION,key=M.KEY,user_id=uid,version="*",permission_read=0,permission_write=0,
    value={schema=1,tutorial="pending",created_at=os.time()}}
end
local function count(n)
  n=tonumber(n);if not n or n~=n or n==math.huge or n==-math.huge then return 0 end
  return math.max(0,math.floor(n))
end
function M.mine_wins(stats,progress)
  local total=count(type(stats.modes)=="table" and type(stats.modes.mine)=="table" and stats.modes.mine.wins)
  local floors,defeated=0,0
  for _,row in pairs(type(progress.mine)=="table" and type(progress.mine.floor_states)=="table" and progress.mine.floor_states or {}) do
    if type(row)=="table" then floors=floors+count(row.wins) end
  end
  for id,n in pairs(type(progress.defeated)=="table" and progress.defeated or {}) do
    if type(id)=="string" and id:match("^mine_%d+$") then defeated=defeated+count(n) end
  end
  return math.max(total,floors,defeated) -- Three views of the same wins, not additive.
end
function M.workshop_unlocked(sheet,defs)
  Inventory.observe_recipes(sheet,defs)
  return sheet.first_recipe_received==true
end
local function contains(items, id)
  for _, item in pairs(type(items)=="table" and items or {}) do if item==id then return true end end
  return false
end
function M.starter_item_count(sheet,id)
  local amount=0
  for i, item in pairs(sheet.inventory or {}) do
    if item==id then amount=amount+count((sheet.inventory_counts or {})[i] or 1) end
  end
  for _, item in pairs(sheet.inventory_pending_loot or {}) do
    if type(item)=="table" and item.def_id==id then amount=amount+count(item.amount) end
  end
  return amount
end
local function starter_write(uid,row,step)
  row.value.starter_step=step
  return {collection=M.COLLECTION,key=M.KEY,user_id=uid,version=row.version,permission_read=0,permission_write=0,value=row.value}
end
function M.starter_reward_write(uid,progress)
  if M.mine_wins({},progress)>0 then return nil end
  local row=read(uid)
  if not row or count(row.value.created_at)==0 or row.value.starter_step~=nil then return nil end
  local rows=nk.storage_read({{collection=CFG.STATS_COLLECTION,key=CFG.STATS_KEY,user_id=uid}})
  assert(type(rows)=="table","guidance_sources_unavailable")
  if M.mine_wins(value(rows[1]),{})>0 then return nil end
  return starter_write(uid,row,"issued")
end
function M.starter_needs_recipe(sheet)
  return not contains(sheet.learned_recipes,M.STARTER_RECIPE) and M.starter_item_count(sheet,M.STARTER_RECIPE)==0
end
function M.starter_action_write(uid,action,item)
  if item~=M.STARTER_ITEM and not (action=="equip" and contains(starter_helmets,item)) then return nil end
  local row=read(uid)
  if not row then return nil end
  local step=row.value.starter_step
  if action=="craft" and step=="issued" then return starter_write(uid,row,"crafted") end
  if action=="equip" and step=="crafted" then return starter_write(uid,row,"complete") end
end
local function starter_status(row,sheet,wins)
  if not row or count(row.value.created_at)==0 then return nil end
  local step=row.value.starter_step
  if step==nil then return wins==0 and "mine" or nil end
  if step=="complete" then return "complete" end
  if step=="crafted" then
    for _, job in pairs(sheet.workshop_slots or {}) do
      if type(job)=="table" and job.output_def_id==M.STARTER_ITEM then return "collect" end
    end
    for _,id in ipairs(starter_helmets) do if contains(sheet.equipment,id) then return "complete" end end
    for _,id in ipairs(starter_helmets) do if M.starter_item_count(sheet,id)>0 then return "equip" end end
  end
  if contains(sheet.learned_recipes,M.STARTER_RECIPE) then return "craft" end
  if not contains(sheet.inventory,M.STARTER_RECIPE) and M.starter_item_count(sheet,M.STARTER_RECIPE)>0 then return "free_space" end
  return "learn"
end
function M.status(uid)
  local rows=nk.storage_read({
    {collection=CFG.STATS_COLLECTION,key=CFG.STATS_KEY,user_id=uid},
    {collection=CFG.PVE_PROGRESS_COLLECTION,key=CFG.PVE_PROGRESS_KEY,user_id=uid},
    {collection=CFG.CHARACTER_SHEET_COLLECTION,key=CFG.CHARACTER_SHEET_KEY,user_id=uid},
  });assert(type(rows)=="table","guidance_sources_unavailable")
  local sources={};for _,r in ipairs(rows) do sources[r.collection.."/"..r.key]=value(r) end
  local stats=sources[CFG.STATS_COLLECTION.."/"..CFG.STATS_KEY] or {}
  local progress=sources[CFG.PVE_PROGRESS_COLLECTION.."/"..CFG.PVE_PROGRESS_KEY] or {}
  local sheet=sources[CFG.CHARACTER_SHEET_COLLECTION.."/"..CFG.CHARACTER_SHEET_KEY] or {}
  local row=read(uid);local wins=M.mine_wins(stats,progress)
  local required=Gameplay.number(Gameplay.snapshot(),"progression.tournament_unlock_wins",10)
  return {ok=true,schema=1,workshop_unlocked=M.workshop_unlocked(sheet,assert(deps.get_defs,"guidance_not_configured")()),
    tournaments_unlocked=wins>=required,tournament_rules_schema=1,tournament_unlock_wins=required,
    mine_wins=wins,tutorial_status=row and row.value.tutorial or "legacy",starter_stage=starter_status(row,sheet,wins),
    starter_fast_craft=row and row.value.starter_step=="issued" or false,
    starter_craft_ends_at=row and count(row.value.starter_craft_ends_at) or 0}
end
local function parse(payload,write)
  if payload==nil or payload=="" then payload={} end
  if type(payload)=="string" then
    if #payload>512 then return nil end
    local ok,p=pcall(nk.json_decode,payload);if not ok then return nil end;payload=p
  end
  if type(payload)~="table" then return nil end
  local allowed=write and {result=true,session_epoch=true} or {}
  for k in pairs(payload) do if not allowed[k] then return nil end end
  if write and payload.result~="completed" and payload.result~="skipped" then return nil end
  return payload
end
local function handler(ctx,payload,write)
  local uid=ctx and ctx.user_id
  if type(uid)~="string" or uid=="" then return nk.json_encode({ok=false,err="unauthorized"}) end
  local p=parse(payload,write);if not p then return nk.json_encode({ok=false,err="bad_payload"}) end
  local ok,result=pcall(function()
    if not write then return M.status(uid) end
    local allowed,err=deps.guard_epoch(uid,payload)
    if not allowed then return {ok=false,err=err} end
    for _=1,5 do
      local row=read(uid);local v=row and row.value or {schema=1}
      -- Completed is monotonic; replaying and skipping later cannot erase it.
      if v.tutorial=="completed" or v.tutorial==p.result then return M.status(uid) end
      v.tutorial=p.result;v.updated_at=os.time()
      if pcall(nk.storage_write,{{collection=M.COLLECTION,key=M.KEY,user_id=uid,value=v,
          version=row and row.version or "*",permission_read=0,permission_write=0}}) then return M.status(uid) end
    end
    return {ok=false,err="storage_conflict"}
  end)
  if not ok then nk.logger_error("player_guidance: "..tostring(result));result={ok=false,err="guidance_unavailable"} end
  return nk.json_encode(result)
end
function M.rpc_get(ctx,payload)return handler(ctx,payload,false)end
function M.rpc_set(ctx,payload)return handler(ctx,payload,true)end
return M
