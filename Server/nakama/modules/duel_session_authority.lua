-- Nakama signs the server-issued login handle into both JWTs. The C# client
-- cannot replace it on refresh, and websocket hooks receive the signed vars
-- even on Nakama 3.37, where the socket ID is not the JWT ID.
local nk = require("nakama")
local M = {}

local COLLECTION, KEY = "duel_session_authority", "v1"
local HANDLE = "escape_login_v1"
local UUID = "^%x%x%x%x%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%x%x%x%x%x%x%x%x$"
local LINK_RESERVATION_MS = 15000

local function uuid(value)
  return type(value) == "string" and value:match(UUID) ~= nil
end

local function login_handle(vars)
  local handle = type(vars) == "table" and vars[HANDLE]
  if uuid(handle) then return handle end
end

-- Only a signed Nakama context may supply this identity. The compact socket
-- heartbeat also needs the handle for its atomic admission/presence query.
function M.signed_identity(ctx)
  local uid = ctx and ctx.user_id
  local handle = ctx and login_handle(ctx.vars)
  if not uuid(uid) or not handle then error({ "session_reauthentication_required", 16 }) end
  return uid, handle
end

-- Read-only predicate shared by the compact heartbeat and wait-list guard.
-- $1 is the authenticated Nakama user and $2 is the handle from its signed vars.
M.current_account_sql = [[
    SELECT u.id, (s.value->>'epoch')::numeric AS epoch
      FROM users u JOIN storage s ON s.user_id=u.id
     WHERE u.id=$1::uuid AND u.disable_time='epoch'::timestamptz
       AND s.collection='duel_session_authority' AND s.key='v1'
       AND s.value @> jsonb_build_object('revoked', false, 'handle', $2::text)
       AND jsonb_typeof(s.value->'epoch')='number'
       AND (s.value->>'epoch')::numeric >= 1
       AND trunc((s.value->>'epoch')::numeric)=(s.value->>'epoch')::numeric
       AND (s.value->>'method'='email'
            OR (s.value->>'method'='device' AND nullif(u.email,'') IS NULL))
]]

local current_epoch_sql = "SELECT epoch::text AS epoch FROM (" .. M.current_account_sql .. ") AS current_login"
function M.require_current_read(ctx)
  local uid, handle = M.signed_identity(ctx)
  local ok, rows = pcall(nk.sql_query, current_epoch_sql, {uid, handle})
  if not ok or type(rows) ~= "table" then error({"session_authority_unavailable", 14}) end
  if not rows[1] then error({"session_reauthentication_required", 16}) end
  local epoch = tonumber(rows[1].epoch)
  if not epoch then error({"session_authority_unavailable", 14}) end
  return epoch
end

local function read(uid)
  local rows = nk.storage_read({ { collection = COLLECTION, key = KEY, user_id = uid } })
  assert(type(rows) == "table", "session_authority_unavailable")
  local row = rows[1]
  if not row then return nil end
  local value = row.value
  assert(type(value) == "table" and type(value.epoch) == "number" and value.epoch >= 1
    and value.epoch == math.floor(value.epoch) and uuid(value.handle)
    and (value.method == "email" or value.method == "device")
    and type(value.revoked) == "boolean", "invalid_session_authority")
  return value, row.version
end

local function legacy_epoch(uid)
  local account = nk.account_get_id(uid)
  local metadata = account and account.user and account.user.metadata
  return math.max(0, math.floor(tonumber(metadata and metadata.session_epoch) or 0))
end

function M.epoch(uid)
  if type(uid) ~= "string" or uid == "" then return 0 end
  local value = read(uid)
  return value and value.epoch or legacy_epoch(uid)
end

local function write(uid, value, version)
  return pcall(nk.storage_write, { {
    collection = COLLECTION, key = KEY, user_id = uid, value = value,
    version = version or "*", permission_read = 0, permission_write = 0,
  } })
end

local function connected_sockets(uid)
  -- Nakama tracks each player's sockets on their notification stream.
  local ok, presences = pcall(nk.stream_user_list, { mode = 0, subject = uid }, true, true)
  if ok and type(presences) == "table" then return presences end
  return {}
end

local function disconnect(sockets)
  for _, presence in ipairs(sockets) do
    if uuid(presence.session_id) then pcall(nk.session_disconnect, presence.session_id) end
  end
end

function M.prepare_auth(payload)
  if type(payload) ~= "table" or type(payload.account) ~= "table" then return payload end
  if type(payload.account.vars) ~= "table" then payload.account.vars = {} end
  payload.account.vars[HANDLE] = nk.uuid_v4()
  return payload
end

