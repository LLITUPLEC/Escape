local nk = require("nakama")
local auth_ok, Authority = pcall(require, "modules.duel_session_authority")
if not auth_ok then Authority = require("duel_session_authority") end

-- Renaming must pass the game's validation and price checks in duel_nickname_change.
-- Runtime account_update_id does not invoke this client request hook.
nk.register_req_before(function(ctx, payload)
  if type(payload) ~= "table" then return nil end
  if payload.username ~= nil and payload.username ~= "" then return nil end
  Authority.require_current(ctx)
  return payload
end, "UpdateAccount")
