-- Private local shard for the Go room. The public match ID, authoritative
-- socket, logical clock and dispatch targets remain those of the actual room.
local nk = require("nakama")
local clock_ok, Clock = pcall(require, "modules.duel_classic_clock")
if not clock_ok then Clock = require("duel_classic_clock") end
local callbacks
local M = {}

function M.match_init(ctx)
  assert(Clock.all_go_rooms(ctx) or Clock.classic_go_fixture(ctx), "Go duel rooms are disabled on this node")
  if not callbacks then
    local ok, game = pcall(require, "modules.duel_match3")
    callbacks = ok and game or require("duel_match3")
  end
  return {rooms={}}, 1, "service=escape_classic_lifecycle"
end

function M.match_join_attempt(_, _, _, s) return s, false, "server_only" end
function M.match_join(_, _, _, s) return s end
function M.match_leave(_, _, _, s) return s end
function M.match_terminate() return nil end

function M.match_loop(_, _, tick, s)
  if tick % 60 == 0 then
    local now = nk.time()
    for id, entry in pairs(s.rooms) do
      if now - entry.last_seen > 120000 and (not entry.state or not nk.match_get(id)) then
        s.rooms[id] = nil
      end
    end
  end
  return s
end

local function session_ids(recipients)
  if not recipients then return nil end
  local ids = {}
  for _, presence in pairs(recipients) do ids[#ids+1] = assert(presence.session_id) end
  return ids
end

local function dispatcher(effects, private)
  local d = {
    broadcast_message=function(op, data, recipients, sender, reliable)
      assert(not sender, "Classic server messages must originate from the room")
      local ids = session_ids(recipients)
      if not ids or #ids > 0 then
        effects[#effects+1] = {kind="broadcast", opCode=op, data=data, sessions=ids, reliable=reliable~=false}
      end
    end,
    match_kick=function(recipients)
      local ids = session_ids(recipients)
      if ids and #ids > 0 then effects[#effects+1] = {kind="kick", sessions=ids} end
    end,
    match_label_update=function(label) effects[#effects+1] = {kind="label", label=label} end,
  }
  -- Retried Go signals replay the same turn and reward, but permissions may
  -- have changed between delivery attempts. Remember exact sockets by UUID.
  d.broadcast_private_board = function(op, data, recipients)
    assert(recipients and next(recipients), "private board requires recipients")
    d.broadcast_message(op, data, recipients)
    local targets = {}
    for _, p in pairs(recipients) do targets[p.user_id] = p.session_id end
    private[#effects] = targets
  end
  return d
end

local function replay(entry)
  if not entry.private then return entry.reply end
  local ok, testers = pcall(require,"modules.duel_test_accounts")
  if not ok then testers = require("duel_test_accounts") end
  local reply = nk.json_decode(entry.reply)
  local effects = {}
  for i, e in ipairs(reply.effects) do
    local targets = entry.private[i]
    if not targets then effects[#effects+1] = e
    else
      local current = {}
      for uid, sid in pairs(targets) do
        local p = entry.state and entry.state.presences and entry.state.presences[uid]
        if p and p.session_id == sid then current[uid] = p end
      end
      local approved = testers.allowed_users(current)
      local with_preview, without_preview = {}, {}
      for uid, p in pairs(current) do
        local recipients = approved[uid] and with_preview or without_preview
        recipients[#recipients+1] = p.session_id
      end
      if #with_preview>0 then
        effects[#effects+1] = {kind=e.kind,opCode=e.opCode,data=e.data,sessions=with_preview,reliable=e.reliable}
      end
      if #without_preview>0 then
        effects[#effects+1] = {kind=e.kind,opCode=e.opCode,data=testers.redact_board(e.data),sessions=without_preview,reliable=e.reliable}
      end
    end
  end
  reply.effects = effects
  return nk.json_encode(reply)
end

local function invoke(ctx, s, q)
  assert(Clock.same_node(q.room,ctx.node) and q.room~=ctx.match_id, "invalid room")
  local entry = s.rooms[q.room]
  if entry and q.seq == entry.seq then return replay(entry) end
  assert(type(q.seq)=="number" and q.seq==(entry and entry.seq+1 or 1), "out of order")
  local room_ctx = {node=ctx.node, env=ctx.env, match_id=q.room, classic_loop_at_ms=q.loopAtMs}
  local effects, private, reply = {}, {}, {ok=true}
  local t, state = q.tick, entry and entry.state
  local d = dispatcher(effects,private)
  if q.kind == "init" then
    assert(not entry and q.params and (q.params.mode=="pvp" or (Clock.all_go_rooms(ctx) and q.params.mode=="pve"))
      and not q.params.mine_turn_result_id and q.params.classic_go_bridge==ctx.match_id,
      "invalid Classic room initialization")
    entry = {}
    state, reply.tickRate, reply.label = callbacks.match_init(room_ctx, q.params)
  else
    assert(state, "missing Classic room")
    if q.kind == "join_attempt" then
      state, reply.allow, reply.reason = callbacks.match_join_attempt(room_ctx,d,t,state,q.presence,q.metadata)
    elseif q.kind == "join" then state = callbacks.match_join(room_ctx,d,t,state,q.presences)
    elseif q.kind == "leave" then state = callbacks.match_leave(room_ctx,d,t,state,q.presences)
    elseif q.kind == "loop" then state = callbacks.match_loop(room_ctx,d,t,state,q.messages or {})
    elseif q.kind == "signal" then state, reply.data = callbacks.match_signal(room_ctx,d,t,state,q.data)
    elseif q.kind == "terminate" then
      callbacks.match_terminate(room_ctx,d,t,state,q.grace)
      state = nil
    else error("invalid Classic lifecycle operation") end
  end
  reply.alive = state ~= nil
  reply.nextTick = (t or 0) + 1
  if #effects > 0 then reply.effects = effects end
  local encoded = nk.json_encode(reply)
  entry.seq, entry.reply, entry.state, entry.last_seen = q.seq, encoded, state, nk.time()
  entry.private = next(private) and private or nil
  s.rooms[q.room] = entry
  return encoded
end

function M.match_signal(ctx, _, _, s, data)
  -- Isolate a malformed operation to one room. Keep other rooms on this shard.
  local ok, answer = pcall(function() return invoke(ctx, s, nk.json_decode(data)) end)
  if not ok then
    nk.logger_error("classic_lifecycle_failed: " .. tostring(answer))
    answer = '{"ok":false}'
  end
  return s, answer
end

return M
