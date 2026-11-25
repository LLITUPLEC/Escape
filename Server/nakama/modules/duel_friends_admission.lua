-- Serialize tournament admission with friend-invitation creation and acceptance.
local nk = require("nakama")
local ok_lifecycle, Lifecycle = pcall(require, "modules.duel_match3_lifecycle")
if not ok_lifecycle then Lifecycle = require("duel_match3_lifecycle") end
local M = {}
local COLLECTION = "duel_friends_race"
local KEY = "admission"

function M.read(uid)
  local rows = nk.storage_read({{user_id = uid, collection = COLLECTION, key = KEY}})
  local row = rows and rows[1]
  if not row then return {}, "*" end
  local value = row.value
  if type(value) == "string" then value = nk.json_decode(value) end
  return value, row.version
end

local function write(uid, value, version)
  return {user_id = uid, collection = COLLECTION, key = KEY, value = value, version = version,
    permission_read = 0, permission_write = 0}
end

function M.busy(uid, state)
  if state.match_id then
    return nk.match_get(state.match_id) ~= nil and Lifecycle.lookup(uid, state.match_id) == nil
  end
  return (tonumber(state.claim_until) or 0) > os.time()
end

function M.prepare_arena_join(uid, writes)
  local state, version = M.read(uid)
  if M.busy(uid, state) then return false end
  local generation = nk.uuid_v4()
  writes[#writes + 1] = write(uid, {arena_generation = generation, revision = generation}, version)
  return true
end

function M.stale(invite, sender, recipient)
  return invite.from_arena_generation ~= sender.arena_generation
    or invite.to_arena_generation ~= recipient.arena_generation
end

function M.transact_pair(from_id, to_id, change)
  for attempt = 1, 12 do
    local sender, from_version = M.read(from_id)
    local recipient, to_version = M.read(to_id)
    local writes = {}
    local changed, result = change(sender, recipient, writes)
    if not changed then return false, result end
    local revision = nk.uuid_v4()
    sender.revision, recipient.revision = revision, revision
    writes[#writes + 1] = write(from_id, sender, from_version)
    writes[#writes + 1] = write(to_id, recipient, to_version)
    local ok, err = pcall(nk.storage_write, writes)
    if ok then return true, result end
    if attempt == 12 or not tostring(err):lower():find("version", 1, true) then error(err) end
  end
end

return M
