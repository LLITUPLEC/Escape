-- In Nakama 3.37 a new match VM requires its named handler. Each RPC
-- runtime also executes the lobby bootstrap. Both must use the same rules.
package.path = "Server/nakama/?.lua;" .. package.path
local handlers, once = {}, 0
package.preload.nakama = function()
  return {
    register_rpc = function(callback, name)
      assert(type(callback) == "function" and not handlers[name], "duplicate callback: " .. name)
      handlers[name] = callback
    end,
    register_req_before = function() end,
    register_req_after = function() end,
    run_once = function() once = once + 1 end,
  }
end
local game = require("modules.duel_match3")
for _, name in ipairs({"match_init", "match_join_attempt", "match_join", "match_leave",
  "match_loop", "match_terminate", "match_signal"}) do
  assert(type(game[name]) == "function", name)
end
assert(once == 0 and not handlers.duel_shelter_get and not handlers.duel_character_get)
local optional = {"duel_match3_economy_rpc", "duel_match3_inventory_rpc", "duel_daily",
  "duel_escape_admin", "duel_storage_maintenance", "duel_global_boss", "duel_global_boss_battle",
  "duel_match3_race_api", "arena_tournament"}
for _, name in ipairs(optional) do assert(not package.loaded["modules."..name], name) end
print("PASS default match loads callbacks without the lobby, tournament or boss engines")

-- No DB setup is needed to construct the API for a boss when that mode asks for it.
assert(type(game._global_boss_api.bind_state) == "function")
assert(package.loaded["modules.duel_global_boss"] and not package.loaded["modules.arena_tournament"])
print("PASS first boss use initializes its canonical implementation independently of the arena")

require("modules.duel_lobby_rpc")
for _, name in ipairs({"duel_shelter_get", "duel_escape_admin", "duel_character_get",
  "duel_workshop_craft_start", "duel_character_inventory_slot_buy", "duel_match3_race_enter",
  "duel_global_boss_practice", "duel_daily_claim", "duel_arena_queue_join", "duel_match3_recover"}) do
  assert(type(handlers[name]) == "function", name)
end
assert(once == 1 and package.loaded["modules.arena_tournament"])
print("PASS the RPC bootstrap registers each API and the one-time initialization")
