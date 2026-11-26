-- Real craft/claim/rush RPC handlers + real catalog-cost function and quote guard.
-- Only the auth/Storage boundary is simulated; no network or player mutations.
package.path="Server/nakama/?.lua;"..package.path
local function copy(v)if type(v)~="table"then return v end;local r={}for k,x in pairs(v)do r[k]=copy(x)end;return r end
local function same(a,b)
 if type(a)~=type(b)then return false end;if type(a)~="table"then return a==b end
 for k,v in pairs(a)do if not same(v,b[k])then return false end end;for k in pairs(b)do if a[k]==nil then return false end end;return true
end
local nk={json_encode=copy,json_decode=copy,logger_error=function()end,storage_read=function()return{}end}
package.preload.nakama=function()return nk end
local Inventory=require("modules.duel_match3_inventory")
local Quote=require("modules.duel_workshop_quote")
local Boosts=require("modules.duel_workshop_boosts")
local CFG=require("modules.duel_match3_config")
local f=assert(io.open("Server/nakama/modules/duel_match3.lua"));local source=f:read("*a");f:close()
local a=assert(source:find("local function workshop_craft_duration_seconds",1,true));local b=assert(source:find("local function inventory_count_def",a,true))
local compile=assert(loadstring(source:sub(a,b-1).."\nreturn workshop_craft_cost_from_def,workshop_craft_duration_seconds"))
setfenv(compile,setmetatable({CFG=CFG},{__index=_G}));local cost,duration=compile()
local slots={"Helmet","Shoulders","Chest","Gloves","Legs","Feet","WeaponLeft","WeaponRight","Relic"}
local sheet,progress,defs,writes,inits,reads,fail_write
local function count(s,id)local n=0;for i,x in ipairs(s.inventory)do if x==id then n=n+(s.inventory_counts[i]or 0)end end;return n end
local function remove(s,id,n)
 if count(s,id)<n then return false end
 for i,x in ipairs(s.inventory)do if x==id then local take=math.min(n,s.inventory_counts[i]);s.inventory_counts[i]=s.inventory_counts[i]-take;n=n-take;if s.inventory_counts[i]==0 then s.inventory[i]=""end;if n==0 then return true end end end
 return false
end
local Rpc=require("modules.duel_match3_economy_rpc")({CFG=CFG,EQUIP_ORDER=slots,
 Guard={assert_client_epoch_matches=function(_,p)return p.session_epoch==7,"session_stale"end},
 ensure_character_sheet_initialized=function()inits=inits+1 end,
 read_character_sheet=function()reads=reads+1;return copy(sheet)end,ensure_sheet_inventory_counts=Inventory.normalize,
 ensure_sheet_workshop=function(s)s.workshop_slots=s.workshop_slots or{};for i=1,#slots do s.workshop_slots[i]=s.workshop_slots[i]or{}end end,
 get_merged_item_defs=function()return defs end,item_def_is_equipment=function(d)return d.kind=="equipment"end,
 sheet_has_learned_for_craft=function(s,id)for _,x in ipairs(s.learned_recipes)do if x==id then return true end end;return false end,
 workshop_craft_cost_from_def=cost,workshop_craft_duration_seconds=duration,
 inventory_count_def=count,inventory_remove_def_total=remove,
 workshop_has_exact_item_fodder=function(s,id)return count(s,id)>0 end,
 workshop_consume_exact_item_fodder=function(s,id)return remove(s,id,1)end,
 inventory_try_add=function(s,id,n)return Inventory.try_add(s,id,n,defs)end,
 read_pve_progress=function()return copy(progress),"exact"end,
 write_character_sheet=function(_,s,p)if fail_write then error("storage_unavailable")end;writes=writes+1;sheet=copy(s);progress=copy(p)end,
 encode_character_ok_response=function(s,p)return{ok=true,sheet=copy(s),progression=copy(p)}end})
