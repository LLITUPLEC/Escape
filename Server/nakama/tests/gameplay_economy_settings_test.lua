-- Actual protected registry, economy RPCs, boost/recipe rules and inventory.
-- Storage and authentication transport are simulated; no deployed data is used.
package.path="Server/nakama/?.lua;"..package.path
local function copy(v) if type(v)~="table" then return v end local r={} for k,x in pairs(v)do r[k]=copy(x)end return r end
local row,revision={},0
local unavailable=false
local nk={json_encode=copy,json_decode=copy,logger_error=function()end}
nk.storage_read=function(keys)
  if unavailable then error("settings unavailable") end
  if keys[1].collection=="duel_server_settings" and next(row) then
    return{{value={schema=1,values=copy(row)},version=tostring(revision)}}
  end
  return{}
end
nk.storage_write=function(writes)
  for _,w in ipairs(writes)do
    assert(w.collection=="duel_server_settings" and w.permission_write==0)
    assert(w.version==(next(row) and tostring(revision) or "*"))
    revision=revision+1;row=copy(w.value.values)
  end
end
package.loaded.nakama=nk
local Settings=require("modules.duel_server_settings")
local Catalog=require("modules.duel_server_settings_catalog")
local CFG=require("modules.duel_match3_config")
local Gameplay=require("modules.duel_server_settings_gameplay")
local Inventory=require("modules.duel_match3_inventory")
local Boosts=require("modules.duel_workshop_boosts")
local Recipes=require("modules.duel_mine_recipe_drops")
local Relics=require("modules.duel_relics")
local defaults={}
for _,group in ipairs(Catalog.sections)do for _,spec in ipairs(group.fields)do defaults[spec.key]=spec.default end end
local function change(changes)
  local _,version=Settings.read();local ok,err=Settings.save(version,changes);assert(ok,err)
end
local function reset_rules()
  local changes={};for key in pairs(row)do changes[key]=assert(defaults[key])end
  if next(changes)then change(changes)end
end
local progress,sheet,writes,defs,fail_write,fail_after,username,account_updates,before_progress_write
nk.account_get_id=function()return{user={username=username}}end
nk.account_update_id=function(_,_,name)username=name;account_updates=account_updates+1 end
local function reset()
  reset_rules();unavailable=false
  progress={energy=25,gold=5000,matter=50,ore=0};sheet=Inventory.normalize({equipment={},workshop_slots={{output_def_id="gear",ends_at=os.time()+10000}}})
  writes=0;defs={gear={kind="equipment",max_stack=1}};Boosts.merge_defs(defs);fail_write=false;fail_after=false;username="OldName";account_updates=0;before_progress_write=nil
end
local function count(s,id)local n=0;for i,x in ipairs(s.inventory)do if x==id then n=n+s.inventory_counts[i]end end return n end
local Rpc=require("modules.duel_match3_economy_rpc")({CFG=CFG,EQUIP_ORDER={"Helmet"},
  Guard={assert_client_epoch_matches=function()return true end},
  read_pve_progress=function()return copy(progress),"p"end,
  read_character_sheet=function()return copy(sheet)end,
  ensure_character_sheet_initialized=function()end,ensure_sheet_inventory_counts=Inventory.normalize,ensure_sheet_workshop=function()end,
  get_merged_item_defs=function()return defs end,pve_energy_max_for_user=function()return 20000 end,
  build_resource_payload=function(p)return{energy=p.energy,gold=p.gold,matter=p.matter,energy_purchase=Gameplay.energy_terms(CFG)}end,
  write_pve_progress=function(_,p)if before_progress_write then local f=before_progress_write;before_progress_write=nil;f()end;if fail_write then error("unavailable")end;progress=copy(p);writes=writes+1;if fail_after then fail_after=false;error("ack lost")end end,
  build_progression_payload_auto=function(p)return copy(p)end,
  write_character_sheet=function(_,s,p)if fail_write then error("unavailable")end;sheet=copy(s);progress=copy(p);writes=writes+1 end,
  encode_character_ok_response=function(s,p)return{ok=true,sheet=copy(s),progression=copy(p),workshop_rush=Gameplay.rush_terms(CFG)}end,
  inventory_remove_def_total=function(s,id,amount)
    if count(s,id)<amount then return false end
    for i,x in ipairs(s.inventory)do if x==id then local n=math.min(amount,s.inventory_counts[i]);s.inventory_counts[i]=s.inventory_counts[i]-n;amount=amount-n;if s.inventory_counts[i]==0 then s.inventory[i]=""end;if amount==0 then return true end end end
  end})
