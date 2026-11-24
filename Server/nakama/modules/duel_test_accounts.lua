local nk = require("nakama")
local M = {}

local SYSTEM = "00000000-0000-0000-0000-000000000000"
local COLLECTION = "duel_match3_cheat_whitelist"
local KEY = "verified_v2"
local MAX_ACCOUNTS = 2

local function email(value)
  if type(value) ~= "string" or #value > 254 then return nil end
  return value:match("^[^%s@,]+@[^%s@,]+$") and value:lower() or nil
end

local function user_id(value)
  if type(value) ~= "string" or #value ~= 36 then return nil end
  if not value:match("^%x%x%x%x%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%x%x%x%x%x%x%x%x$") then return nil end
  return value ~= SYSTEM and value:lower() or nil
end

local function record_id()
  return {collection = COLLECTION, key = KEY, user_id = SYSTEM}
end

local function normalize(value)
  if type(value) ~= "table" or value.schema ~= 2 or type(value.accounts) ~= "table" then return nil end
  for key in pairs(value) do if key ~= "schema" and key ~= "accounts" then return nil end end
  local count = 0
  for index in pairs(value.accounts) do
    if type(index) ~= "number" or index < 1 or index > MAX_ACCOUNTS or index % 1 ~= 0 then return nil end
    count = count + 1
  end

  local accounts, seen_emails, seen_users = {}, {}, {}
  for index = 1, count do
    local entry = value.accounts[index]
    if type(entry) ~= "table" then return nil end
    for key in pairs(entry) do if key ~= "email" and key ~= "user_id" then return nil end end
    local address, uid = email(entry.email), user_id(entry.user_id)
    if not address or seen_emails[address] or (entry.user_id ~= nil and not uid) or (uid and seen_users[uid]) then return nil end
    seen_emails[address] = true
    if uid then seen_users[uid] = true end
    accounts[index] = {email = address, user_id = uid}
  end
  return {schema = 2, accounts = accounts}
end

function M.seed(encoded)
  if type(encoded) ~= "string" or encoded == "" then return end
  local ok, value = pcall(nk.json_decode, encoded)
  local config = ok and normalize(value)
  if not config then
    nk.logger_warn("Test accounts: invalid private configuration")
    return
  end
  local id = record_id()
  local read_ok, rows = pcall(nk.storage_read, {id})
  if not read_ok or type(rows) ~= "table" then
    nk.logger_warn("Test accounts: storage read failed")
    return
  end
  if #rows > 0 then return end
  id.value, id.version, id.permission_read, id.permission_write = config, "*", 0, 0
  if not pcall(nk.storage_write, {id}) then
    read_ok, rows = pcall(nk.storage_read, {record_id()})
    if not read_ok or type(rows) ~= "table" or #rows == 0 then
      nk.logger_warn("Test accounts: storage initialization failed")
    end
  end
end

local function read_accounts()
  local ok, rows = pcall(nk.storage_read, {record_id()})
  if not ok or type(rows) ~= "table" then return nil end
  if not next(rows) then return {} end
  local row = rows[1]
  if type(row) ~= "table" or rows[2] or row.permission_read ~= 0 or row.permission_write ~= 0 then return nil end
  local value = row.value
  if type(value) == "string" then
    ok, value = pcall(nk.json_decode, value)
    if not ok then return nil end
  end
  local config = normalize(value)
  return config and config.accounts
end

-- Only absence from a successfully read private list is remembered. A socket
-- which might receive private data still needs a fresh list and account check.
function M.remember_unlisted(state, joining)
  if not next(joining) then return false end
  local entries = read_accounts()
  local listed = {}
  for _, entry in ipairs(entries or {}) do
    if entry.user_id then listed[entry.user_id] = true end
  end
  local negatives = state.unlisted_test_sessions or {}
  local changed = false
  for _, p in ipairs(joining) do
    local sid
    if entries and not listed[p.user_id] and type(p.session_id) == "string" and p.session_id ~= "" then
      sid = p.session_id
    end
    if negatives[p.user_id] ~= sid then changed = true end
    negatives[p.user_id] = sid
  end
  state.unlisted_test_sessions = next(negatives) and negatives or nil
  return changed
end

function M.allowed_users(participants, unlisted_sessions)
  local allowed = {}
  if unlisted_sessions then
    local candidates = {}
    for uid, p in pairs(participants) do
      if not unlisted_sessions[uid] or unlisted_sessions[uid] ~= p.session_id then
        candidates[uid] = p
      end
    end
    participants = candidates
  end
  if not next(participants) then return allowed end
  for _, entry in ipairs(read_accounts() or {}) do
    local uid = entry.user_id
    if uid and participants[uid] then
      local found, account = pcall(nk.account_get_id, uid)
      if found and type(account) == "table" and not account.disable_time and email(account.email) == entry.email then
        allowed[uid] = true
      end
    end
  end
  return allowed
end

-- Stored RPC/room replies may outlive a tester grant. Preserve the acknowledged
-- move and its animation while removing the two private fields on redelivery.
local function public_board(msg)
  msg.cheatRows, msg.canUseTestBoost = {}, nil
  return nk.json_encode(msg)
end

function M.redact_board(encoded_board)
  return public_board(nk.json_decode(encoded_board))
end

function M.revalidate_board(uid, encoded_board)
  local msg = nk.json_decode(encoded_board)
  if msg.canUseTestBoost or next(msg.cheatRows or {}) then
    if not M.allowed_users({[uid]=true})[uid] then return public_board(msg) end
  end
  return encoded_board
end

return M
