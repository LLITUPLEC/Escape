local Engine = dofile("Server/nakama/tests/global_boss_engine_fixture.lua")
local Rules = require("modules.duel_global_boss_rules")
local state = Engine.init_state({max_hp = 100}, {max_hp = 100, base_damage = 100, base_crit = 0})
state._boss_config = {
  adaptation_damage_percent = 10, adaptation_crit_percent = 2,
  scream_hp_percent = 25, scream_cooldown_turns = 4,
}
Rules.begin_turn(state)
local actor = state.stats[state.bot_user_id]
assert(math.abs(actor.base_damage - 110) < .0001 and math.abs(actor.base_crit - .02) < .0001)
assert(Rules.scream(state))
assert(state.stats.hero.hp == 75 and state.global_boss.next_scream_turn == 5)
print("PASS boss adaptation and scream use the frozen event parameters")

state._boss_config.scream_hp_percent = 0
state.global_boss.boss_own_turn = 5
state.global_boss.boss_turn_prepared = true
assert(Rules.scream(state))
assert(state.stats.hero.hp == 75)
print("PASS zero scream damage is a valid configured value")
state._boss_config.adaptation_damage_percent = 100
state.stats[state.bot_user_id].base_damage = 3500
for _ = 1, 60 do Rules.begin_turn(state) end
assert(state.stats[state.bot_user_id].base_damage == 1000000)
print("PASS configured boss growth stays within the client-safe damage limit")

local legacy = Engine.init_state({max_hp = 100}, {max_hp = 100, base_damage = 100, base_crit = 0})
Rules.begin_turn(legacy)
assert(math.abs(legacy.stats[legacy.bot_user_id].base_damage - 101) < .0001)
assert(Rules.scream(legacy))
assert(legacy.stats.hero.hp == 80)
print("PASS historical boss attempts keep the original rules")
