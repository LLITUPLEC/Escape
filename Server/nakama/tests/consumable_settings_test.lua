-- Actual registry, activations, inventory CAS and effect consumers. No network.
package.path="Server/nakama/?.lua;"..package.path
local Fixture=require("tests.storage_fault_fixture")
local F=Fixture.new();F.install()
local Effects=require("modules.duel_consumable_effects")
local Settings=require("modules.duel_server_settings")
local Module=require("modules.duel_consumables")
local Inventory=require("modules.duel_match3_inventory")
local original_time=os.time
os.time=function()return F.clock end
local defs={}
for id in pairs(Effects.DEFS)do defs[id]={kind="consumable",max_stack=20}end
local function sheet()
 local value,version=F.get("sheet","u","character")
 value=Inventory.normalize(value or{});value._storage_version=version or"*";return value
end
local function write(_,value)
 local v=Fixture.copy(value);v._storage_version=nil
 return{collection="sheet",key="character",user_id="u",value=v,version=value._storage_version or"*",permission_read=0,permission_write=0}
end
local C=Module.new({Guard={assert_client_epoch_matches=function()return true end},read_sheet=sheet,read_progress=F.read_progress,
 get_defs=function()return defs end,build_sheet_write=write,
 encode_character=function(value)return{ok=true,consumables=Module.status(value)}end})
local function configure(changes)
 local _,version=Settings.read();assert(Settings.save(version,changes))
end
local function put(id,consumables)
 local value=Inventory.normalize({consumables=consumables})
 value.inventory[1]=id;value.inventory_counts[1]=3
 F.put("sheet","u","character",value)
end
local function payload(id,terms)
 return{request_id="configured-use",use_seq=1,inv_index=0,expected_def_id=id,expected_terms=terms}
end
local function use(id,terms)return C.rpc_use({user_id="u"},payload(id,terms))end
local function quoted(id)return Effects.terms(Effects.rule(id))end
local count=0
local function test(name,fn)
 F.db={};F.writes={};F.clock=1000;F.fail_before=false;F.fail_after=false;F.before_write=nil
 F.seed("u")
 -- Each test replaces the protected storage universe. A real admin save also
 -- invalidates the per-VM balance cache, as it does between live rule changes.
 configure({["consumables.mead_tournament.bonus_percent"]=30})
 fn();count=count+1;print("PASS "..name)
