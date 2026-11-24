local system = "00000000-0000-0000-0000-000000000000"
local tester = "11111111-1111-4111-8111-111111111111"
local second = "22222222-2222-4222-8222-222222222222"
local outsider = "33333333-3333-4333-8333-333333333333"
local accounts = {
  [tester] = {email = "Tester@example.com"},
  [second] = {email = "second@example.com"},
  [outsider] = {email = "tester@example.com"},
}
local pin = {email = "tester@example.com", user_id = tester}
local pin2 = {email = "second@example.com", user_id = second}
local row, seed, reads, writes, storage_error = nil, nil, 0, 0, false
local function config(...)
  return {schema = 2, accounts = {...}}
end
local function install(value)
  row = {value = value, permission_read = 0, permission_write = 0}
end
local nk = {
  json_decode = function() return seed end,
  json_encode = function(value) return value end,
  logger_warn = function() end,
  account_get_id = function(uid) return assert(accounts[uid]) end,
  storage_read = function(ids)
    assert(#ids == 1 and ids[1].collection == "duel_match3_cheat_whitelist"
      and ids[1].key == "verified_v2" and ids[1].user_id == system)
    reads = reads + 1
    if storage_error then error("offline") end
    return {row}
  end,
  storage_write = function(rows)
    local write = rows[1]
    assert(not row and write.user_id == system and write.key == "verified_v2"
      and write.version == "*" and write.permission_read == 0 and write.permission_write == 0)
    writes = writes + 1
    install(write.value)
  end,
}
package.loaded.nakama = nk
local TestAccounts = dofile("Server/nakama/modules/duel_test_accounts.lua")
local function can_assist(uid)
  return TestAccounts.allowed_users({[uid] = true})[uid] == true
end

assert(not can_assist(tester))
seed = config({email = pin.email})
TestAccounts.seed("reserved")
assert(writes == 1 and not can_assist(tester))
seed = config(pin)
TestAccounts.seed("must not replace an existing record")
assert(writes == 1 and not can_assist(tester))
install({emails = {pin.email}, user_ids = {tester}})
assert(not can_assist(tester))
install(config(pin, pin2))
assert(can_assist(tester) and can_assist(second) and not can_assist(outsider))
print("PASS verified UUID and email pairs only, with create-only provisioning")

local before = reads
local allowed = TestAccounts.allowed_users({[tester] = true, [outsider] = true})
assert(allowed[tester] and not allowed[second] and not allowed[outsider] and reads == before + 1)
print("PASS only attending verified accounts are selected from one read")

install(config(pin, pin2, {email = "third@example.com", user_id = outsider}))
assert(not can_assist(tester))
install(config(pin, {email = "different@example.com", user_id = tester}))
assert(not can_assist(tester))
install(config(pin, {email = "TESTER@example.com", user_id = second}))
assert(not can_assist(tester))
install(config(pin))
row.permission_read = 2
assert(not can_assist(tester))
install(config(pin))
accounts[tester].disable_time = 10
assert(not can_assist(tester))
accounts[tester].disable_time, accounts[tester].email = nil, "different@example.com"
assert(not can_assist(tester))
accounts[tester].email = pin.email
storage_error = true
assert(not can_assist(tester))
storage_error = false
print("PASS cap, invalid records, bans, changed email and outages all fail closed")

local file = assert(io.open("Server/nakama/modules/duel_match3.lua", "r"))
local source = file:read("*a")
file:close()
local env = setmetatable({
  nk = nk, CFG = {OP_TEST_BOOST_STATS = 19, OP_BOARD_SYNC = 10},
  Runtime = {
    TestAccounts = TestAccounts, arena_mirror_commit = function() end,
    Presence = {is_current = function(state, presence)
      return state.presences[presence.user_id] == presence
    end},
  },
  send_reject = function(dispatcher, _, reason) dispatcher.rejected = reason end,
  make_sync_msg = function(_, _, _, _, rows) return {cheatRows = rows} end,
}, {__index = _G})
local block = assert(loadstring(assert(source:match("(function Runtime%.apply_test_boost.-)function normalize_mine_unlocked"))))
setfenv(block, env)()
local sync = assert(loadstring(assert(source:match("(function Runtime%.send_board_sync.-)local function send_reject")) .. " return broadcast_sync"))
local broadcast = setfenv(sync, env)()
local sender, opponent = {user_id = tester}, {user_id = outsider}
local modes = {
  {mode = "pve"}, {mode = "pvp"}, {mode = "pvp", pvp_pro = true},
  {mode = "pve", arena_mirror = {}}, {mode = "pvp", arena_mirror = {}},
  {mode = "pvp", pvp_race = true}, {mode = "pve", pvp_race = true},
  {mode = "pvp", friendly_match = true}, {mode = "pvp", pvp_race = true, friendly_match = true},
  {mode = "pve", global_boss = {practice = true}}, {mode = "pve", global_boss = {}},
}
local packets, presences = {}, {[tester] = sender, [outsider] = opponent}
local dispatcher = {}
dispatcher.broadcast_message = function(op, payload, recipients)
  for _, presence in pairs(recipients or presences) do packets[presence.user_id] = {op = op, payload = payload} end