local current_id,slot_index
local function reset(id,ingots,quality,slot)
 current_id=id or"eq_t1_epic_legs";local slotName=slot or"Legs";slot_index=1
 for i,x in ipairs(slots)do if x==slotName then slot_index=i end end
 defs={ingot_purple={kind="material",max_stack=200},fodder={kind="equipment",max_stack=1},recipe={kind="recipe",max_stack=1}}
 defs[current_id]={kind="equipment",max_stack=1,slot=slotName,tier=1,quality=quality or"epic",craft_recipe_id="recipe",
  craft_item_id="fodder",craft_minutes=180,craft_ore=70,craft_gold=50,craft_ingot_def="ingot_purple",craft_ingot_n=ingots or 560,craft_tesseract_n=0}
 sheet={equipment={},inventory={"ingot_purple","fodder"},inventory_counts={1000,1},learned_recipes={"recipe"},first_recipe_received=true,workshop_slots={}}
 Inventory.normalize(sheet);for i=1,#slots do sheet.workshop_slots[i]={output_def_id="",ends_at=0}end
 progress={gold=100000,ore=100000,energy=0};writes,inits,reads,fail_write=0,0,0,false
end
local function request(expected)
 return Rpc.duel_workshop_craft_start({user_id="temporary"},{session_epoch=7,slot_index=slot_index-1,output_def_id=current_id,expected_ingot_n=expected})
end
local passed=0
local function check(label,fn)reset();fn();passed=passed+1;print("PASS "..label)end
check("all eight changed epic prices reject legacy with readable text and no debit or job",function()
 for id,old in pairs(Quote.LEGACY_INGOTS)do
  reset(id,old+100);local before, wallet=copy(sheet),copy(progress)
  local result=request(nil);assert(not result.ok and result.err==Quote.LEGACY_UPDATED)
  assert(same(before,sheet)and same(wallet,progress)and writes==0)
 end
end)
check("known old epic price remains available to the published unquoted client before migration",function()
 reset("eq_t1_epic_legs",180);assert(request(nil).ok)
 assert(count(sheet,"ingot_purple")==820 and progress.gold==99950 and writes==1)
end)
check("unchanged green blue legendary and administrative IDs keep legacy behavior",function()
 for _,q in ipairs({"normal","rare","legendary","epic"})do reset("unchanged_"..q,20,q,"Helmet");assert(request(nil).ok and count(sheet,"ingot_purple")==980)end
end)
check("matching displayed quote allows actual new560 price with one atomic debit and job",function()
 assert(request(560).ok and writes==1 and count(sheet,"ingot_purple")==440 and count(sheet,"fodder")==0)
 assert(progress.ore==99930 and progress.gold==99950 and sheet.workshop_slots[slot_index].output_def_id==current_id)
 assert(request(560).err=="workshop_busy" and writes==1 and count(sheet,"ingot_purple")==440)
end)
check("a running craft in any other slot blocks starting without any material or wallet write", function()
 sheet.workshop_slots[9]={output_def_id="relic_capacitor_green",ends_at=os.time()+3600}
 local original,wallet=copy(sheet),copy(progress)
 assert(request(560).err=="workshop_busy" and writes==0 and same(sheet,original) and same(progress,wallet))
end)
check("previous pending-ready items are preserved and do not occupy an in-progress craft", function()
 sheet.workshop_slots[9]={output_def_id="relic_capacitor_green",ends_at=os.time()-1}
 local ready=copy(sheet.workshop_slots[9])
 assert(request(560).ok and writes==1 and same(sheet.workshop_slots[9],ready))
end)
check("legacy overlapping active crafts can be collected individually before a new craft starts", function()
 sheet.workshop_slots[1]={output_def_id=current_id,ends_at=os.time()-1}
 sheet.workshop_slots[9]={output_def_id="relic_capacitor_green",ends_at=os.time()+3600}
 assert(Rpc.duel_workshop_craft_claim({user_id="temporary"},{session_epoch=7,slot_index=0}).ok)
 assert(sheet.workshop_slots[1].output_def_id=="" and sheet.workshop_slots[9].output_def_id=="relic_capacitor_green")
 assert(request(560).err=="workshop_busy" and writes==1)
end)
check("wrong quote returns actual replacement quote without touching resources or job",function()
 local before,wallet=copy(sheet),copy(progress);local result=request(180)
 assert(result.err==Quote.CHANGED and result.craft_quote.schema==1 and result.craft_quote.output_def_id==current_id and result.craft_quote.ingot_n==560)
 assert(same(sheet,before)and same(progress,wallet)and writes==0)
end)
check("invalid numeric and typed quotes fail before access initialization or sheet reads",function()
 for _,bad in ipairs({-1,1.5,"560",false,{},1000000001,math.huge,-math.huge,0/0})do
  reset();local before,wallet=copy(sheet),copy(progress);local result=request(bad)
  assert(result.err==Quote.INVALID and writes==0 and inits==0 and reads==0)
  assert(same(sheet,before)and same(progress,wallet))
 end
end)
check("authentication and epoch precede all quote preflight processing",function()
 assert(Rpc.duel_workshop_craft_start({},{expected_ingot_n=-1}).err=="unauthorized")
 assert(Rpc.duel_workshop_craft_start({user_id="temporary"},{session_epoch=6,expected_ingot_n=-1}).err=="session_stale")
 assert(writes==0 and reads==0 and inits==0)
end)
check("zero ingot quote is valid for a recipe with a different material budget",function()
 reset("unchanged_legendary",0,"legendary","Helmet");assert(request(0).ok and count(sheet,"ingot_purple")==1000)
end)
check("failed quoted write persists no wallet material or job mutation",function()
 local before,wallet=copy(sheet),copy(progress);fail_write=true
 assert(not request(560).ok and same(sheet,before)and same(progress,wallet)and writes==0)
end)
check("legacy existing changed-price job can still be claimed without a quote",function()
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=os.time()-1}
 local result=Rpc.duel_workshop_craft_claim({user_id="temporary"},{session_epoch=7,slot_index=slot_index-1})
 assert(result.ok and count(sheet,current_id)==1 and sheet.workshop_slots[slot_index].output_def_id=="" and count(sheet,"ingot_purple")==1000)
