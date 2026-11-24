-- Exercise the turn transport against simulated transactional Nakama storage,
-- including interleaved commands and a process loss after the decisive board.
package.path="Server/nakama/?.lua;Server/nakama/tests/?.lua;"..package.path
local fixture=require("storage_fault_fixture")
local f=fixture.new()
f.install()
local nk=f.nk
local encoded={}
nk.time=function() return f.clock end
nk.json_encode=function(v) encoded[#encoded+1]=fixture.copy(v);return tostring(#encoded) end
nk.json_decode=function(v) return fixture.copy(assert(encoded[tonumber(v)])) end
local store=require("modules.duel_mine_turn_store")
local module=require("modules.duel_mine_turn")
local cfg={TICK_RATE=1,OP_ACTION_REQUEST=13,OP_PLAYER_LEFT=12,OP_GAME_OVER=11,OP_ACTION_REJECT=14,OP_BOARD_SYNC=10}
local settlements,bot_ticks,calls={},{},0
local d={cfg=cfg,store=store,testers=require("modules.duel_test_accounts"),
  rule=function(_,key) return key=="TURN_READY_TIMEOUT_SECONDS" and 8 or 300 end}
d.init=function(c,p) return {owner_user_id=p.owner_user_id,match_id=c.match_id,owner_session_epoch=1,
  pve_run=p.pve_run,join_deadline_tick=20,_prestart_pending=true,presences={},started=false} end
d.sync=function(out,s) out.broadcast_message(10,nk.json_encode({value=s.value,active=s.active})) end
d.join=function(_,out,t,s,people)
  s.started,s.turn_deadline_paused,s.turn_pause_started_tick,s.value=true,true,t,0
  s.presences[people[1].user_id]=people[1];s.turn_deadline_tick=t
  d.sync(out,s);return s
end
d.settle=function(out,s,outcome)
  assert(outcome.value==s.value)
  settlements[s.match_id]=true
  if d.crash_after_reward then d.crash_after_reward=false;error("lost before terminal write") end
  s._terminal_payload={winnerUserId=s.owner_user_id}
  s._terminal_delivered=true
  out.broadcast_message(11,nk.json_encode(s._terminal_payload))
end
d.loop=function(_,out,t,s,messages)
  calls=calls+1
  local m=messages[1]
  if m and m.op_code==17 then
    s._prestart_pending,s.turn_deadline_paused,s.turn_deadline_tick=false,false,t+30
  elseif m and m.op_code==13 then
    s.value=s.value+1
    if m.data=="lethal" then
      s.ended=true
      d.sync(out,s)
      local outcome={value=s.value};out.checkpoint(s,outcome);d.settle(out,s,outcome);return
    end
    s.bot_turn_pending=true;s.bot_turn_ready_tick=t+2;s.turn_deadline_tick=t+30
  elseif s.bot_turn_pending and t>=s.bot_turn_ready_tick then
    bot_ticks[#bot_ticks+1]=t;s.bot_turn_pending=false;s.turn_deadline_tick=t+30
  elseif t>=s.turn_deadline_tick then s.turn_deadline_tick=t+30 end
  d.sync(out,s)
end
d.retry=function() end
d.describe=function(s) return {ok=true,match_id=s.match_id,active=not s.ended} end
d.terminal={lookup=function(_,mid)return settlements[mid] and {ok=true,terminal=true} end,
  publish=function(s) settlements[s.match_id]=true;return true end}
d.abort_setup=function(_,token,mid)
  assert(mid=="mine-turn:"..token);return true,nil,{status="refunded"}
end
d.forfeit=function(out,s)
  s.ended=true;d.settle(out,s,{value=s.value})
end
local api=module.new(d)
local function create(uid)
  return api.create({owner_user_id=uid,bot_user_id="bot",pve_run={launch_token="token-"..uid}})
end
local function rpc(uid,mid,op,revision,id,data,epoch,authenticated_epoch)
  return nk.json_decode(api.rpc({user_id=uid,escape_session_epoch=authenticated_epoch or 1},nk.json_encode({
    match_id=mid,op_code=op,revision=revision,request_id=id,data=data,session_epoch=epoch or 1})))
end
local mid=create("u")
assert(store.probe(mid,"u") and not store.probe(mid,"foreign"))
assert(rpc("foreign",mid,0).err=="match_unavailable")
assert(rpc("u",mid,0,nil,nil,nil,2).err=="session_stale")
assert(rpc("u",mid,13,0,"early","move").err=="mine_join_required")
local joined=rpc("u",mid,0)
assert(joined.ok and joined.revision==1 and joined.events[1].op_code==10)
local before=#f.writes
assert(rpc("u",mid,0).revision==1 and #f.writes==before)
assert(rpc("u",mid,17,1,"ready","").revision==2)
print("PASS private owner, current epoch, explicit join and idle snapshots with no writes")

local concurrent
f.before_write=function() concurrent=rpc("u",mid,13,2,"other","move") end
local losing=rpc("u",mid,13,2,"one","move")
assert(concurrent.ok and concurrent.revision==3 and losing.err=="turn_busy")
assert(rpc("u",mid,13,2,"one","move").err=="revision_conflict")
assert(rpc("u",mid,13,2,"other","move").revision==3)
assert(rpc("u",mid,13,2,"other","different").err=="request_mismatch")
assert(store.read("u").state.value==1)
print("PASS simultaneous moves apply exactly one revision; changed payload cannot reuse receipt")

f.clock=f.clock+32000
local late=rpc("u",mid,0)
assert(late.ok and bot_ticks[1]==2 and #bot_ticks==1)
print("PASS a delayed poll still runs the bot at its scheduled tick")

d.crash_after_reward=true
assert(rpc("u",mid,13,late.revision,"final","lethal").err=="turn_unavailable")
local interrupted=store.read("u")
assert(interrupted.outcome.value==2 and interrupted.pending and settlements[mid])
local n=calls
assert(rpc("u",mid,0).err=="turn_busy")
f.clock=f.clock+16000;api=module.new(d)
local terminal=rpc("u",mid,13,late.revision,"final","lethal")
assert(terminal.ok and terminal.ended and terminal.events[#terminal.events].op_code==11)
assert(calls==n and not store.probe(mid,"u"))
local again=rpc("u",mid,0)
assert(again.ended and again.events[1].op_code==11 and again.revision==terminal.revision)
print("PASS a crash after settlement resumes the saved outcome and terminal reply without another move")

local mid2=create("v")
rpc("v",mid2,0);rpc("v",mid2,17,1,"r","")
f.clock=f.clock+400000
local expired=nk.json_decode(api.signal(mid2,nk.json_encode({user_id="v",kind="duel_recover",session_epoch=1})))
assert(expired.ok and expired.terminal and not store.probe(mid2,"v"))
local shell={match_id="mine-turn:interrupted",revision=0,created_ms=f.clock-100000,
  setup={owner_user_id="w",pve_run={launch_token="interrupted"}}}
store.write("w",shell)
assert(rpc("w",shell.match_id,0).ended and not store.probe(shell.match_id,"w"))
print("PASS discovery closes abandoned combat and refunds an interrupted pre-bind initialization")

local tester="11111111-1111-4111-8111-111111111111"
local email="miner@example.test"
local function listed(allowed)
  f.put("duel_match3_cheat_whitelist","00000000-0000-0000-0000-000000000000","verified_v2",
    {schema=2,accounts=allowed and {{email=email,user_id=tester}} or {}})
end
nk.account_get_id=function(uid) assert(uid==tester);return {email=email} end
d.sync=function(out,s)
  local has=d.testers.allowed_users(s.presences,s.unlisted_test_sessions)[tester]
  out.broadcast_message(10,nk.json_encode({value=s.value,cheatRows=has and {3,5} or {},canUseTestBoost=has}))
end
local function board(answer) return nk.json_decode(answer.events[1].data) end
local privileged=create(tester)
listed(true)
rpc(tester,privileged,0)
local admitted=rpc(tester,privileged,17,1,"ready","")
assert(board(admitted).canUseTestBoost)
listed(false)
local replay=rpc(tester,privileged,17,1,"ready","")
assert(replay.revision==admitted.revision and not board(replay).canUseTestBoost and #board(replay).cheatRows==0)
listed(true)
d.crash_after_reward=true
assert(rpc(tester,privileged,13,2,"win","lethal").err=="turn_unavailable")
assert(board({events=store.read(tester).finish_events}).canUseTestBoost)
listed(false)
f.clock=f.clock+16000
local recovered=rpc(tester,privileged,13,2,"win","lethal")
assert(recovered.ended and recovered.events[2].op_code==11 and not board(recovered).canUseTestBoost)
assert(#board(recovered).cheatRows==0 and board(recovered).value==1)
print("PASS mine receipts and recovered settlement checkpoints redact revoked previews without repeating a move")

local old_join=d.join
d.join=function(ctx,out,t,s,p)
  d.testers.remember_unlisted(s,p)
  return old_join(ctx,out,t,s,p)
end
local next_mid="mine-turn:next"
local registry_reads,storage_read=0,nk.storage_read
nk.storage_read=function(keys)
  if keys[1].collection=="duel_match3_cheat_whitelist" then registry_reads=registry_reads+1 end
  return storage_read(keys)
end
api.create({owner_user_id=tester,pve_run={launch_token="next"}})
assert(not board(rpc(tester,next_mid,0)).canUseTestBoost and registry_reads==1)
assert(rpc(tester,next_mid,17,1,"begin","").ok and registry_reads==1)
local function recover_mine(epoch)
  return nk.json_decode(api.signal(next_mid,nk.json_encode({user_id=tester,kind="duel_recover",session_epoch=epoch})))
end
assert(recover_mine(2).active and registry_reads==2)
local rebound=store.read(tester).state
assert(rebound.owner_session_epoch==2 and rebound.unlisted_test_sessions[tester]=="2")
assert(rebound.presences[tester].session_id=="2" and rebound._recovery_epochs[tester]==2)
f.clock=f.clock+30000
api=module.new(d)
local after_timeout=rpc(tester,next_mid,0,nil,nil,nil,2,2)
assert(after_timeout.ok and not board(after_timeout).canUseTestBoost and registry_reads==2)
assert(store.read(tester).state.unlisted_test_sessions[tester]=="2")
print("PASS an authenticated mine rebind reads the list once; a saved negative survives the turn timeout and worker restart without another read")
listed(true)
assert(not board(rpc(tester,next_mid,0,nil,nil,nil,2,2)).canUseTestBoost and registry_reads==2)
assert(recover_mine(2).active and registry_reads==3)
assert(board(rpc(tester,next_mid,0,nil,nil,nil,2,2)).canUseTestBoost and registry_reads==4)
print("PASS mine reconnect reclassifies a newly granted account even when the login epoch stays the same")

-- The production callback must not sample intervals between sparse RPCs as
-- match-loop lag. Execute the actual expression with an observable capacity.
local src=assert(io.open("Server/nakama/modules/duel_match3.lua")):read("*a")
local expr=assert(src:match("local tick_now=([^\n]+)"))
local observe=assert(loadstring("return function(state,Runtime)return "..expr.." end"))()
local counter=0;local runtime={MatchCapacity={observe_tick=function()counter=counter+1;return 10 end}}
assert(not observe({mine_turn=true},runtime) and counter==0)
assert(observe({},runtime)==10 and counter==1)
print("PASS time between mine RPCs never triggers battle-overload protection")

local entry=require("modules.duel_match3_pve_entry").new({
  read_pve_progress=f.read_progress,build_pve_progress_write=f.build_progress,journal={}
})
local reward_env=setmetatable({nk=nk,Runtime={PveEntry=entry,
  build_pve_progress_writes=function(uid,progress,v)return {f.build_progress(uid,progress,v)} end},
  read_pve_progress=f.read_progress,current_level_from_xp=function() return 1 end,
  Guard=require("modules.duel_match3_session_guard")({nk=nk})}, {__index=_G})
local award_source=assert(src:match("(Runtime%.award_pve_defeat = function.-)local build_pvp"))
local award_chunk=assert(loadstring(award_source))
setfenv(award_chunk,reward_env);award_chunk()
local function defeat(token)return reward_env.Runtime.award_pve_defeat("economic",1,nil,token) end
f.seed("economic")
f.put("duel_pve_entry","economic","launch:played",{status="consumed"})
f.put("duel_pve_entry","economic","launch:returned",{status="refunded"})
reward_env.Guard.read_metadata_epoch=function()error("authority read outage")end
assert(not pcall(defeat,"played") and f.read_progress("economic").xp==0)
reward_env.Guard.read_metadata_epoch=function()return 2 end
assert(defeat("played").session_stale and f.read_progress("economic").xp==0)
reward_env.Guard.read_metadata_epoch=function()return 1 end
assert(not pcall(defeat,"returned") and f.read_progress("economic").xp==0)
f.fail_before=true
assert(not pcall(defeat,"played") and f.read_progress("economic").xp==0)
f.fail_before=false;f.fail_after=true
assert(not pcall(defeat,"played") and f.read_progress("economic").xp==10)
assert(defeat("played").reward_xp==10 and defeat("played").reward_xp==10)
assert(f.read_progress("economic").xp==10 and f.get("duel_pve_entry","economic","launch:played").defeat_reward.xp==10)
print("PASS real defeat XP and its receipt commit together across storage outage, lost acknowledgement and retry")
