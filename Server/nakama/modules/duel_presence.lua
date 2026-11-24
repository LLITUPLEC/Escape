local nk = require("nakama")
local loaded, Authority = pcall(require, "modules.duel_session_authority")
if not loaded then Authority = require("duel_session_authority") end
local M = {}
local TTL_MS = 20000
local COUNT_KEY = "escape:presence:count:v1"
local active_rows = [[ FROM (
  SELECT user_id FROM storage
  WHERE collection = 'duel_api_rate_limits' AND key = 'v1'
    AND value ? 'online_until_ms'
    AND (value->>'online_until_ms')::bigint > $1::bigint
  UNION
  SELECT user_id FROM escape_socket_heartbeat WHERE seen_ms > $1::bigint - 20000
) AS online]]

-- Heartbeats already commit the account's private rate budget. Store the
-- short-lived presence in that same CAS, shared by sockets, HTTP and all VMs.
function M.expiry(previous, rpc_name, now_ms)
  if rpc_name == "duel_online_ping_and_count" then return now_ms + TTL_MS end
  if rpc_name == "duel_online_leave" then return nil end
  if type(previous) == "number" and previous > now_ms then return previous end
end

function M.ensure_index()
  -- A database crash may discard presence and heartbeat pacing. Wallets,
  -- login authority, permissions and settlement receipts remain durable.
  nk.sql_exec([[CREATE UNLOGGED TABLE IF NOT EXISTS escape_socket_heartbeat (
    user_id uuid PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
    seen_ms bigint NOT NULL, next_ms bigint NOT NULL
  )]])
  nk.sql_exec([[CREATE INDEX IF NOT EXISTS escape_socket_heartbeat_seen
    ON escape_socket_heartbeat (seen_ms)]])
  -- This statement runs outside Nakama's migration transactions and leaves
  -- ordinary storage reads and writes available while the index is built.
  nk.sql_exec([[CREATE INDEX CONCURRENTLY IF NOT EXISTS escape_presence_until_ms
    ON storage (((value->>'online_until_ms')::bigint))
    WHERE collection = 'duel_api_rate_limits' AND key = 'v1' AND value ? 'online_until_ms']])
end

-- One database round trip on the regular socket path. The signed handle,
-- account ban, device/email transition, and epoch
-- are checked on every ping. This dedicated rate budget cannot be spent on
-- other RPCs. ON CONFLICT serializes concurrent sockets for the same player.
local heartbeat_sql = [[
  WITH account AS MATERIALIZED (
]] .. Authority.current_account_sql .. [[
  ), paced AS (
    INSERT INTO escape_socket_heartbeat AS h (user_id, seen_ms, next_ms)
      SELECT id, $3::bigint, $3::bigint+500 FROM account
    ON CONFLICT (user_id) DO UPDATE
      SET seen_ms=greatest(h.seen_ms, EXCLUDED.seen_ms),
          next_ms=greatest(h.next_ms, EXCLUDED.seen_ms)+500
      WHERE h.next_ms <= EXCLUDED.seen_ms+3500
    RETURNING user_id
  )
  SELECT a.epoch::text AS epoch, p.user_id IS NOT NULL AS admitted
    FROM account a LEFT JOIN paced p ON p.user_id=a.id
]]

function M.heartbeat(uid, signed_handle)
  local ok, rows = pcall(nk.sql_query, heartbeat_sql, {uid, signed_handle, nk.time()})
  if not ok then error({"session_authority_unavailable", 14}) end
  local row = rows[1]
  if not row then error({"session_reauthentication_required", 16}) end
  if row.admitted ~= true then error({"rate_limited: retry_after_seconds=1", 8}) end
  return tonumber(row.epoch)
end

function M.leave(uid)
  -- Keep the pacing budget across explicit leave/rejoin.
  nk.sql_exec("UPDATE escape_socket_heartbeat SET seen_ms=0 WHERE user_id=$1::uuid AND seen_ms<>0", {uid})
end

function M.count()
  local count = nk.localcache_get(COUNT_KEY)
  if count == nil then
    local rows = nk.sql_query("SELECT count(*) AS total" .. active_rows, {nk.time()})
    count = assert(tonumber(rows[1].total), "presence_count_unavailable")
    nk.localcache_put(COUNT_KEY, count, 1)
  end
  return count
end

function M.ids()
  local rows = nk.sql_query("SELECT user_id::text AS id" .. active_rows .. " ORDER BY user_id", {nk.time()})
  local ids = {}
  for _, row in ipairs(rows) do ids[#ids + 1] = row.id end
  return ids
end

return M
