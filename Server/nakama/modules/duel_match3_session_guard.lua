-- Match epochs preserve reconnect semantics. The API and realtime hooks also
-- require the actual signed login handle before they dispatch client input.
local auth_ok, Authority = pcall(require, "modules.duel_session_authority")
if not auth_ok then Authority = require("duel_session_authority") end

return function(deps)
  local nk = deps.nk

  local G = {}

  function G.read_metadata_epoch(user_id)
    return Authority.epoch(user_id)
  end

  local function parse_client_epoch_from_payload(payload)
    if payload == nil or payload == "" then
      return nil
    end
    local ok, p = pcall(nk.json_decode, payload)
    if not ok or type(p) ~= "table" then
      return nil
    end
    if p.session_epoch == nil then
      return nil
    end
    return tonumber(p.session_epoch)
  end

  function G.assert_client_epoch_matches(user_id, payload)
    local client_e = parse_client_epoch_from_payload(payload)
    if client_e == nil then
      return false, "session_epoch_required"
    end
    local ok, server_e = pcall(G.read_metadata_epoch, user_id)
    if not ok then return false, "session_authority_unavailable" end
    if client_e ~= server_e then
      return false, "session_stale"
    end
    return true, nil
  end

  function G.is_epoch_stale_for_match(user_id, match_snapshot_epoch)
    local snap = tonumber(match_snapshot_epoch) or 0
    local ok, current = pcall(G.read_metadata_epoch, user_id)
    return not ok or current > snap
  end

  -- Settlement distinguishes proven revocation from a failed authority read.
  -- Throwing here preserves the pending result and its idempotency key.
  function G.is_epoch_stale_for_reward(user_id, match_snapshot_epoch)
    local current=G.read_metadata_epoch(user_id)
    assert(type(current)=="number","session_authority_unavailable")
    return current>(tonumber(match_snapshot_epoch) or 0)
  end

  return G
end