end)
check("legacy existing changed-price job can still be rushed without an ingot quote",function()
 local ending=os.time()+10000;sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending}
 local result=Rpc.duel_workshop_craft_rush({user_id="temporary"},{session_epoch=7,slot_index=slot_index-1})
 assert(result.ok and sheet.workshop_slots[slot_index].ends_at==ending-CFG.WORKSHOP_CRAFT_RUSH_SECONDS and count(sheet,"ingot_purple")==1000)
end)
local function rush2(id, boost, ending, slot, output)
 return Rpc.duel_workshop_craft_rush_v2({user_id="temporary"},
   {session_epoch=7,slot_index=slot or slot_index-1,boost_def_id=boost,request_id=id,
    expected_workshop_ends_at=ending,expected_output_def_id=output or current_id})
end
local function rush3(id, boost, ending, count, seconds, gold)
 return Rpc.duel_workshop_craft_rush_v3({user_id="temporary"},
   {session_epoch=7,slot_index=slot_index-1,boost_def_id=boost,request_id=id,
    expected_workshop_ends_at=ending,expected_output_def_id=current_id,boost_count=count,
    expected_rush_gold=gold or 0,expected_rush_seconds=seconds or 1800})
end
check("each mine boss awards its own boost, 1/2/3 by difficulty and never on other floors",function()
 local ids={[4]="craft_boost_15",[8]="craft_boost_30",[12]="craft_boost_60"}
 for n,difficulty in ipairs({"easy","medium","hard"}) do
  for floor=1,12 do
   local id,qty=Boosts.drop(floor,true,difficulty)
   assert(id==ids[floor] and qty==(id and n or nil))
   assert(Boosts.drop(floor,false,difficulty)==nil)
  end
 end
end)
check("three boosters each subtract their authoritative duration and never charge gold",function()
 for i, id in ipairs({"craft_boost_15","craft_boost_30","craft_boost_60"}) do
  reset(); Boosts.merge_defs(defs)
  assert(Inventory.try_add(sheet,id,2,defs))
  local minutes=360
  defs[current_id].craft_minutes=minutes
  local started_at=os.time()
  assert(request(560).ok)
  local ending=sheet.workshop_slots[slot_index].ends_at
  assert(ending>=started_at+minutes*60 and ending<=os.time()+minutes*60)
  writes=0
  assert(rush2("trial-boost-"..i,id,ending).ok)
  assert(sheet.workshop_slots[slot_index].ends_at==ending-({900,1800,3600})[i] and sheet.workshop_slots[slot_index].duration_seconds==minutes*60)
  assert(writes==1 and count(sheet,id)==1 and progress.gold==99950)
  assert(rush2("trial-boost-"..i,id,ending).ok and writes==1 and count(sheet,id)==1)
  assert(rush2("trial-boost-"..i,"craft_boost_60",ending+1).err=="request_id_reused")
  assert(rush2("trial-new-"..i,id,ending).err=="workshop_slot_changed" and writes==1 and count(sheet,id)==1)
 end
end)
check("guarded gold rush has a receipt, old route will not accept boost fields, and stale quotes cannot charge",function()
 local ending=os.time()+7200
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending}
 local invalid=Rpc.duel_workshop_craft_rush({user_id="temporary"},{session_epoch=7,slot_index=slot_index-1,
   boost_def_id="craft_boost_15",request_id="request-15",expected_workshop_ends_at=ending})
 assert(invalid.err=="bad_rush_request" and writes==0)
 assert(rush2("gold-rush-test",nil,ending-1).err=="workshop_slot_changed" and writes==0)
 assert(rush2("gold-rush-test",nil,ending,nil,"different-output").err=="workshop_slot_changed" and writes==0)
 assert(rush2("gold-rush-test",nil,ending).ok and progress.gold==100000-CFG.WORKSHOP_CRAFT_RUSH_GOLD)
 assert(rush2("gold-rush-test",nil,ending).ok and writes==1)