local function energy(cost,grant)
  return Rpc.duel_pve_energy_buy({user_id="fixture"},{mode="gold",count=2,expected_unit_cost=cost,expected_unit_grant=grant})
end
local function rush(id,item,cost,seconds,ending)
  return Rpc.duel_workshop_craft_rush_v2({user_id="fixture"},{slot_index=0,request_id=id,boost_def_id=item or "",
    expected_output_def_id="gear",expected_workshop_ends_at=ending or sheet.workshop_slots[1].ends_at,
    expected_rush_gold=cost,expected_rush_seconds=seconds})
end
local passed=0
local function test(name,fn)reset();fn();passed=passed+1;print("PASS "..name)end
test("changed energy terms reject legacy and stale previews without spending",function()
  change({["game.pve_energy_buy_gold_cost"]=600,["game.pve_energy_buy_gold_grant"]=80})
  local before=copy(progress)
  local rejected=energy(nil,nil)
  assert(rejected.err=="energy_quote_changed" and rejected.energy_purchase.gold_cost==600)
  assert(energy(1000,100).err=="energy_quote_changed" and writes==0 and progress.gold==before.gold)
  assert(energy(600,80).ok and writes==1 and progress.gold==3800 and progress.energy==185)
end)
test("energy quote cannot bypass the absolute cap or storage failure",function()
  change({["game.pve_energy_buy_gold_cost"]=600,["game.pve_energy_buy_gold_grant"]=80})
  progress.energy=19900
  assert(energy(600,80).err=="energy_full" and progress.gold==5000 and writes==0)
  progress.energy=25;fail_write=true
  assert(not energy(600,80).ok and progress.gold==5000 and progress.energy==25)
end)
test("changed gold rush terms preserve job until explicit new confirmation and retry survives later edits",function()
  change({["game.workshop_craft_rush_gold"]=700,["game.workshop_craft_rush_seconds"]=3000})
  local ending=sheet.workshop_slots[1].ends_at
  assert(rush("rush-config-test",nil,nil,nil).err=="workshop_rush_quote_changed" and writes==0)
  assert(rush("rush-config-test",nil,500,1200).err=="workshop_rush_quote_changed" and progress.gold==5000)
  assert(rush("rush-config-test",nil,700,3000,ending).ok and progress.gold==4300 and sheet.workshop_slots[1].ends_at==ending-3000)
  change({["game.workshop_craft_rush_gold"]=900})
  assert(rush("rush-config-test",nil,700,3000,ending).ok and writes==1 and progress.gold==4300)
end)
test("boost seconds and boss quantities update actual consumers, stale item quote never spends",function()
  change({["workshop.boost.craft_boost_15.seconds"]=1500,["workshop.boost.drop.medium"]=5})
  assert(Inventory.try_add(sheet,"craft_boost_15",2,defs))
  local id,amount=Boosts.drop(4,true,"medium");assert(id=="craft_boost_15" and amount==5)
  local ending=sheet.workshop_slots[1].ends_at
  assert(rush("boost-config-test","craft_boost_15",0,900).err=="workshop_rush_quote_changed" and count(sheet,"craft_boost_15")==2)
  assert(rush("boost-config-test","craft_boost_15",0,1500).ok and count(sheet,"craft_boost_15")==1)
  assert(sheet.workshop_slots[1].ends_at==ending-1500 and progress.gold==5000)
end)
test("inventory unlock quote changes only future purchases and never recharges an unlocked slot",function()
  change({["inventory.slot_price_matter"]=7})
  local old=progress.matter
  local ok,err,price=Inventory.unlock_slot(sheet,progress,25,"inventory-config")
  assert(not ok and err=="inventory_quote_changed" and price==7 and progress.matter==old)
  assert(Inventory.unlock_slot(sheet,progress,25,"inventory-config",7) and progress.matter==old-7)
  change({["inventory.slot_price_matter"]=9})
  assert(Inventory.unlock_slot(sheet,progress,25,"inventory-config",7) and progress.matter==old-7)
end)
test("mine recipe and relic roll probabilities use validated operator values",function()
  change({["mine.recipe.floor.1.chance"]=.125,["mine.relic_recipe_chance_percent"]=12.5,["mine.rewards.multiplier.medium"]=2.25})
  assert(Recipes.chance(1)==.125 and Recipes.chance(4)==0)
  local _,_,chance=Relics.boss_recipe_pool(12,true,"medium");assert(chance==12.5)
  assert(Gameplay.mine_multiplier("medium",1.5)==2.25)
  assert(not Settings.save(select(2,Settings.read()),{["mine.recipe.floor.1.chance"]=1.1}))
end)
test("settings read failure cannot spend using silently restored legacy terms",function()
  change({["game.pve_energy_buy_gold_cost"]=600})
  unavailable=true
  assert(not pcall(Gameplay.snapshot))
  assert(not rush("read-error-test",nil,500,1200).ok and writes==0 and progress.gold==5000)
  unavailable=false
end)
test("a frozen PvE loot plan retains its boss quantities after later operator edits",function()
  change({["mine.rewards.boss_ingot_multiplier"]=3,["workshop.boost.drop.medium"]=5})
  local Reward=require("modules.duel_match3_pve_rewards").new({
    normalize_difficulty=function(v)return v end,get_bot_profile=function()return{reward_ingots=2}end,
    clamp_floor=function(v)return v end,is_boss_floor=function()return true end,reward_multiplier=function()return 1 end,
    apply_reward_xp=function(n)return n end,stat_multiplier=function()return 1 end,respawn_seconds=function()return 60 end,
    next_affix=function()return "" end,ingot_def=function()return"ingot_blue"end,uses_recipe_drop=function()return false end})
  local first=Reward.freeze("boss",{difficulty="medium",floor=4},"frozen-boss","fixture",{})
  assert(first.items[1].def_id=="ingot_blue" and first.items[1].amount==6 and first.items[2].amount==5)
  change({["mine.rewards.boss_ingot_multiplier"]=0,["workshop.boost.drop.medium"]=0})
  local second=Reward.freeze("boss",{difficulty="medium",floor=4},"next-boss","fixture",{})
  assert(#second.items==0 and first.items[1].amount==6 and first.items[2].amount==5)
end)
test("mine respawn durations follow the actual floor for every difficulty",function()
  local Aura=require("modules.duel_match3_server_aura")({nk=nk,CFG=CFG})
  local Reward=require("modules.duel_match3_pve_rewards").new({
    normalize_difficulty=function(v)return v end,get_bot_profile=function()return{}end,
    clamp_floor=function(v)return v end,is_boss_floor=function(floor)return floor%4==0 end,
    reward_multiplier=function()return 1 end,apply_reward_xp=function(n)return n end,
    stat_multiplier=function()return 1 end,
    respawn_seconds=function(boss,aura,floor)
      return Aura.mine_respawn_duration_seconds(CFG.mine_respawn_base_seconds(boss,floor),aura)
    end,
    next_affix=function()return "" end,ingot_def=function()return "ingot_green" end,
    uses_recipe_drop=function()return false end,
  })
  local function freeze(difficulty,floor,expected,aura)
    local before=os.time()
    local id="mine_"..floor
    local plan=Reward.freeze(id,{difficulty=difficulty,floor=floor},"respawn-"..difficulty.."-"..floor,"fixture",{aura=aura})
    assert(plan.next_spawn_at>=before+expected and plan.next_spawn_at<=os.time()+expected)
    return plan
  end
  for _,difficulty in ipairs({"easy","medium","hard"})do
    freeze(difficulty,3,600)
    freeze(difficulty,4,10800)
    freeze(difficulty,8,14400)
    freeze(difficulty,12,18000)
  end
  local old=freeze("easy",12,9000,{mine_respawn_wait_pct=50})
  local timestamp=old.next_spawn_at
  change({["game.mine_respawn_boss_seconds"]=7200})
  freeze("medium",4,3600)
  freeze("medium",8,7200)
  freeze("medium",12,10800)
  assert(old.next_spawn_at==timestamp)
  change({["game.mine_respawn_boss_seconds"]=10})
  freeze("hard",4,10)
  freeze("hard",12,3610)
end)
test("barrier price changes between display and click require reviewing the new quote",function()
  progress.ore=20000
  progress.mine={unlocked={easy=1,medium=1,hard=1},floor_states={["medium:1"]={wins=1}}}
  local Barriers=require("modules.duel_match3_mine_barriers")({CFG=CFG,
    Guard={assert_client_epoch_matches=function()return true end},normalize_mine_difficulty=function(v)return v or"easy"end,
    normalize_mine_unlocked=function(v)return v end,make_floor_state_key=function(d,f)return d..":"..f end,
    get_unlocked_floor=function(p,d)return p.mine.unlocked[d]end,
    read_pve_progress=function()return copy(progress),"p"end,
    write_pve_progress=function(_,p)progress=copy(p);writes=writes+1 end,
    build_progression_payload_auto=function(p)return copy(p)end,build_resource_payload=function(p)return copy(p)end,
    random_affix_for_floor=function()return""end,empty_key_items=function()return{}end})
  local old=Barriers.build_barrier_terms_for_diff("medium")[1]
  assert(old.floor==2 and old.ore==420 and old.schema==1)
  change({["mine.barrier.multiplier.medium"]=4})
  local function unlock(expected)return Barriers.duel_mine_barrier_unlock({user_id="fixture"},{floor=2,difficulty="medium",expected_barrier_terms=expected})end
  local rejected=unlock(old)
  assert(rejected.err=="barrier_quote_changed" and rejected.barrier_term.ore==560 and progress.ore==20000 and writes==0)
  assert(unlock(nil).err=="barrier_quote_changed" and writes==0)
  assert(unlock(rejected.barrier_term).ok and progress.ore==19440 and writes==1)
  change({["mine.barrier.multiplier.medium"]=5})
  assert(unlock(rejected.barrier_term).ok and progress.ore==19440 and writes==1)
end)
test("zero barrier multiplier preserves the previous-monster requirement and legacy default remains usable",function()
  local Barriers=require("modules.duel_match3_mine_barriers")({CFG=CFG,
    Guard={assert_client_epoch_matches=function()return true end},normalize_mine_difficulty=function(v)return v or"easy"end,
    normalize_mine_unlocked=function(v)return v end,make_floor_state_key=function(d,f)return d..":"..f end,
    get_unlocked_floor=function(p,d)return p.mine.unlocked[d]end,
    read_pve_progress=function()return copy(progress),"p"end,
    write_pve_progress=function(_,p)progress=copy(p);writes=writes+1 end,
    build_progression_payload_auto=function(p)return copy(p)end,build_resource_payload=function(p)return copy(p)end,
    random_affix_for_floor=function()return""end,empty_key_items=function()return{}end})
  progress.ore=1000;progress.mine={unlocked={easy=1},floor_states={["easy:1"]={wins=1}}}
  assert(Barriers.duel_mine_barrier_unlock({user_id="fixture"},{floor=2,difficulty="easy"}).ok and progress.ore==860)
  progress.mine.unlocked.easy=1;progress.mine.floor_states["easy:1"].wins=0
  change({["mine.barrier.multiplier.easy"]=0})
  local terms=Barriers.build_barrier_terms_for_diff("easy")[1];assert(terms.ore==0)
  assert(Barriers.duel_mine_barrier_unlock({user_id="fixture"},{floor=2,difficulty="easy",expected_barrier_terms=terms}).err=="prev_monster_not_defeated")
  progress.mine.floor_states["easy:1"].wins=1
  assert(Barriers.duel_mine_barrier_unlock({user_id="fixture"},{floor=2,difficulty="easy",expected_barrier_terms=terms}).ok and progress.ore==860)
end)
test("setting recipe probability to zero cannot fall back to a legacy generic blueprint",function()
  change({["mine.recipe.floor.1.chance"]=0})
  local f=assert(io.open("Server/nakama/modules/duel_match3.lua"));local source=f:read("*a");f:close()
  local first=assert(source:find("local function mine_floor_uses_mine_item_recipe_drop",1,true))
  local last=assert(source:find("local function mine_recipe_item_id_for_floor_index",first,true))
  local chunk=assert(loadstring(source:sub(first,last-1).."\nreturn mine_floor_uses_mine_item_recipe_drop"))
  setfenv(chunk,setmetatable({Runtime={MineRecipes=Recipes}},{__index=_G}))
  local uses=chunk()
  assert(uses(1,false) and not uses(4,true) and Recipes.chance(1)==0)
end)
test("nickname changes bind displayed price and counter before account mutation or debit",function()
  progress.nickname_changes=1;progress.gold=50000
  change({["game.nickname_change_gold_cost"]=700})
  local function rename(name,cost,changes)return Rpc.duel_nickname_change({user_id="fixture"},{username=name,expected_gold_cost=cost,expected_nickname_changes=changes})end
  assert(rename("NewName",20000,1).err=="nickname_quote_changed" and account_updates==0 and writes==0 and progress.gold==50000)
  assert(rename("NewName",nil,nil).err=="nickname_quote_changed" and account_updates==0)
  assert(rename("NewName",700,1).ok and username=="NewName" and progress.gold==49300 and progress.nickname_changes==2)
  change({["game.nickname_change_gold_cost"]=900})
  local retry=rename("NewName",700,1)
  assert(retry.ok and retry.already_changed and retry.gold_spent==0 and writes==1 and account_updates==1)
  assert(rename("LaterName",900,2).ok and progress.gold==48400 and username=="LaterName")
  assert(rename("NewName",700,1).err=="nickname_quote_changed" and username=="LaterName" and writes==2)
end)
test("first nickname stays free and an acknowledgement loss does not restore the old name or charge twice",function()
  change({["game.nickname_change_gold_cost"]=700})
  fail_after=true
  local p={username="FirstName",expected_gold_cost=0,expected_nickname_changes=0}
  local result=Rpc.duel_nickname_change({user_id="fixture"},p)
  assert(result.ok and username=="FirstName" and progress.nickname_changes==1 and progress.gold==5000 and writes==1 and account_updates==1)
  assert(Rpc.duel_nickname_change({user_id="fixture"},p).already_changed and writes==1 and account_updates==1)
  fail_write=true
  local failed=Rpc.duel_nickname_change({user_id="fixture"},{username="FailedName",expected_gold_cost=700,expected_nickname_changes=1})
  assert(not failed.ok and username=="FirstName" and progress.nickname_changes==1 and progress.gold==5000)
end)
test("a losing concurrent nickname CAS restores the actual committed name rather than the original or attempted name",function()
  progress.nickname_changes=1;progress.gold=50000
  change({["game.nickname_change_gold_cost"]=700})
  before_progress_write=function()
    progress.nickname_changes=2;progress.gold=49300
    progress.nickname_last_change={from_counter=1,username="WinnerName",cost=700}
    writes=writes+1
    error("version conflict")
  end
  local result=Rpc.duel_nickname_change({user_id="fixture"},{username="LosingName",expected_gold_cost=700,expected_nickname_changes=1})
  assert(result.err=="nickname_quote_changed" and progress.nickname_changes==2 and progress.gold==49300 and writes==1)
  assert(username=="WinnerName" and progress.nickname_last_change.username=="WinnerName")
end)
print("Gameplay economy settings: "..passed.." passed")
