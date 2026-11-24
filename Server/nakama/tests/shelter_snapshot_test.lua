package.path = "Server/nakama/?.lua;Server/nakama/tests/?.lua;" .. package.path
local fixture = require("storage_fault_fixture").new()
fixture.install()
local nk = fixture.nk
local captured, account_reads, personal_batches = {}, 0, 0
nk.register_rpc = function(fn, name) captured[name] = fn end
nk.register_req_before = function() end
nk.register_req_after = function() end
nk.account_get_id = function(uid)
  account_reads = account_reads + 1
  return {user = {username = uid .. "-current"}}
end
local rate = require("modules.duel_api_rate_limit")
assert(rate.policy_for_rpc("duel_shelter_get") == "read")
rate.register_rpc = nk.register_rpc
require("modules.duel_lobby_rpc")
local call = assert(captured.duel_shelter_get)
local original_read = nk.storage_read
nk.storage_read = function(keys)
  if keys[1].user_id == "player" then
    personal_batches = personal_batches + 1
    assert(#keys == 3, "all personal gameplay rows must use one batch")
  end
  local rows = original_read(keys)
  local reversed = {}
  for i = #rows, 1, -1 do reversed[#reversed + 1] = rows[i] end
  return reversed
end

local ctx = {user_id = "player"}
local empty = call(ctx, {user_id = "another_account"})
assert(empty.ok and empty.username == "player-current" and empty.level == 1 and empty.xp == 0
  and empty.played == 0 and empty.resources.energy > 0 and empty.resources.ingots == 0
  and not empty.aura.active and not empty.workshop_ready_at)
assert(personal_batches == 1 and account_reads == 1)
local now = os.time()
fixture.put("duel_match3_progress", "player", "profile", {
  xp = 250, gold = 120, ingots = 9999, ore = 80, energy = 3, energy_updated_at = now,
  key_items = {miner_key = 2, dark_key = 3},
})
fixture.put("duel_match3_stats", "player", "summary", {
  played = 17, wins = 10, losses = 7, match_result_ids = {"a", "b", "c", "d", "e"},
})
fixture.put("duel_match3_character", "player", "sheet", {
  inventory = {"ingot_green", "ingot_blue"}, inventory_counts = {4, 2},
  workshop_slots = {{output_def_id = "helmet", ends_at = 0}, {},
    {output_def_id = "belt", ends_at = now + 240}},
})
local data = call(ctx)
assert(data.ok and data.played == 17 and data.wins == 10 and data.losses == 7 and data.xp == 250)
assert(data.resources.ok and data.resources.ingots == 6 and data.resources.energy == 3
  and data.resources.gold == 120 and data.resources.ore == 80 and data.resources.keys == 5)
assert(#data.workshop_ready_at == 2 and data.workshop_ready_at[1] == 0 and data.workshop_ready_at[2] == now + 240)
assert(personal_batches == 2 and account_reads == 2 and #fixture.writes == 0)
fixture.read_failure = true
assert(call(ctx).err == "server_error", "storage failures cannot produce a successful empty profile")
assert(call({}).err == "unauthorized")
print("PASS Shelter snapshot batches personal data, respects ownership and reads current wallet, workshop and XP")