end)
check("boosting a nearly finished job stops at ready and a missing item or failed write does not charge",function()
 Boosts.merge_defs(defs)
 local boost="craft_boost_60"
 local ending=os.time()+45
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending}
 assert(rush2("test-empty",boost,ending).err=="not_enough_boost" and writes==0 and progress.gold==100000)
 assert(Inventory.try_add(sheet,boost,1,defs))
 fail_write=true
 assert(not rush2("test-cas-fail",boost,ending).ok and writes==0 and count(sheet,boost)==1)
 assert(sheet.workshop_slots[slot_index].ends_at==ending)
 fail_write=false
 local now=os.time()
 assert(rush2("test-short",boost,ending).ok and writes==1 and count(sheet,boost)==0)
 assert(sheet.workshop_slots[slot_index].ends_at>=now and sheet.workshop_slots[slot_index].ends_at<=os.time())
end)
check("batch boost removes the exact count across stacks and replays only its original count",function()
 Boosts.merge_defs(defs)
 local id="craft_boost_30"
 local ending=os.time()+9000
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending,duration_seconds=9000}
 sheet.inventory[3],sheet.inventory_counts[3]=id,1
 sheet.inventory[4],sheet.inventory_counts[4]=id,2
 assert(Boosts.terms().max_boost_count==Boosts.MAX_BATCH)
 assert(rush3("batch-once",id,ending,2).ok and writes==1 and count(sheet,id)==1 and progress.gold==100000)
 assert(sheet.workshop_slots[slot_index].ends_at==ending-3600 and sheet.workshop_slots[slot_index].duration_seconds==9000)
 assert(rush3("batch-once",id,ending,2).ok and writes==1 and count(sheet,id)==1)
 assert(rush3("batch-once",id,ending,3).err=="request_id_reused")
 assert(rush2("batch-once",id,ending).err=="request_id_reused")
end)
check("unsafe or unaffordable batch attempts leave timing, stock and wallet intact",function()
 Boosts.merge_defs(defs)
 local id="craft_boost_30"
 local ending=os.time()+2700
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending}
 assert(Inventory.try_add(sheet,id,1,defs))
 local original,wallet=copy(sheet),copy(progress)
 for _,n in ipairs({0,1,2.5,Boosts.MAX_BATCH+1,"2"}) do
  assert(rush3("bad-batch",id,ending,n).err=="bad_rush_request")
 end
 assert(rush3("bad-batch","",ending,2).err=="bad_rush_request")
 assert(rush3("old-terms",id,ending,2,3600).err=="workshop_rush_quote_changed")
 assert(rush3("over-use",id,ending,3).err=="rush_batch_exceeds_remaining")
 assert(rush3("too-poor",id,ending,2).err=="not_enough_boost")
 assert(writes==0 and same(sheet,original) and same(progress,wallet))
 assert(Inventory.try_add(sheet,id,1,defs))
 original=copy(sheet)
 fail_write=true
 assert(not rush3("write-failed",id,ending,2).ok and writes==0 and same(sheet,original) and same(progress,wallet))
 fail_write=false
 local now=os.time()
 assert(rush3("fit-finish",id,ending,2).ok and writes==1 and count(sheet,id)==0)
 assert(sheet.workshop_slots[slot_index].ends_at>=now and sheet.workshop_slots[slot_index].ends_at<=os.time())