end
for _, state in ipairs(modes) do
  local actor = {base_damage = 8, base_crit = 0.1, mana = 75}
  state.started, state.cheat_rows, state.presences = true, {7, 8}, presences
  state.stats = {[tester] = actor, [outsider] = {base_damage = 5}}
  broadcast(dispatcher, state)
  assert(packets[tester].payload.canUseTestBoost and #packets[tester].payload.cheatRows == 2)
  assert(not packets[outsider].payload.canUseTestBoost and #packets[outsider].payload.cheatRows == 0)
  env.Runtime.send_board_sync(dispatcher, state, {[tester] = sender})
  assert(packets[tester].payload.canUseTestBoost)
  local persisted = false
  local function save(damage, crit)
    persisted = damage == 108 and math.abs(crit - 0.3) < 1e-9
    return persisted
  end
  env.Runtime.apply_test_boost(dispatcher, state, sender, state.global_boss and save)
  assert(persisted == (state.global_boss ~= nil))
  assert(packets[tester].op == 19 and actor.base_damage == 108 and actor.mana == 75)
  assert(packets[outsider].op == 19 and packets[outsider].payload.userId == tester and not packets[outsider].payload.cheatRows)
  env.Runtime.apply_test_boost(dispatcher, state, opponent)
  assert(dispatcher.rejected == "test_boost_forbidden" and state.stats[outsider].base_damage == 5)
end
print("PASS all server battle modes expose assistance privately and synchronize changed stats")

local state = modes[2]
install(config())
broadcast(dispatcher, state)
assert(not packets[tester].payload.canUseTestBoost and #packets[tester].payload.cheatRows == 0)
env.Runtime.apply_test_boost(dispatcher, state, sender, function() error("must not write") end)
assert(dispatcher.rejected == "test_boost_forbidden" and state.stats[tester].base_damage == 108)
print("PASS preview and boost check revocation in the current match")

local unlisted = {user_id=outsider,session_id="first"}
local replacement = {user_id=outsider,session_id="replacement"}
local test_presence = {user_id=tester,session_id="tester"}
local pair = {started=true, stats={[outsider]={base_damage=0}}, cheat_rows={8,9},
  presences={[outsider]=unlisted, [tester]=test_presence}}
local both = {unlisted, test_presence}
install(config(pin))
TestAccounts.remember_unlisted(pair, both)
assert(pair.unlisted_test_sessions[outsider]=="first" and not pair.unlisted_test_sessions[tester])
before=reads
for i=1,20 do env.Runtime.send_board_sync(dispatcher,pair,{[outsider]=unlisted}) end
assert(reads==before and not packets[outsider].payload.canUseTestBoost)
broadcast(dispatcher,pair)
assert(reads==before+1 and #packets[outsider].payload.cheatRows==0 and #packets[tester].payload.cheatRows==2)
local outsider_pin = {email=accounts[outsider].email,user_id=outsider}
install(config(outsider_pin))
before=reads
env.Runtime.apply_test_boost(dispatcher,pair,unlisted)
assert(reads==before+1 and pair.stats[outsider].base_damage==100)
assert(not pair.unlisted_test_sessions[outsider])
env.Runtime.send_board_sync(dispatcher,pair,{[outsider]=unlisted})
assert(packets[outsider].payload.canUseTestBoost)
print("PASS ordinary board updates skip storage while a newly authorized boost still verifies the account")

install(config())
TestAccounts.remember_unlisted(pair,{unlisted})
install(config(outsider_pin))
pair.presences[outsider]=replacement
TestAccounts.remember_unlisted(pair,{replacement})
assert(not pair.unlisted_test_sessions or not pair.unlisted_test_sessions[outsider])
before=reads
env.Runtime.apply_test_boost(dispatcher,pair,unlisted)
assert(dispatcher.rejected=="test_boost_unavailable" and reads==before and pair.stats[outsider].base_damage==100)
env.Runtime.send_board_sync(dispatcher,pair,{[outsider]=replacement})
assert(packets[outsider].payload.canUseTestBoost and reads==before+1)
accounts[outsider].disable_time=10
env.Runtime.send_board_sync(dispatcher,pair,{[outsider]=replacement})
assert(not packets[outsider].payload.canUseTestBoost and #packets[outsider].payload.cheatRows==0)
accounts[outsider].disable_time=nil
storage_error=true
TestAccounts.remember_unlisted(pair,{replacement})
env.Runtime.send_board_sync(dispatcher,pair,{[outsider]=replacement})
assert(not packets[outsider].payload.canUseTestBoost)
storage_error=false
env.Runtime.send_board_sync(dispatcher,pair,{[outsider]=replacement})
assert(packets[outsider].payload.canUseTestBoost)
print("PASS socket replacement, disablement and a failed membership read cannot preserve or grant private access")
