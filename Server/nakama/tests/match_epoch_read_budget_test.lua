package.path = "Server/nakama/modules/?.lua;" .. package.path
local current, reads = 7, 0
local nk = {json_encode=function(p) return p end, json_decode=function(p) return p end}
package.loaded.nakama = nk
package.loaded["modules.duel_session_authority"] = {epoch=function()
  reads = reads + 1
  if not current then error("storage unavailable") end
  return current
end}
local guard = require("duel_match3_session_guard")({nk=nk})
local resume = require("duel_match3_resume").new({
  guard=guard.assert_client_epoch_matches, epoch=guard.read_metadata_epoch,
  lifecycle={participant=function(_, uid) return uid=="owner" end}
})
local state = {mode="pve", owner_user_id="owner", owner_session_epoch=7,
  bot_user_id="zz-bot-test", _recovery_epochs={owner=7}}
local _, reply = resume.signal({},state,1,{user_id="owner",session_epoch=7})
assert(reply.ok and reads==1)
_, reply = resume.signal({},state,1,{user_id="owner",session_epoch=6})
assert(not reply.ok and reply.err=="session_stale" and reads==2)
_, reply = resume.signal({},state,1,{user_id="owner"})
assert(not reply.ok and reply.err=="session_epoch_required" and reads==2)
print("PASS recovery compares the current epoch once and rejects an absent epoch before accessing storage")

assert(not resume.stale(state,"owner",true) and reads==3)
state.owner_session_epoch=6
assert(resume.stale(state,"owner",true) and reads==4)
assert(not resume.stale(state,"owner",false) and reads==5)
state.owner_session_epoch=7
state._recovery_epochs.owner=6
assert(resume.stale(state,"owner",true) and reads==6)
state._recovery_epochs={}
current=false
assert(resume.stale(state,"owner",true) and reads==7)
print("PASS owner and recovery snapshots share a fresh read and both reject stale state or storage failure")

local checks = 0
local prestart = require("duel_match3_prestart").new({can_start=function()
  checks=checks+1
  return false,"session_stale"
end})
local waiting = {_prestart_pending=true, _start_retry_tick=10}
local ok, why=prestart.commit(waiting,9)
assert(not ok and why=="battle_start_pending" and checks==0)
ok,why=prestart.commit(waiting,10)
assert(not ok and why=="session_stale" and checks==1)
print("PASS a pending start waits out its retry interval then rechecks current authority")
