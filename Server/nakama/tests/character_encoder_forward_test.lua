-- The REAL early core encoder + REAL character-stats calculation. Reader is
-- intentionally declared afterwards, exactly as in the runtime module.
package.path="Server/nakama/?.lua;"..package.path
local function copy(v)if type(v)~="table"then return v end local r={}for k,x in pairs(v)do r[k]=copy(x)end return r end
local nk={json_encode=copy,json_decode=copy,logger_error=function()end,logger_warn=function()end,
 storage_read=function(keys)if keys[1].collection=="duel_server_settings"then return{}end;return{{value={schema_version=1,chains={{id="fixture",steps={}}}}}}end}
package.preload.nakama=function()return nk end
local Inventory=require("modules.duel_match3_inventory")
local Consumables=require("modules.duel_consumables")
local Stats=require("modules.duel_match3_character_stats")
local wallet={level=1,matter=0,gold=3};local reconciled=false
local sheet=Inventory.normalize({consumables={schema=1,armed={item_id="elixir_assault",activation_id="fixture-activation",armed_at=1000}}})
local config={CFG={MAX_HP=150,PVE_MAX_LEVEL=12,clamp_int=function(n,lo,hi)return math.max(lo,math.min(hi,n))end,
 character_stats_base_for_level=function()return{hp=1000,damage=10,armor=5,healing=2,crit_chance=.1}end},
 read_pve_progress=function()return copy(wallet)end,read_character_sheet=function()return copy(sheet)end,
 storage_read_match3_summary_val=function()return{achievement_claimed={}}end,
 cosmetics_hp_bonus=function()if not reconciled then wallet.matter=45;reconciled=true end;return .045 end}
Stats.configure(config)
local file=assert(io.open("Server/nakama/modules/duel_match3.lua"));local source=file:read("*a");file:close()
local a=assert(source:find("local function encode_character_ok_response",1,true));local b=assert(source:find("local function sheet_has_learned",a,true))
local runtime={Inventory=Inventory,ConsumableModule=Consumables,Gameplay=require("modules.duel_server_settings_gameplay"),
 TierPromotion=require("modules.duel_equipment_tier_promotion")}
local smith,beastbreaker=false,true
runtime.tier3_access=function(uid)assert(uid=="fixture");return smith,beastbreaker end
local env=setmetatable({nk=nk,Runtime=runtime,CharStats=Stats,CFG=config.CFG,
 read_pve_progress=function()error("The early encoder must never capture a global reader")end,
 ensure_sheet_inventory_counts=Inventory.normalize,
 character_sheet_payload_arrays=function(s)return s.equipment or{},s.inventory,s.inventory_counts end,
 workshop_payload_arrays=function()return{"fixture-gear"},{1000},{12600}end,learned_recipes_payload=function()return{}end,
 build_progression_payload=function(p)return copy(p)end,
 late_read=function()return copy(wallet)end},{__index=_G})
local chunk=assert(loadstring(source:sub(a,b-1)..[[
 local function read_pve_progress(uid)return late_read(uid)end
 Runtime.readProgressSnapshot=read_pve_progress
 return encode_character_ok_response
]]));setfenv(chunk,env)
local encode=chunk();local response=encode(copy(sheet),copy(wallet),"fixture")
assert(response.ok and response.stats.hp==1045,"Real stats failed to apply unlocked-cosmetic HP")
assert(response.progression.matter==45,"First character response contains the wallet snapshot from before reconciliation")
assert(response.consumables.armed_item_id=="elixir_assault","Real encoder omitted the consumable state")
assert(response.workshop_duration_seconds[1]==12600,"Real encoder omitted the original workshop duration")
assert(response.tier2_green_unlocked==false and response.tier2_blue_unlocked==false and response.tier2_purple_unlocked==false)
assert(response.tier3_smith_iii_unlocked==false and response.tier3_beastbreaker_unlocked==true,"The two Tier 3 gates are independent")
smith,beastbreaker=true,false
wallet.mine={floor_states={["easy:12"]={wins=1},["hard:11"]={wins=1}}}
response=encode(copy(sheet),copy(wallet),"fixture")
assert(response.tier2_green_unlocked==true and response.tier2_blue_unlocked==false and response.tier2_purple_unlocked==false,
 "Promotion gates must reflect the account's exact boss clear")
