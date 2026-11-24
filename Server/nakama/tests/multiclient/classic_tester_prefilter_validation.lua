-- Exercise actual private overlay + unchanged authorized sync/boost paths.
local a = "11111111-1111-4111-8111-111111111111"
local b = "22222222-2222-4222-8222-222222222222"
local c = "33333333-3333-4333-8333-333333333333"
local p = {user_id=a,session_id="first"}
local peer = {user_id=b,session_id="peer"}
local users = {[a]={email="a@example.test"},[b]={email="b@example.test"}}
local roster, rows, offline = {}, {}, false
local read_count, account_count = 0, 0
local nk = {
  storage_read=function()
    read_count=read_count+1
    if offline then error("unavailable") end
    return rows
  end,
  account_get_id=function(uid) account_count=account_count+1; return users[uid] end,
  json_encode=function(t) return t end
}
package.loaded.nakama = nk
local lists = assert(loadstring(duel_test_accounts))()
local Runtime = {TestAccounts=lists,Presence={is_current=function(s,sender) return s.presences[sender.user_id]==sender end}}
local env = setmetatable({
  nk=nk, Runtime=Runtime, CFG={OP_BOARD_SYNC=10,OP_TEST_BOOST_STATS=19},
  make_sync_msg=function(_,_,_,_,hidden) return {cheatRows=hidden} end,
  send_reject=function(d,_,reason) d.rejected=reason end
}, {__index=_G})
local function install(pattern)
  local chunk = assert(loadstring(assert(duel_match3:match(pattern))))
  setfenv(chunk,env)()
end
install("(function Runtime%.send_board_sync.-)local function broadcast_sync")
install("(function Runtime%.apply_test_boost.-)function normalize_mine_unlocked")
local s = {_qa_tester_negatives={}, started=true, presences={[a]=p,[b]=peer},
           stats={[a]={base_damage=5}}, cheat_rows={123}}
local received = {}
local d={broadcast_message=function(op,data,recipients)
  if op==10 then for _,rcpt in pairs(recipients) do received[rcpt.user_id]=data end end
end}
local function sync()
  received={}
  Runtime.send_board_sync(d,s,s.presences)
  for uid,record in pairs(received) do
    assert((#record.cheatRows>0)==(record.canUseTestBoost==true))
  end
  return received[a].canUseTestBoost==true
end
local function boost(sender)
  d.rejected=nil
  local old=s.stats[a].base_damage
  Runtime.apply_test_boost(d,s,sender)
  return not d.rejected and s.stats[a].base_damage==old+100
end
local function config(...)
  roster={schema=2,accounts={...}}
  rows={{permission_read=0,permission_write=0,value=roster}}
end
local pinA,pinB,pinC={email="a@example.test",user_id=a},{email="b@example.test",user_id=b},{email="c@example.test",user_id=c}

lists.remember_unlisted(s,{p,peer})
assert(read_count==1 and s._qa_tester_negatives[a]=="first")
for _=1,20 do assert(not sync()) end
assert(read_count==1 and account_count==0)
assert(not boost(p) and d.rejected=="test_boost_forbidden" and read_count==2)
config(pinA)
assert(not sync() and read_count==2)  -- First grant is picked up on rejoin or an actually authorized boost.
local next_p={user_id=a,session_id="replacement"}
s.presences[a]=next_p
lists.remember_unlisted(s,{next_p})
assert(s._qa_tester_negatives[a]==nil and not boost(p) and boost(next_p))
local before=read_count
assert(sync() and sync() and read_count==before+2 and not received[b].canUseTestBoost)
users[a].email="changed@example.test"
assert(not sync() and not boost(next_p))
users[a].email="a@example.test"; users[a].disable_time=123
assert(not sync() and not boost(next_p))
users[a].disable_time=nil
config(pinA,pinB,pinC)
assert(not sync() and not boost(next_p))
config(pinB)
assert(not sync() and not boost(next_p))
lists.remember_unlisted(s,{next_p})
assert(s._qa_tester_negatives[a]=="replacement")
config(pinA,pinB)
assert(not sync() and boost(next_p) and sync()) -- Fresh boost check removes negative marker.

offline=true
lists.remember_unlisted(s,{next_p})
assert(s._qa_tester_negatives[a]==nil and not sync() and not boost(next_p))
offline=false
assert(sync())
rows[1].permission_read=1
lists.remember_unlisted(s,{next_p})
assert(s._qa_tester_negatives[a]==nil and not sync())
rows[1].permission_read=0
assert(sync())
local plain={started=true,presences=s.presences,stats=s.stats,cheat_rows=s.cheat_rows}
before=read_count
lists.remember_unlisted(plain,{next_p})
Runtime.send_board_sync(d,plain,plain.presences)
assert(received[a].canUseTestBoost and read_count==before+1)
print("PASS first join, replacement, grant, revocation, live email/disable/2-slot checks, boost, outage, bad ACL and control path")
