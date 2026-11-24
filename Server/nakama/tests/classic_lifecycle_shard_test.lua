-- Exercise isolation, dispatch, retries and terminal tombstones without a socket.
package.path = "Server/nakama/modules/?.lua;" .. package.path
local seq, stored, applied, warnings = 0, {}, 0, 0
local nk = {time=function() return 1000 end, logger_error=function() warnings=warnings+1 end}
function nk.json_encode(value)
  seq=seq+1
  local key=tostring(seq)
  stored[key]=value
  return key
end
function nk.json_decode(key) return assert(stored[key]) end
package.loaded.nakama = nk
local game = {}
function game.match_init(ctx, params)
  return {owner=params.owner, mid=ctx.match_id}, 3, "mode=duel_match3"
end
function game.match_loop(ctx, dispatcher, tick, state, messages)
  assert(state.mid==ctx.match_id)
  applied=applied+1
  dispatcher.broadcast_message(11, state.owner, {{session_id=state.owner}}, nil)
  dispatcher.broadcast_message(11, "private", {}, nil)
  if messages[1] then return nil end
  return state
end
package.loaded["modules.duel_match3"] = game
local handler=require("duel_classic_lifecycle")
local ctx={node="escape-test", env={ESCAPE_LOCAL_CLASSIC_GO="1"}, match_id="aaaa.escape-test"}
assert(not pcall(handler.match_init, {node="other",env=ctx.env}))
local state=handler.match_init(ctx)
local _, allow=handler.match_join_attempt(nil,nil,nil,state)
assert(not allow)
local function request(room,n,kind,options)
  local e=options or {}
  e.room,e.seq,e.kind,e.tick=room,n,kind,2*n
  local _, reply=handler.match_signal(ctx,nil,0,state,nk.json_encode(e))
  return stored[reply],reply
end
local a,b="1111.escape-test","2222.escape-test"
for _, id in ipairs({a,b}) do
  local reply=request(id,1,"init",{params={mode="pvp",owner=id,classic_go_bridge=ctx.match_id}})
  assert(reply.ok and reply.alive and reply.tickRate==3)
end
local result, encoded=request(a,2,"loop")
assert(result.alive and result.effects[1].sessions[1]==a and result.effects[1].reliable and #result.effects==1)
local _, repeated=request(a,2,"loop")
assert(encoded==repeated and applied==1)
assert(not request(a,4,"loop") and warnings==1)
local finish, terminal=request(a,3,"loop",{messages={true}})
assert(not finish.alive and finish.effects[1].data==a)
local _, again=request(a,3,"loop",{messages={true}})
assert(again==terminal and applied==2)
assert(request(b,2,"loop").effects[1].data==b and applied==3)
print("PASS private Classic lifecycle preserves targeted effects and isolates rooms sharing a shard")
print("PASS duplicate and out-of-order callbacks cannot repeat a move or a terminal side effect")

-- A successful send can lose its acknowledgement. Revoking one recipient or
-- replacing another socket before a retry must never expose its old preview.
local sessions = {u1={user_id="u1",session_id="s1"},u2={user_id="u2",session_id="s2"},u3={user_id="u3",session_id="s3"}}
local reads = 0
package.loaded["modules.duel_test_accounts"] = {
  allowed_users = function(current)
    reads = reads + 1
    assert(current.u1 and current.u2 and not current.u3)
    return {u1=true}
  end,
  redact_board = function(value) assert(value=="privileged"); return "public" end,
}
function game.match_loop(_, d, _, s)
  applied=applied+1
  s.presences=sessions
  d.broadcast_private_board(10, "privileged", sessions)
  return s
end
local original=request(b,3,"loop")
assert(original.effects[1].data=="privileged" and #original.effects[1].sessions==3 and reads==0)
sessions.u3 = {user_id="u3",session_id="replacement"}
local retried = request(b,3,"loop")
assert(reads==1 and applied==4 and #retried.effects==2)
assert(retried.effects[1].data=="privileged" and #retried.effects[1].sessions==1 and retried.effects[1].sessions[1]=="s1")
assert(retried.effects[2].data=="public" and #retried.effects[2].sessions==1 and retried.effects[2].sessions[1]=="s2")
print("PASS previously private BoardSync retries revalidate the same sockets and redact revoked access")