end)
check("old single-boost receipts still replay and old routes reject explicit batch quantities",function()
 Boosts.merge_defs(defs)
 local id="craft_boost_30"
 local ending=os.time()+7200
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending}
 assert(Inventory.try_add(sheet,id,2,defs))
 assert(rush2("old-receipt",id,ending).ok and writes==1)
 sheet.workshop_rush_receipts[1].count=nil
 assert(rush2("old-receipt",id,ending).ok and writes==1 and count(sheet,id)==1)
 assert(rush3("old-receipt",id,ending,2).err=="request_id_reused")
 for _,rpc in ipairs({Rpc.duel_workshop_craft_rush,Rpc.duel_workshop_craft_rush_v2}) do
  assert(rpc({user_id="temporary"},{session_epoch=7,slot_index=slot_index-1,boost_count=2}).err=="bad_rush_request")
 end
 assert(writes==1 and count(sheet,id)==1)
end)
check("gold batches advertise support, charge each unit and replay exactly once",function()
 local ending=os.time()+9000
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending,duration_seconds=9000}
 local seconds, unit=CFG.WORKSHOP_CRAFT_RUSH_SECONDS,CFG.WORKSHOP_CRAFT_RUSH_GOLD
 assert(Boosts.terms().max_gold_count==Boosts.MAX_BATCH)
 assert(rush3("gold-batch","",ending,3,seconds,unit).ok)
 assert(progress.gold==100000-3*unit and writes==1)
 assert(progress.resource_medals["res.gold_spent"]==3*unit)
 assert(sheet.workshop_slots[slot_index].ends_at==ending-3*seconds)
 assert(sheet.workshop_slots[slot_index].duration_seconds==9000)
 assert(rush3("gold-batch","",ending,3,seconds,unit).ok and progress.gold==100000-3*unit and writes==1)
 assert(progress.resource_medals["res.gold_spent"]==3*unit)
 assert(rush3("gold-batch","",ending,2,seconds,unit).err=="request_id_reused")
 assert(rush2("gold-batch",nil,ending).err=="request_id_reused")
end)
check("gold batch rejects stale quotes, excess time and failed or unaffordable payments",function()
 local now=os.time()
 local seconds, unit=CFG.WORKSHOP_CRAFT_RUSH_SECONDS,CFG.WORKSHOP_CRAFT_RUSH_GOLD
 local ending=now+math.floor(seconds*1.5)
 sheet.workshop_slots[slot_index]={output_def_id=current_id,ends_at=ending}
 progress.gold=2*unit-1
 local original,wallet=copy(sheet),copy(progress)
 assert(rush3("gold-quote","",ending,2,seconds,unit-1).err=="workshop_rush_quote_changed")
 assert(rush3("gold-time","",ending,2,seconds+1,unit).err=="workshop_rush_quote_changed")
 assert(rush3("gold-over","",ending,3,seconds,unit).err=="rush_batch_exceeds_remaining")
 assert(rush3("gold-poor","",ending,2,seconds,unit).err=="not_enough_gold")
 assert(writes==0 and same(original,sheet) and same(wallet,progress))
 progress.gold=2*unit
 wallet=copy(progress)
 fail_write=true
 assert(not rush3("gold-failed","",ending,2,seconds,unit).ok)
 assert(writes==0 and same(original,sheet) and same(wallet,progress))
 fail_write=false
 assert(rush3("gold-ready","",ending,2,seconds,unit).ok and writes==1 and progress.gold==0)
 assert(sheet.workshop_slots[slot_index].ends_at>=now and sheet.workshop_slots[slot_index].ends_at<=os.time())
end)
check("ninth workshop slot starts and claims each relic quality using its configured duration", function()
 for index, quality in ipairs({"normal", "rare", "epic", "legendary"}) do
  reset("relic_capacitor", 45, quality, "Relic")
  local minutes = ({720, 960, 1440, 2880})[index]
  defs[current_id].craft_minutes = minutes
  local started_at = os.time()
  assert(request(45).ok and count(sheet,"ingot_purple") == 955 and count(sheet,"fodder") == 0)
  local slot = sheet.workshop_slots[9]
  assert(slot.output_def_id == current_id and slot.ends_at >= started_at + minutes * 60 and slot.ends_at <= os.time() + minutes * 60)
  local payload = {session_epoch=7,slot_index=8}
  assert(Rpc.duel_workshop_craft_claim({user_id="temporary"},payload).err == "craft_not_ready")
  slot.ends_at = started_at - 1
  assert(Rpc.duel_workshop_craft_claim({user_id="temporary"},payload).ok and count(sheet,current_id) == 1)
  assert(sheet.workshop_slots[9].output_def_id == "" and sheet.workshop_slots[9].duration_seconds == nil)
 end
end)
print("Workshop quote safety: "..passed.." actual RPC/cost cases passed")