local function has_email(uid)
  local ok, account = pcall(nk.account_get_id, uid)
  if not ok or not account then error({ "session_authority_unavailable", 14 }) end
  return type(account.email) == "string" and account.email ~= ""
end

function M.admit(ctx, method)
  local uid, handle = ctx.user_id, login_handle(ctx.vars)
  if not uuid(uid) or not handle or (method ~= "email" and method ~= "device") then return nil end
  local old_sockets
  for _ = 1, 8 do
    local current, version = read(uid)
    if method == "device" and (has_email(uid) or current and (current.method == "email"
      or (current.link_until_ms or 0) > nk.time())) then return nil end
    if current and current.handle == handle then
      if not current.revoked then
        if old_sockets then disconnect(old_sockets) end
        return current.epoch
      end
      return nil
    end
    local epoch = (current and current.epoch or legacy_epoch(uid)) + 1
    old_sockets = connected_sockets(uid)
    if write(uid, { epoch = epoch, handle = handle, method = method, revoked = false }, version) then
      if current then
        pcall(nk.notification_send, uid, "session_replaced", { session_epoch = epoch }, 10001, "", false)
      end
      disconnect(old_sockets)
      return epoch
    end
  end
  return nil
end

local function current_session(ctx)
  local uid, handle = M.signed_identity(ctx)
  local ok, current, version = pcall(read, uid)
  if not ok then error({ "session_authority_unavailable", 14 }) end
  if not current or current.revoked or current.handle ~= handle then
    error({ "session_reauthentication_required", 16 })
  end
  return current, version
end

function M.require_current(ctx)
  local current = current_session(ctx)
  if current.method == "device" and has_email(ctx.user_id) then
    error({ "session_reauthentication_required", 16 })
  end
  return current.epoch
end

function M.reserve_email_link(ctx)
  for _ = 1, 8 do
    local current, version = current_session(ctx)
    if current.method ~= "device" or has_email(ctx.user_id) then
      error({ "account_email_already_linked", 7 })
    end
    local now = nk.time()
    if (current.link_until_ms or 0) > now then error({ "account_email_link_in_progress", 9 }) end
    current.link_until_ms = now + LINK_RESERVATION_MS
    if write(ctx.user_id, current, version) then return end
  end
  error({ "session_authority_unavailable", 14 })
end

function M.revoke(ctx, completed_link)
  if not completed_link then M.require_current(ctx) end
  local uid, handle = ctx.user_id, login_handle(ctx.vars)
  if not uuid(uid) or not handle then error({ "session_reauthentication_required", 16 }) end
  local old_sockets
  for _ = 1, 8 do
    local ok, current, version = pcall(read, uid)
    if not ok then error({ "session_authority_unavailable", 14 }) end
    if not current or current.handle ~= handle then
      if completed_link then return false end -- A fresh email login already won.
      error({ "session_reauthentication_required", 16 })
    end
    if current.revoked then
      if old_sockets then disconnect(old_sockets) end
      return true
    end
    old_sockets = connected_sockets(uid)
    if write(uid, { epoch = current.epoch + 1, handle = handle, method = current.method, revoked = true }, version) then
      disconnect(old_sockets)
      return true
    end
  end
  error({ "session_authority_unavailable", 14 })
end

local function token_context(token)
  if type(token) ~= "string" or #token > 32768 then return nil end
  local body = token:match("^[%w_-]+%.([%w_-]+)%.[%w_-]+$")
  if not body then return nil end
  local ok, claims = pcall(function() return nk.json_decode(nk.base64url_decode(body)) end)
  if ok and type(claims) == "table" then return { user_id = claims.uid, vars = claims.vrs } end
end

function M.prepare_refresh(payload)
  -- Unverified claims only select a revocation record. Nakama still validates
  -- the original token's signature, purpose, expiry and session cache itself.
  local ctx = type(payload) == "table" and token_context(payload.token)
  M.require_current(ctx or nil)
  payload.vars = nil
  return payload
end

function M.prepare_logout(ctx, payload)
  M.require_current(ctx)
  if type(payload) ~= "table" or ((not payload.token or payload.token == "")
      and (not payload.refresh_token or payload.refresh_token == "")) then
    error({ "session_logout_tokens_required", 3 })
  end
  for _, field in ipairs({ "token", "refresh_token" }) do
    if payload[field] and payload[field] ~= "" then
      local token_ctx = token_context(payload[field])
      if not token_ctx or token_ctx.user_id ~= ctx.user_id or login_handle(token_ctx.vars) ~= login_handle(ctx.vars) then
        error({ "session_logout_tokens_mismatch", 3 })
      end
    end
  end
  M.revoke(ctx)
  return payload
end

return M