end
test("live registered settings appear in account rules and current shop descriptions",function()
 configure({["consumables.elixir_assault.damage"]=1.75,["consumables.scroll_pve_frenzy.seconds"]=90})
 put("elixir_assault")
 local rules=Module.status(sheet()).rules;local by={};for _,rule in ipairs(rules)do by[rule.item_id]=rule end
 assert(#rules==7 and by.elixir_assault.damage==1.75 and by.scroll_pve_frenzy.seconds==90)
 assert(Effects.description("elixir_assault",by.elixir_assault):find("75%%"))
end)
test("legacy clients accept original rules but configured effects reject before inventory writes",function()
 put("elixir_assault");assert(use("elixir_assault").ok and sheet().inventory_counts[1]==2)
 put("elixir_assault");configure({["consumables.elixir_assault.damage"]=1.75})
 local before=#F.writes;local result=use("elixir_assault")
 assert(result.err=="consumable_quote_changed" and result.consumables.rules and #F.writes==before)
 assert(sheet().inventory_counts[1]==3 and not (sheet().consumables or {}).armed)
end)
test("a stale explicit quote never consumes an item and a newly reviewed quote activates",function()
 put("elixir_stone");local terms=quoted("elixir_stone")
 configure({["consumables.elixir_stone.armor"]=1.75})
 assert(use("elixir_stone",terms).err=="consumable_quote_changed" and sheet().inventory_counts[1]==3)
 assert(use("elixir_stone",quoted("elixir_stone")).ok and sheet().inventory_counts[1]==2)
end)
test("activated elixir keeps all modifiers across later balancing and normalization",function()
 configure({["consumables.elixir_assault.damage"]=1.75,["consumables.elixir_assault.armor"]=.5})
 put("elixir_assault");assert(use("elixir_assault",quoted("elixir_assault")).ok)
 configure({["consumables.elixir_assault.damage"]=2,["consumables.elixir_assault.armor"]=2})
 local arm=Effects.normalize(sheet()).armed;local actor={};Effects.apply(actor,{item_id=arm.item_id,effect=arm.effect})
 assert(Effects.damage(100,actor)==175 and Effects.armor(100,actor)==50)
end)
test("legacy armed elixir and legacy timed scroll retain shipped entitlements",function()
 configure({["consumables.elixir_assault.damage"]=2,["consumables.scroll_pve_frenzy.seconds"]=90,
  ["consumables.scroll_pve_frenzy.crit"]=.1,["consumables.scroll_pve_frenzy.turn_seconds"]=15})
 put("elixir_assault",{armed={item_id="elixir_assault",activation_id="old",armed_at=900},
  frenzy={activation_id="old-frenzy",started_at=900,ends_at=2100}})
 local state=Effects.normalize(sheet());local actor={};Effects.apply(actor,{item_id=state.armed.item_id,effect=state.armed.effect,frenzy=state.frenzy})
 assert(state.frenzy.ends_at==2100 and Effects.damage(100,actor)==120)
 assert(Effects.turn_seconds(30,actor)==5 and math.abs(Effects.crit_add(actor)-.85)<.00001)
end)
test("new frenzy duration and crit remain frozen after settings change without erasing active record",function()
 configure({["consumables.scroll_pve_frenzy.seconds"]=75,["consumables.scroll_pve_frenzy.crit"]=.4,
  ["consumables.scroll_pve_frenzy.turn_seconds"]=9})
 put(Effects.FRENZY);assert(use(Effects.FRENZY,quoted(Effects.FRENZY)).ok)
 configure({["consumables.scroll_pve_frenzy.seconds"]=90,["consumables.scroll_pve_frenzy.crit"]=.1,
  ["consumables.scroll_pve_frenzy.turn_seconds"]=20})
 local state=Effects.normalize(sheet());local actor={};Effects.apply(actor,{frenzy=state.frenzy})
 assert(state.frenzy.ends_at==1075 and Effects.turn_seconds(30,actor)==9 and math.abs(Effects.crit_add(actor)-.4)<.00001)
 F.clock=1075;assert(Effects.crit_add(actor)==0 and Effects.turn_seconds(30,actor)==30)
end)
test("configured bounty freezes currency bonus and never extends on another activation",function()
 configure({["consumables.scroll_pve_bounty.seconds"]=90,["consumables.scroll_pve_bounty.bounty"]=2.2})
 put("scroll_pve_bounty");assert(use("scroll_pve_bounty",quoted("scroll_pve_bounty")).ok)
 configure({["consumables.scroll_pve_bounty.seconds"]=120,["consumables.scroll_pve_bounty.bounty"]=3})
 local state=Effects.normalize(sheet());assert(state.bounty.ends_at==1090 and Effects.currency_multiplier(state.bounty,1001,1.5)==2.2)
 assert(Module.status(sheet()).bounty_multiplier==2.2)
 local p=payload("scroll_pve_bounty",quoted("scroll_pve_bounty"));p.request_id="new-activation";p.use_seq=2
 assert(C.rpc_use({user_id="u"},p).err=="bounty_already_active" and sheet().inventory_counts[1]==2)
end)
test("one-times bounty still occupies its active timer instead of consuming a second scroll",function()
 configure({["consumables.scroll_pve_bounty.bounty"]=1})
 put("scroll_pve_bounty");assert(use("scroll_pve_bounty",quoted("scroll_pve_bounty")).ok)
 assert(Module.status(sheet()).bounty_active)
 local p=payload("scroll_pve_bounty",quoted("scroll_pve_bounty"));p.request_id="new-activation";p.use_seq=2
 assert(C.rpc_use({user_id="u"},p).err=="bounty_already_active" and sheet().inventory_counts[1]==2)
end)
test("mead carries its activation bonus through claim and smith reward rather than today's bonus",function()
 configure({["consumables.mead_tournament.bonus_percent"]=50})
 put(Effects.MEAD);assert(use(Effects.MEAD,quoted(Effects.MEAD)).ok)
 configure({["consumables.mead_tournament.bonus_percent"]=90})
 local value=sheet();local claimed,percent=Effects.claim_mead(value)
 assert(claimed and percent==50 and not value.consumables.mead and Effects.mead_reward(40,percent)==60)
 local Smith=require("modules.arena_smith_rewards")
 local receipt=Smith.grant(Inventory.normalize({}),{ingot_green={kind="material",max_stack=200}},"green",true,
  {},true,nil,percent)
 assert(receipt.ingots_before_mead==30 and receipt.mead_bonus_ingots==15)
end)
test("successful request replays under its original quote after operators change the rules",function()
 configure({["consumables.elixir_assault.damage"]=1.75});put("elixir_assault")
 local p=payload("elixir_assault",quoted("elixir_assault"));assert(C.rpc_use({user_id="u"},p).ok)
 configure({["consumables.elixir_assault.damage"]=2})
 assert(C.rpc_use({user_id="u"},p).ok and sheet().inventory_counts[1]==2 and sheet().consumables.armed.effect.damage==1.75)
end)
test("tampered timed snapshots are discarded rather than creating unbounded durations",function()
 local value={consumables={frenzy={activation_id="bad",started_at=1000,ends_at=99999999,
  effect={crit=.5,turn_seconds=5,seconds=99999999}}}}
 assert(not Effects.normalize(value).frenzy)
end)
test("settings read outage rejects activation before item consumption rather than charging default terms",function()
 put("elixir_assault");local before=#F.writes;F.read_failure=true
 local result=use("elixir_assault")
 F.read_failure=false
 assert(result.err=="storage_unavailable" and #F.writes==before and sheet().inventory_counts[1]==3)
end)
os.time=original_time
print("Consumable configurable settings: "..count.." actual registry/CAS/snapshot cases passed")
