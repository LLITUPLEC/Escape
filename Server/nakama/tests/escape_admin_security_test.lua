package.path = "Server/nakama/?.lua;" .. package.path

local SYSTEM = "00000000-0000-0000-0000-000000000000"
local USER = "11111111-1111-4111-8111-111111111111"
local SOCKET = "22222222-2222-4222-8222-222222222222"
local REQUEST = "33333333-3333-4333-8333-333333333333"
local ctx = { execution_mode = "rpc" }
local storage, banned, deleted, revoked, query_count, fail_write = {}, {}, {}, {}, 0, false
local ban_delay = false
local body
local valid_user = true

local function clone(value)
  if type(value) ~= "table" then return value end
  local copy = {}
  for key, child in pairs(value) do copy[key] = clone(child) end
  return copy
end

local function storage_key(row)
  return table.concat({ row.user_id, row.collection, row.key }, "/")
end

local nk = {
  json_decode = function() return body end,
  json_encode = clone,
  sha256_hash = function(text) return text end,
  logger_warn = function() end,
  logger_error = function() end,
  sql_query = function(sql, params)
    if not params then return { { id = USER } } end
    query_count = query_count + 1
    if sql:find("escape_admin_game_entry", 1, true) then
      assert(params[1] == USER and params[2] == REQUEST and params[3] == SOCKET and params[4] == SYSTEM)
      return { { accepted = true } }
    end
    assert(params[1] == USER)
    return valid_user and { { id = USER, banned = false } } or {}
  end,
  sql_exec = function(sql)
    if sql == "SELECT pg_sleep(1.05)" then
      assert(#banned == 1)
      ban_delay = true
    else
      assert(sql:find("CREATE TABLE escape_admin_game_entry", 1, true))
    end
  end,
  storage_read = function(rows)
    local found = {}
    for _, obj in ipairs(rows) do
      local row = storage[storage_key(obj)]
      if row then found[#found + 1] = clone(row) end
    end
    return found
  end,
  storage_write = function(rows)
    if fail_write then fail_write = false; error("transient CAS conflict") end
    for _, row in ipairs(rows) do
      local stored = storage[storage_key(row)]
      assert(stored == nil and row.version == "*" or stored and row.version == stored.version, "bad CAS")
      assert(row.permission_read == 0 and row.permission_write == 0)
    end
    for _, row in ipairs(rows) do
      local value = clone(row)
      value.version = "written"
      storage[storage_key(row)] = value
    end
  end,
  users_ban_id = function(ids) banned[#banned + 1] = ids[1] end,
  session_logout = function(id) revoked[#revoked + 1] = id end,
  account_delete_id = function(id) deleted[#deleted + 1] = id end,
}
package.loaded.nakama = nk
local admin = require("modules.duel_escape_admin")
local Mail = require("modules.duel_mail")
admin.configure(function() return {
  item_safe = { name = "Тестовый предмет" },
  eq_t2_normal_helmet = { kind = "equipment", slot = "Helmet", tier = 2 },
  eq_t3_normal_helmet = { kind = "equipment", slot = "Helmet", tier = 3, name = "eq_t3_normal_helmet" },
  recipe_drop_t1_green_Helmet = { kind = "recipe" },
  relic_bastion_gold = { kind = "equipment", slot = "Relic", tier = 1 },
} end)

local function call(request, context)
  body = request
  return admin.rpc(context or ctx, "{}")
end

for _, unauthenticated in ipairs({
  {}, { execution_mode = "rpc", user_id = USER }, { execution_mode = "rpc", session_id = SOCKET },
}) do
  local ok, err = pcall(call, { action = "delete", user_id = USER }, unauthenticated)
  assert(not ok and err[2] == 16)
end
assert(query_count == 0 and #deleted == 0)
assert(call({ action = "delete", user_id = SYSTEM }).err == "bad_user")
assert(call({ action = "delete", user_id = "not-an-id" }).err == "bad_user")
assert(call({ action = "players", status = "online", page = 0 }).err == "bad_filter")
assert(call({ action = "logs", date = "2026-02-29" }).err == "bad_filter")
local names = {}
for _, entry in ipairs(call({ action = "catalog" }).items) do names[entry.id] = entry.name end
assert(names.item_safe == "Тестовый предмет")
assert(names.eq_t2_normal_helmet == "Каска шахтёра · ТИР-2")
assert(names.eq_t3_normal_helmet == "Каска шахтёра · ТИР-3")
assert(names.recipe_drop_t1_green_Helmet == "Рецепт «Каска шахтёра»")
assert(names.relic_bastion_gold == "Печать бастиона IV")
print("PASS only private RPC context can access admin actions and filters are validated")

body = { entry_id = REQUEST, user_id = SYSTEM, email = "spoof@example.test" }
assert(admin.game_entry({ user_id = USER }, "body") == nil)
assert(admin.game_entry({ user_id = USER, session_id = SOCKET }, "{}") == nil and query_count == 0)
assert(admin.game_entry({ user_id = USER, session_id = SOCKET }, "body") == REQUEST and query_count == 1)
print("PASS entry recording derives identity from the authenticated WebSocket")

local request = { action = "grant", user_id = USER, request_id = REQUEST, attachments = {
  { type = "resource", id = "gold", amount = 999999 },
  { type = "item", id = "item_safe", amount = 4 },
} }
local out_of_bounds = clone(request)
out_of_bounds.attachments[1].amount = 1000000
assert(call(out_of_bounds).err == "bad_attachments" and next(storage) == nil)
local item_out_of_bounds = clone(request)
item_out_of_bounds.attachments[2].amount = 10000
assert(call(item_out_of_bounds).err == "bad_attachments" and next(storage) == nil)
local item_missing = clone(request)
item_missing.attachments[2].id = "missing"
assert(call(item_missing).err == "unknown_item" and next(storage) == nil)
fail_write = true
assert(call(request).ok and call(request).ok)
local inbox = Mail.get(USER)
assert(inbox.unread_count == 1 and inbox.messages[1].title == "Приз от команды ProKrust-Game"
  and inbox.messages[1].attachments[1].amount == 999999
  and inbox.messages[1].attachments[2].def_id == "item_safe")
local changed = clone(request)
changed.attachments[1].amount = 4
assert(call(changed).err == "request_id_reused")
storage[USER .. "/duel_mail/admin-prize:" .. REQUEST] = nil
assert(call(request).ok)
assert(Mail.get(USER).messages == nil)
print("PASS prize is materialized in the existing mailbox once and replay survives pruning")

assert(call({ action = "ban", user_id = USER }).ok and ban_delay and #banned == 2 and banned[1] == USER and banned[2] == USER)
admin.bootstrap()
assert(#revoked == 1 and revoked[1] == USER)
assert(call({ action = "delete", user_id = USER }).ok and deleted[1] == USER)
valid_user = false
assert(call({ action = "delete", user_id = USER }).ok and #deleted == 1)
assert(call({ action = "ban", user_id = USER }).err == "user_not_found")
print("PASS account operations invoke scoped native Nakama APIs")

local defaults=call({action="settings_get"})
assert(defaults.ok and defaults.version=="*" and #defaults.sections>0)
local changes={["arena.ore.500.entry"]=725,["bots.ore.sf"]=1,["bots.ore.final"]=2,["boss.gold"]=2400}
body={action="settings_save",version=defaults.version,changes=changes}
assert(not pcall(admin.rpc,{execution_mode="rpc",user_id=USER},"{}"))
assert(call({action="settings_save",version="*",changes={["bots.ore.final"]=3}}).err=="bad_settings")
assert(call({action="settings_save",version="*",changes={["process.restart"]=1}}).err=="bad_settings")
assert(call({action="settings_save",version="*",changes={["arena.bot_fill_seconds_min"]=30}}).err=="bad_bot_fill_interval")
local saved=call({action="settings_save",version="*",changes=changes})
assert(saved.ok and saved.version~="*")
assert(call({action="settings_save",version="*",changes=changes}).err=="settings_conflict")
local effective={}
for _, section in ipairs(saved.sections) do
  for _, spec in ipairs(section.fields) do effective[spec.key]=spec.value end
end
for key,value in pairs(changes) do assert(effective[key]==value) end
print("PASS live settings require private authorization, reject unsupported values and persist with version checks")
