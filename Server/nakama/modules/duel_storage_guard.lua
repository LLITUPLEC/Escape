-- Runtime storage writes bypass client request hooks. Reserve game state for
-- server code, including the very first create (permissions alone cannot do it).
local nk = require("nakama")
local auth_ok, Authority = pcall(require, "modules.duel_session_authority")
if not auth_ok then Authority = require("duel_session_authority") end

local function server_collection(collection)
  if type(collection) ~= "string" then return false end
  return string.sub(collection, 1, 5) == "duel_"
      or string.sub(collection, 1, 6) == "arena_"
end

local function guard_objects(payload, field)
  if type(payload) ~= "table" or type(payload[field]) ~= "table" then
    return nil
  end
  for _, object in pairs(payload[field]) do
    if type(object) ~= "table" or type(object.collection) ~= "string"
        or server_collection(object.collection) then
      -- Reject the entire batch, so a protected mutation is never hidden among
      -- unrelated client objects. Do not trust user IDs, versions or permissions.
      return nil
    end
  end
  return payload
end

nk.register_req_before(function(ctx, payload)
  local permitted = guard_objects(payload, "objects")
  if permitted then Authority.require_current(ctx) end
  return permitted
end, "WriteStorageObjects")

nk.register_req_before(function(ctx, payload)
  local permitted = guard_objects(payload, "object_ids")
  if permitted then Authority.require_current(ctx) end
  return permitted
end, "DeleteStorageObjects")

return { is_server_collection = server_collection }
