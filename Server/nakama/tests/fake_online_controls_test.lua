-- Real online-count/list and fake-name selection with protected settings storage.
package.path = "Server/nakama/?.lua;Server/nakama/modules/?.lua;Server/nakama/tests/?.lua;" .. package.path
local F = require("storage_fault_fixture").new()
F.install()
local accounts, names = {}, {}
for index, name in ipairs({"alice", "bob"}) do
  local uid = string.format("00000000-0000-4000-8000-%012d", index)
  local handle = string.format("00000000-0000-4000-8000-%012d", index + 2)
  accounts[name] = {user_id=uid, vars={escape_login_v1=handle}}
  names[uid] = name
  F.put("duel_session_authority", uid, "v1", {epoch=1, revoked=false, handle=handle, method="device"})
end
local authority = require("modules.duel_session_authority")
F.clock = 100 * 86400 + 12 * 3600
local original_time = os.time
os.time = function() return F.clock end
F.nk.account_get_id = function(uid) return {user={username=names[uid],metadata={session_epoch=1}}} end
F.nk.users_get_id = function(ids)
  local users={}
  for _,uid in ipairs(ids) do users[#users+1]={user_id=uid,username=names[uid]} end
  return users
end
local rpcs = {}
F.nk.register_rpc = function(fn, name) rpcs[name] = fn end
F.nk.time = function() return F.clock * 1000 end
F.nk.sql_exec = function(sql)
  assert(sql:find("UPDATE escape_socket_heartbeat", 1, true))
end
local cache = {}
F.nk.localcache_get = function(key)
  local v = cache[key]
  if v and v.expires > F.clock then return v.value end
end
F.nk.localcache_put = function(key, value, ttl) cache[key] = {value = value, expires = F.clock + ttl} end
F.nk.sql_query = function(query, args)
  if query:find(authority.current_account_sql,1,true) then
    local login = F.get("duel_session_authority",args[1],"v1")
    if login and not login.revoked and login.handle==args[2] then return {{epoch=tostring(login.epoch)}} end
    return {}
  end
  local ids = {}
  for _, row in pairs(F.db) do
    local until_ms = row.value.online_until_ms
    if row.collection == "duel_api_rate_limits" and until_ms and until_ms > args[1] then
      ids[#ids + 1] = {id = row.user_id}
    end
  end
  table.sort(ids, function(a, b) return a.id < b.id end)
  if query:find("count(*)", 1, true) then return {{total = #ids}} end
  assert(query:find("SELECT user_id::text AS id", 1, true)); return ids
end
local rate = require("modules.duel_api_rate_limit")
rate.require_current_read = rate.require_current
local admin = {game_entry=function() return "test-entry" end}
package.loaded["modules.duel_escape_admin"],package.loaded.duel_escape_admin=admin,admin
local Settings = require("modules.duel_server_settings")
local Fake = require("modules.duel_fake_online")
dofile("Server/nakama/modules/duel_online.lua")
local checks = 0
local function check(value,message)
  assert(value,message);checks=checks+1;print("PASS "..message)
end
local function ping(uid)
  F.clock = F.clock + 1
  return rpcs.duel_online_ping_and_count(accounts[uid],{})
end
local function list(uid) return rpcs.duel_online_list(accounts[uid],{}) end
check(ping("alice").fake_pad>0,"Default settings preserve the daytime synthetic population")
ping("bob")
local visible = list("alice")
check(visible.total==visible.real_total+visible.fake_pad and visible.fake_pad>0
  and #visible.online_ids==2,"Real list/count APIs share the enabled synthetic population while real IDs remain separate")
check(Settings.save("*",{["bots.enabled"]=false}),"Protected operator settings accept the master switch")
local count,players = ping("alice"),list("alice")
check(count.count==2 and count.fake_pad==0 and players.total==2 and players.fake_pad==0
  and #players.players==1 and players.players[1].username=="bob" and #players.online_ids==2,
  "Master off immediately removes synthetic counts and list entries while preserving real online players")
check(#Fake.build_players(Fake.slot(F.clock),4,{})==0 and #Fake.visible_pool_names(F.clock)==0,
  "Direct fake-player APIs cannot bypass a disabled master switch")
local _,version = Settings.read()
assert(Settings.save(version,{["bots.enabled"]=true,["bots.fake_online.enabled"]=false}))
check(ping("alice").fake_pad==0 and list("alice").fake_pad==0,
  "The independent fake-online switch removes synthetic population with other optional bots enabled")
for _,name in ipairs(Fake.arena_eligible_bot_names(F.clock)) do
  check(not Fake.is_online_pool_name(name),"Offline synthetic player names are excluded from new tournament bot names")
end
_,version=Settings.read()
assert(Settings.save(version,{["bots.fake_online.enabled"]=true}))
check(ping("alice").fake_pad>0 and #Fake.visible_pool_names(F.clock)>0,
  "Re-enabling fake online restores the existing deterministic daytime population")
local original_read=Settings.read
local reads=0
local denied={
  {["bots.enabled"]=true,["bots.fake_online.enabled"]=false},
  {["bots.enabled"]=false,["bots.fake_online.enabled"]=true},
}
Settings.read=function()reads=reads+1;return denied[(reads-1)%2+1]end
local enabled=Fake.enabled()
Settings.read=original_read
check(not enabled and reads==1,"Two individually denying configurations cannot combine into a permissive synthetic-online gate")
reads=0
Settings.read=function()
  reads=reads+1
  return {["bots.enabled"]=reads==1,["bots.fake_online.enabled"]=reads==1}
end
local coherent=list("alice")
Settings.read=original_read
check(reads==1 and coherent.fake_pad>0 and #coherent.players==1+coherent.fake_pad,
  "A settings change during an online list cannot split its synthetic count from its displayed names")
-- Reloading simulates independent runtime globals while the account store and
-- node-local short-lived count cache stay shared.
dofile("Server/nakama/modules/duel_online.lua")
check(ping("alice").real_count == 2 and #list("alice").online_ids == 2,
  "HTTP and socket pings of a single profile count once across Lua runtimes")
assert(rpcs.duel_online_leave(accounts.bob, {}).ok)
check(ping("alice").real_count == 1 and #list("alice").online_ids == 1, "Explicit leave clears shared presence")
F.clock = F.clock + 20
rate.consume(accounts.alice, "read")
check(#list("alice").online_ids == 0, "Ordinary RPCs do not renew expired gameplay presence")
os.time = original_time
print("fake_online_controls_test: "..checks.." passed")
