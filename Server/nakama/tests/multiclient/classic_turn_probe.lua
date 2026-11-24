-- Loaded into an isolated QA match VM by classic_turn_probe.py only.
local P = {}
local function pack(...) return {n = select("#", ...), ...} end

function P.enable(nk)
  if P.enabled then return end
  P.enabled = true
  -- Time actual database-facing Nakama calls, including session authority.
  -- Preserve all return values and Lua errors, including nil-bearing tuples.
  for _, name in ipairs({"storage_read", "storage_write", "storage_delete", "sql_query", "sql_exec",
      "account_get_id", "accounts_get_id", "account_update_id", "multi_update", "wallet_update",
      "wallets_update", "leaderboard_record_write"}) do
    local original = nk[name]
    if type(original) == "function" then
      nk[name] = function(...)
        local sample = P.active
        if not sample then return original(...) end
        local start = nk.time()
        local values = pack(pcall(original, ...))
        sample.dbMs = sample.dbMs + nk.time() - start
        sample.dbCalls = sample.dbCalls + 1
        if not values[1] then error(values[2], 0) end
        return unpack(values, 2, values.n)
      end
    end
  end
end

function P.start(nk, state, message, callback_at, native_loop_at)
  if not state._qa_turn_count then return end
  state._qa_turn_count = state._qa_turn_count + 1
  if state._qa_turn_count % 4 ~= 1 then return end
  local began = nk.time()
  local loop_at=native_loop_at or callback_at
  local sample = {engine="lua", sampleEvery=4, loopOrigin=native_loop_at and "nativeRoom" or "luaRoom",
    preActionMs=began-callback_at, shardQueueMs=callback_at-loop_at, dbMs=0, dbCalls=0, syncMs=0,
    start=began, boundary=began}
  if type(message.receive_time_ms) == "number" then sample.queueMs=loop_at-message.receive_time_ms end
  P.active=sample
  return sample
end

function P.mark(nk, sample, field)
  local t=nk.time()
  sample[field]=t-sample.boundary
  sample.boundary=t
end

function P.finish(nk, sample)
  P.mark(nk,sample,"finishMs")
  sample.serviceMs=sample.boundary-sample.start
  sample.start=nil
  sample.boundary=nil
  P.active=nil
  nk.logger_warn("escape_turn_profile " .. nk.json_encode(sample))
end
return P
