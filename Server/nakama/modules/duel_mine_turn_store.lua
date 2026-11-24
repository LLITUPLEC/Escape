-- One private, versioned battle per miner. Old client IDs still name Nakama rooms.
local nk = require("nakama")
local M = { collection = "duel_mine_turn", key = "v1" }

function M.is_id(mid)
  return type(mid) == "string" and mid:sub(1, 10) == "mine-turn:"
end

function M.read(uid)
  local rows = nk.storage_read({{collection=M.collection, key=M.key, user_id=uid}})
  local row = rows[1]
  if row then return row.value, row.version end
end

function M.write(uid, value, version)
  local ack = nk.storage_write({{collection=M.collection, key=M.key, user_id=uid,
    value=value, version=version or "*", permission_read=0, permission_write=0}})
  return assert(ack[1].version)
end

-- Return the same existence contract as nk.match_get to existing recovery/GC.
function M.probe(mid, uid)
  if not M.is_id(mid) then return nk.match_get(mid) end
  local run = M.read(uid)
  if run and run.match_id == mid and not run.terminal then return {match_id=mid} end
end

return M
