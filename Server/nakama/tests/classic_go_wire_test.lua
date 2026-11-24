-- Inspect the exact table passed into Nakama's encoder by the Go rules bridge.
local captured
package.loaded.nakama = {
  json_encode=function(value) captured=value.action;return "snapshot" end,
  match_signal=function() return "reply" end,
  json_decode=function() return {ok=false, reason="invalid_swap", combatVersion=1} end,
}
local bridge = dofile("Server/nakama/modules/duel_classic_go.lua")
local state = {spawn_queues={}, stats={a={}, b={}}}
local function wire(action)
  bridge.resolve(state, action, "a", "b")
  return captured
end

for kind=1,6 do
  local ordinary = {actionType=kind, fromX=0, fromY=0, toX=1, toY=0, cx=-1, cy=-1}
  assert(wire(ordinary)==ordinary, "normal integer request must reach the encoder unchanged")
  local minimal = {actionType=kind}
  assert(wire(minimal)==minimal, "absent coordinates must not acquire a default")
end
local swap = {actionType=1, fromX=1, fromY=2, toX=1, toY=3, cx=1.5, cy=4, trace="legacy"}
local safe=wire(swap)
assert(safe~=swap and safe.cx==-1 and safe.cy==4 and safe.trace=="legacy" and swap.cx==1.5)
for _,kind in ipairs({2,3}) do
  local cast={actionType=kind,cx=0,cy=3,fromX=.5,toX="junk"}
  safe=wire(cast)
  assert(safe.cx==0 and safe.cy==3 and safe.fromX==-1 and safe.toX==-1 and safe.fromY==nil)
end
for _,kind in ipairs({4,5,6}) do
  local cast={actionType=kind, fromX=math.huge, cy=.125, cx=2}
  safe=wire(cast)
  assert(safe.fromX==-1 and safe.cy==-1 and safe.cx==2 and cast.cy==.125)
end
local invalidSwap={actionType=1,fromX=1.5,fromY=2,toX=1.5,toY=3,cx=.5}
assert(wire(invalidSwap).fromX==1.5, "upstream validation owns all required coordinates")
local invalidCast={actionType=3,cx=.5,cy=nil,fromX=.25}
safe=wire(invalidCast)
assert(safe.cx==.5 and safe.cy==nil, "no required coordinate may silently become zero")
print("PASS Classic Go preserves ordinary wire input and canonical unused-coordinate semantics")

-- The PostgreSQL snapshot encodes mine queues as a JSON array. A Go worker is
-- chosen for the current process each time, including after a restart.
local nk, target, payload, generation = package.loaded.nakama, nil, nil, 1
nk.localcache_get = function(key)
  if key=="escape:qa:all-realtime-go" then return true end
  assert(key=="escape:qa:classic-go:3")
  return "worker-"..generation
end
nk.json_encode = function(v) payload=v;return "request" end
nk.match_signal = function(id, bytes) assert(bytes=="request");target=id;return "reply" end
local mine = {mine_turn=true,owner_user_id="00000002-0000-4000-8000-000000000002",
  mode="pve",bot_user_id="b",stats={a={}, b={}},spawn_queues={1,2,3,4,5,6}}
assert(bridge.uses_native(mine) and not bridge.uses_native({}))
for i=1,2 do
  generation=i
  bridge.resolve(mine,{actionType=1},"a","b",true)
  assert(target=="worker-"..i and payload.queues==mine.spawn_queues and mine.duel_board_worker==nil)
  assert(payload.combat.chargeAbility and payload.combat.pve and not payload.combat.actorIsBot)
end
local reply={queues={7,8,9,10,11,12},board={}}
bridge.apply_board(mine,reply)
assert(mine.spawn_queues[0]==nil and mine.spawn_queues[1]==7 and mine.spawn_queues[6]==12)
local legacy = {duel_board_worker="room-worker",stats=mine.stats,spawn_queues={[0]=1,2,3,4,5,6}}
bridge.resolve(legacy,{actionType=1},"a","b",true)
assert(target=="room-worker" and payload.queues[1]==1 and payload.queues[6]==6)
bridge.apply_board(legacy,reply)
assert(legacy.spawn_queues[0]==7 and legacy.spawn_queues[5]==12 and legacy.spawn_queues[6]==nil)
nk.localcache_get = function() return nil end
assert(not bridge.uses_native(mine))
print("PASS Go preserves both queue layouts and routes durable mine turns to the current local worker")