assert(response.tier3_smith_iii_unlocked==true and response.tier3_beastbreaker_unlocked==false)
runtime.tier3_access=function()error("qualification read unavailable")end
response=encode(copy(sheet),copy(wallet),"fixture")
assert(response.ok and response.tier3_smith_iii_unlocked==false and response.tier3_beastbreaker_unlocked==false,
 "Character data remains available if Tier 3 qualifications temporarily fail to load")
assert(encode(copy(sheet),copy(wallet),"fixture").progression.matter==45,"Repeated encode credited cosmetic matter again")
print("character encoder: real stats + late reader + fresh first wallet + consumable payload + repeated snapshot PASS")
local migrated,refreshes=false,0
config.cosmetics_bonuses=function()
 local changed=not migrated
 if changed then
  wallet.matter=wallet.matter+620
  Inventory.add_or_queue(sheet,"tesseract",1,{tesseract={kind="tesseract",max_stack=99}})
  Inventory.sync_resource_counters(sheet,wallet,{})
  migrated=true
 end
 return{hp=.12,armor=.09,damage=.06,healing=.07,healing_flat=300,crit_chance=.01},changed
end
runtime.readCharacterSnapshot=function()refreshes=refreshes+1;return copy(sheet)end
response=encode(copy(sheet),copy(wallet),"fixture")
assert(response.stats.hp==1120 and response.stats.healing==302 and math.abs(response.stats.crit_chance-.11)<1e-10)
assert(response.progression.matter==665 and response.progression.tesseracts==1,"First migrated response returned the pre-grant resource snapshot")
assert(response.inventory_def_ids[1]=="tesseract"and response.inventory_counts[1]==1 and refreshes==1,"First response hid the atomically granted tesseract")
assert(response.consumables.armed_item_id=="elixir_assault","Fresh sheet lost unrelated consumable metadata")
response=encode(copy(sheet),copy(wallet),"fixture")
assert(response.progression.matter==665 and response.inventory_counts[1]==1 and refreshes==1,"Repeat reply regranted item or discarded accepted-sheet snapshot")
print("PASS actual encoder refreshes inventory only for a newly granted cosmetic tesseract and returns all new bonuses and wallet")

-- The nickname recovery marker must survive the same real progress normalizer
-- and CAS encoder used by unrelated rewards, not only the rename's local table.
local function segment(first,last)
 local start=assert(source:find(first,1,true));return source:sub(start,assert(source:find(last,start,true))-1)
end
local CoreCFG=require("modules.duel_match3_config")
local persisted={xp=0,gold=49300,energy=100,energy_updated_at=os.time(),nickname_changes=2,
 nickname_last_change={from_counter=1,username="ConfirmedName",cost=700}}
local progress_runtime={}
local progress_env=setmetatable({CFG=CoreCFG,Runtime=progress_runtime,
 nk={storage_read=function(keys)if keys[1].collection==CoreCFG.PVE_PROGRESS_COLLECTION then return{{value=copy(persisted),version="exact"}}end return{}end},
 pve_energy_max_for_user=function()return 20000 end,decode_storage_value=function(row)return row.value end,
 empty_key_items=function()return{}end,normalize_mine_difficulty=function()return"easy"end,
 normalize_mine_unlocked=function(value)return value or{easy=1,medium=0,hard=0}end},{__index=_G})
local progress_chunk=assert(loadstring(segment("local function current_level_from_xp","function normalize_mine_difficulty")..
 segment("function Runtime.progress_from_row","function Runtime.shelter_get")..
 segment("Runtime.build_pve_progress_write = function","local function write_pve_progress")..
 "\nreturn read_pve_progress"))
setfenv(progress_chunk,progress_env)
local actual_read=progress_chunk()
local profile,version=actual_read("fixture")
assert(profile.nickname_last_change.username=="ConfirmedName" and version=="exact")
profile.ore=15 -- An unrelated later gameplay write must retain the receipt.
local encoded=progress_runtime.build_pve_progress_write("fixture",profile,version)
assert(encoded.permission_write==0 and encoded.version=="exact" and encoded.value.nickname_last_change.from_counter==1)
persisted=copy(encoded.value)
local roundtrip=actual_read("fixture")
assert(roundtrip.nickname_changes==2 and roundtrip.nickname_last_change.username=="ConfirmedName" and roundtrip.nickname_last_change.cost==700 and roundtrip.ore==15)
print("PASS actual progress reader and CAS encoder preserve the committed nickname marker across unrelated writes")
