-- Exercise actual engine snapshots, costs, shield effects, timers and wire rules.
local E = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local R, CFG = E.Runtime, E.CFG
package.loaded.nakama.uuid_v4 = function() return "combat-settings-run" end
local values, reads, checks = {}, 0, 0
R.Balance.read = function() reads = reads + 1; return values, "test-version" end
R.Resume = { track = function() return true end }
R.admit_journal_tickets = function() return true end
R.Pvp = { cache_player_levels = function() end }
local function check(value, message)
  assert(value, message)
  checks = checks + 1
  print("PASS " .. message)
end
local function new_match()
  return E.init_match({match_id="settings-match"}, {mode="pve",owner_user_id="hero",
    bot_id="arena_bot",arena_pvp_style=true,pve_run={arena_suppress_all=true,difficulty="easy"}})
end
values = {
  ["combat.turn_seconds"]=45,["combat.match_admission_seconds"]=40,
  ["combat.cross_ability_cost"]=7,["combat.cross_ability_cooldown"]=5,
  ["combat.petard_damage"]=41,["combat.gem_mana_red"]=11,
  ["combat.shield_max_stacks"]=2,["combat.shield_duration_turns"]=6,
  ["combat.shield_armor_per_stack"]=8,["combat.frozen_ability_cost_bonus"]=3,
  ["combat.acid_hp_loss_pct"]=0,["combat.regen_hp_pct"]=0,
  ["ai.bot_think_seconds"]=1.5,["ai.bot_think_seconds_fast"]=.5,
  ["ai.bot_think_seconds_human_like_min"]=4,["ai.bot_think_seconds_human_like_max"]=4,
  ["ai.bot_sim_quality_y_min"]=0,["ai.bot_sim_quality_y_min_human_like_final"]=2,
}
local first, tick_rate = new_match()
check(tick_rate==6 and first.join_deadline_tick==240,"Actual match admission deadline uses its captured combat setting")
check(reads==1,"Combat and AI parameters come from one coherent settings read per new match")
check(first.combat_rules.CROSS_ABILITY_COST==7 and first.combat_rules.GEM_MANA[1]==11
  and first.bot_ai.BOT_THINK_SECONDS==1.5,"Actual match initialization captures both numeric rules and AI settings")
values = { ["combat.turn_seconds"]=60,["combat.cross_ability_cost"]=19,["ai.bot_think_seconds"]=3 }
local second = new_match()
check(first.combat_rules.TURN_SECONDS==45 and second.combat_rules.TURN_SECONDS==60
  and first.bot_ai.BOT_THINK_SECONDS==1.5 and second.bot_ai.BOT_THINK_SECONDS==3,
  "An admin save affects the next match while an existing match keeps its original rules")
check(E.bot_delay(first,true)==9 and E.bot_delay(first,false)==3,"Bot delay seconds are converted to effective long and fast ticks")
first.arena_human_like_bot=true
check(E.bot_delay(first,true)==24,"Human-like bot delay reads the same captured AI range")
first.arena_human_like_bot=false
check(E.bot_quality(first)==0,"Ordinary AI visibility falls back to its captured default policy")
first.arena_human_like_bot=true;first.arena_mirror={round="final"}
check(E.bot_quality(first)==2,"Human-like final AI visibility uses its captured final policy")

local s = E.init_state({max_hp=150,mana=100,base_armor=20},{max_hp=150,mana=100})
s.global_boss=nil;s.pve_run.affix="frozen";s.combat_rules=first.combat_rules
for _, stats in pairs(s.stats) do stats.combat_rules=s.combat_rules end
check(E.action_cost(s,2)==10,"The authoritative ability cost includes captured base price and frozen surcharge")
s.combat_rules.CROSS_ABILITY_COST=0
check(E.action_cost(s,2)==3 and E.action_cost(s,1)==0,"A free base ability still receives the frozen surcharge while a swap remains free")
s.combat_rules.CROSS_ABILITY_COST=7
local hero=s.stats.hero
E.shield(hero);E.shield(hero);E.shield(hero)
check(hero.shield_t1==6 and hero.shield_t2==6 and hero.shield_t3==0 and E.armor(hero)==36,
  "Shield casts enforce the captured layer cap, duration and armor per layer")
s.pve_run.affix="acid";hero.hp=100
E.affix_turn(s,"hero",s.bot_user_id,false)
check(hero.hp==100,"Zero acid percentage disables acid damage")
s.pve_run.affix="regeneration";local bot=s.stats[s.bot_user_id];bot.hp=100
E.affix_turn(s,s.bot_user_id,"hero",false)
check(bot.hp==100,"Zero regeneration percentage disables healing")
s.pve_run.affix=""
local wire=E.make_sync(s,nil,false,nil,nil,10,"")
check(wire.combatRules.CROSS_ABILITY_COST==7 and wire.combatRules.CROSS_ABILITY_COOLDOWN==5
  and wire.combatRules.GEM_MANA[1]==11 and wire.turnDurationSeconds==45,
  "Actual BoardSync publishes the exact effective match rules used for authoritative actions")
check(R.combat_value({},"TURN_SECONDS")==CFG.TURN_SECONDS and E.bot_delay({},true)==30,
  "Legacy states retain their existing combat and AI defaults")
local Battle = require("modules.duel_global_boss_battle")
local original = E.init_state({max_hp=150},{max_hp=1000})
original.combat_rules=first.combat_rules;original.bot_ai=first.bot_ai
for x=0,5 do original.spawn_queues[x]={x+10,x+20} end
local saved=Battle.snapshot(original)
check(#saved.spawn_queues==6 and saved.spawn_queues[0]==nil and saved.spawn_queues[1][1]==10,
  "All six boss columns survive Nakama's one-based JSON array encoding")
local restored=E.init_state({max_hp=150},{max_hp=1000})
restored.started=false;restored.combat_rules=second.combat_rules;restored.bot_ai=second.bot_ai
restored.global_boss.event_id="event";restored.global_boss.attempt_id="attempt"
local event={id="event",hp=1000,max_hp=1000,ends_at=os.time()+1000,config={think_seconds=2,max_turns=30}}
Battle.configure({CFG=CFG,now_ms=function()return 0 end,broadcast=function()end,
  ensure_queue=function(s,x) assert(x==0);s.spawn_queues[x]={99} end,api={
  get_attempt=function()return{snapshot=saved,sequence=1}end,get_event=function()return event end,
  get_player=function()return{}end}})
Battle.join({},restored,10)
check(restored.combat_rules.TURN_SECONDS==45 and restored.bot_ai.BOT_THINK_SECONDS==1.5,
  "A recreated boss attempt restores its durable combat and AI snapshot after an admin save")
for x=0,5 do assert(restored.spawn_queues[x][1]==x+10) end
local legacy = {}
for x=1,5 do legacy[x]=original.spawn_queues[x] end
saved.queue_format,saved.spawn_queues=nil,legacy
restored.started=false
Battle.join({},restored,11)
check(restored.spawn_queues[0][1]==99 and restored.spawn_queues[1][1]==11
  and restored.spawn_queues[5][1]==15,
  "A legacy boss snapshot regenerates only the column omitted by old storage writers")
R.Balance.read=function() error("settings storage unavailable") end
check(not pcall(new_match),"A new admission fails before starting if its rules cannot be read")
print("server_combat_settings_test: " .. checks .. " passed")
