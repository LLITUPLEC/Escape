-- Isolated regression for Nakama hooks and the durable login authority.
package.path = "Server/nakama/?.lua;" .. package.path

local before, after, hooks, rpcs = {}, {}, {}, {}
local accounts, storage, sockets, disconnected, claims = {}, {}, {}, {}, {}
local serial, revision, now = 1, 0, 100000
local fail_reads, lose_ack, interleave, reads = false, false, nil, 0
local auth_sql_reads, account_reads = 0, 0
local authority

local function uuid()
  serial = serial + 1
  return string.format("00000000-0000-4000-8000-%012d", serial)
end

local function copy(input)
  if type(input) ~= "table" then return input end
  local out = {}
  for key, value in pairs(input) do out[key] = copy(value) end
  return out
end

local function store_key(id) return table.concat({ id.collection, id.key, id.user_id }, "/") end
local function register(handlers)
  return function(fn, name)
    assert(not handlers[name], "duplicate hook " .. name)
    handlers[name] = fn
  end
end

local nk = {
  uuid_v4 = uuid,
  time = function() return now end,
  account_get_id = function(uid) account_reads = account_reads + 1; return copy(accounts[uid]) end,
  sql_query = function(query, args)
    if query:find("requires_email", 1, true) then return {{requires_email = args[1] == "registered-device"}} end
    assert(query:find(authority.current_account_sql, 1, true), "Unexpected session query")
    auth_sql_reads = auth_sql_reads + 1
    if fail_reads then error("database unavailable") end
    local uid, handle = unpack(args)
    local acc = accounts[uid]
    local row = storage[store_key({collection="duel_session_authority", key="v1", user_id=uid})]
    local session = row and row.value
    if acc and not acc.disabled and session and not session.revoked and session.handle == handle
        and (session.method == "email" or session.method == "device" and acc.email == "") then
      return {{epoch = tostring(session.epoch)}}
    end
    return {}
  end,
  json_encode = copy,
  json_decode = function(payload) return assert(claims[payload]) end,
  base64url_decode = function(payload) return payload end,
  logger_error = function() end,
  notification_send = function() end,
  stream_user_list = function(stream)
    assert(stream.mode == 0)
    return copy(sockets[stream.subject] or {})
  end,
  session_disconnect = function(id) disconnected[id] = true end,
  storage_read = function(ids)
    reads = reads + 1
    if fail_reads then error("storage unavailable") end
    local rows = {}
    for _, id in ipairs(ids) do
      local row = storage[store_key(id)]
      if row then rows[#rows + 1] = copy(row) end
    end
    return rows
  end,
  storage_write = function(writes)
    if interleave then
      local competing = interleave
      interleave = nil
      competing()
    end
    for _, write in ipairs(writes) do
      local key = store_key(write)
      local row = storage[key]
      assert(write.permission_read == 0 and write.permission_write == 0)
      assert(write.version == (row and row.version or "*"), "CAS conflict")
      revision = revision + 1
      storage[key] = { value = copy(write.value), version = tostring(revision) }
    end
    if lose_ack then lose_ack = false; error("acknowledgement lost") end
  end,
  register_req_before = register(before),
  register_req_after = register(after),
  register_rt_before = register(hooks),
  register_rt_after = function() end,
  register_rpc = register(rpcs),
}
package.loaded.nakama = nk
package.loaded["modules.duel_player_guidance"] = { new_account_write = function() return nil end }
require("modules.duel_session")
require("modules.duel_api_rate_guard")
require("modules.duel_account_guard")
require("modules.duel_storage_guard")
authority = require("modules.duel_session_authority")
local rate = require("modules.duel_api_rate_limit")
rate.register_rpc(function() return "called" end, "duel_fixture_write")
rate.register_transient_rpc(function() return "called" end, "duel_fixture_practice")
local menu_calls = 0
rate.register_rpc(function(ctx) menu_calls = menu_calls + 1; return ctx.escape_session_epoch end, "duel_shelter_get")

local function denied(fn, code)
  local ok, error_value = pcall(fn)
  assert(not ok and type(error_value) == "table" and error_value[2] == code,
    "expected a structured denial with code " .. code)
end

local function account(email, epoch)
  local id = uuid()
  accounts[id] = { email = email or "", user = { metadata = { session_epoch = tostring(epoch or 0) } } }
  return id
end

local function login(id, endpoint, args)
  local request = before[endpoint]({}, { account = args or {} })
  local ctx = { user_id = id, vars = copy(request.account.vars) }
  after[endpoint](ctx, { created = false }, request)
  return ctx
end

local function token(ctx, name)
  claims[name] = { uid = ctx.user_id, vrs = copy(ctx.vars) }
  return "header." .. name .. ".signature"
end

local id = account("owner@example.test", 7)
local old = login(id, "AuthenticateEmail")
local old_refresh = token(old, "oldRefresh")
assert(rpcs.duel_session_epoch_get(old, "{}").session_epoch == 8)
assert(rpcs.duel_session_claim(old, "{}").session_epoch == 8)
assert(before.SessionRefresh({}, { token = old_refresh }).token == old_refresh)
assert(authority.epoch(id) == 8)
print("PASS current restore, claim and refresh preserve the signed session epoch")

local old_socket = uuid()
sockets[id] = { { session_id = old_socket } }
local current = login(id, "AuthenticateEmail")
assert(disconnected[old_socket] and authority.epoch(id) == 9)
local current_refresh = token(current, "currentRefresh")
assert(rpcs.duel_fixture_write(current, "{}") == "called")
assert(rpcs.duel_fixture_practice(current, "{}") == "called")
local move = { match_data_send = { op_code = 1 } }
local menu_queries = auth_sql_reads
assert(rpcs.duel_shelter_get(current,"{}") == 9 and auth_sql_reads == menu_queries+1)
assert(hooks.MatchDataSend(current, move) == move)
assert(auth_sql_reads == menu_queries+2)
denied(function() rpcs.duel_shelter_get(old, "{}") end, 16)
assert(menu_calls == 1)
denied(function() rpcs.duel_fixture_write(old, "{}") end, 16)
denied(function() rpcs.duel_fixture_practice(old, "{}") end, 16)
denied(function() rpcs.duel_session_claim(old, "{}") end, 16)
denied(function() hooks.MatchDataSend(old, {}) end, 16)
denied(function() hooks.MatchmakerAdd(old, {}) end, 16)
denied(function() before.GetAccount(old) end, 16)
denied(function() before.ListNotifications(old, {}) end, 16)
denied(function() before.DeleteNotifications(old, {}) end, 16)
denied(function() before.UpdateAccount(old, { display_name = "Old session" }) end, 16)
denied(function() before.WriteStorageObjects(old, { objects = { { collection = "ordinary" } } }) end, 16)
denied(function() before.SessionRefresh({}, { token = old_refresh }) end, 16)
denied(function() before.SessionLogout(old, { refresh_token = old_refresh }) end, 16)
denied(function() rpcs.duel_session_claim({ user_id = id }, "{}") end, 16)
assert(rpcs.duel_session_epoch_get(current, "{}").session_epoch == 9)
print("PASS replacement is bound to the signed token across game RPC, realtime and native APIs")

for _ = 1, 46 do assert(hooks.MatchDataSend(current, move) == move) end
local before_limit, before_sql_limit = reads, auth_sql_reads
denied(function() hooks.MatchDataSend(current, move) end, 8)
assert(reads == before_limit and auth_sql_reads == before_sql_limit)
print("PASS excess match packets are throttled before reading durable authority")

local checked = before.SessionRefresh({}, { token = current_refresh, vars = { presentation = "compact" } })
assert(checked.token == current_refresh and checked.vars == nil)
assert(authority.epoch(id) == 9)
print("PASS refresh keeps signed vars and discards request replacements")

local auth = token(current, "currentAccess")
assert(before.SessionLogout(current, { token = auth, refresh_token = current_refresh }).token == auth)
assert(authority.epoch(id) == 10)
local restarted = assert(loadfile("Server/nakama/modules/duel_session_authority.lua"))()
denied(function() restarted.require_current(current) end, 16)
denied(function() rpcs.duel_shelter_get(current,"{}") end, 16)
denied(function() before.SessionRefresh({}, { token = current_refresh }) end, 16)
assert(restarted.epoch(id) == 10)
print("PASS logout revokes both token paths durably across Lua reload")

local uncertain_uid = account("second@example.test")
local first = login(uncertain_uid, "AuthenticateEmail")
local replaced_socket = uuid()
sockets[uncertain_uid] = { { session_id = replaced_socket } }
lose_ack = true
local second = login(uncertain_uid, "AuthenticateEmail")
assert(disconnected[replaced_socket] and authority.require_current(second) == 2)
denied(function() authority.require_current(first) end, 16)
local logout_socket = uuid()
sockets[uncertain_uid] = { { session_id = logout_socket } }
lose_ack = true
assert(authority.revoke(second) and disconnected[logout_socket])
denied(function() authority.require_current(second) end, 16)
print("PASS lost login and logout acknowledgements still disconnect the replaced sockets")

local guest_id = account()
local guest = login(guest_id, "AuthenticateDevice", { id = "unregistered-device" })
local prior_reads, prior_accounts, prior_queries = reads, account_reads, auth_sql_reads
assert(hooks.MatchDataSend(guest,move) == move and guest.escape_session_epoch == 1)
assert(reads == prior_reads and account_reads == prior_accounts and auth_sql_reads == prior_queries+1)
accounts[guest_id].disabled = true
denied(function() rpcs.duel_shelter_get(guest,"{}") end, 16)
accounts[guest_id].disabled = nil
print("PASS guest match input uses one durable query and the next menu read observes a ban immediately")
local credentials = { email = "guest@example.test", password = "local fixture credential" }
assert(before.LinkEmail(guest, credentials) == credentials)
denied(function() before.LinkEmail(guest, credentials) end, 9)
local parallel_guest = login(guest_id, "AuthenticateDevice", { id = "unregistered-device" })
denied(function() authority.require_current(parallel_guest) end, 16)
accounts[guest_id].email = credentials.email
denied(function() authority.require_current(guest) end, 16)
denied(function() rpcs.duel_shelter_get(guest, "{}") end, 16)
after.LinkEmail(guest)
local registered = login(guest_id, "AuthenticateEmail")
assert(authority.require_current(registered) == 3)
denied(function() before.LinkEmail(registered, credentials) end, 7)
denied(function() before.AuthenticateDevice({}, { create = false, account = { id = "registered-device" } }) end, 5)
denied(function() before.AuthenticateDevice({}, { create = true, account = { id = "registered-device" } }) end, 16)
denied(function() before.UnlinkEmail(registered, {}) end, 7)
print("PASS initial linking serializes changes and retires guest credentials before explicit email sign-in")

local failed_link_id = account()
local first_try = login(failed_link_id, "AuthenticateDevice", { id = "unregistered-device" })
before.LinkEmail(first_try, credentials)
now = now + 16000
assert(before.LinkEmail(first_try, credentials) == credentials)
print("PASS a failed first email link reservation expires for a retry")

local request = before.AuthenticateEmail({}, { account = {} })
local competing = { user_id = id, vars = copy(request.account.vars) }
interleave = function() login(id, "AuthenticateEmail") end
assert(authority.admit(competing, "email") == 12)
assert(authority.require_current(competing) == 12)
fail_reads = true
denied(function() rpcs.duel_shelter_get(competing, "{}") end, 14)
denied(function() hooks.MatchDataSend(guest, move) end, 14)
assert(menu_calls == 1)
print("PASS read and match guards fail closed during an authority query outage before game logic")
denied(function() rpcs.duel_fixture_practice(competing, "{}") end, 14)
denied(function() before.SessionRefresh({}, { token = token(competing, "outageRefresh") }) end, 14)
print("PASS concurrent successful logins serialize and authority outages fail closed")
