-- A floor occupies one private storage object while players think. Each decision
-- is fenced by its revision and committed before its acknowledgement is sent.
local nk = require("nakama")
local M = {}
local LEASE_MS = 15000
local function fail(err) return {ok=false, err=err} end
local function valid_request(id)
  return type(id)=="string" and #id>0 and #id<=80 and id:match("^[%w_-]+$")~=nil
end

function M.new(d)
  local api, cfg, store = {}, d.cfg, d.store
  local function tick(run)
    return math.floor(math.max(0,nk.time()-run.created_ms)*cfg.TICK_RATE/1000)
  end
  local function due(state)
    if not state.started then return state.join_deadline_tick end
    if state.ended then return state._next_result_retry_tick or 0 end
    local deadline = state.turn_deadline_tick
    if state.turn_deadline_paused then
      deadline = state.turn_pause_started_tick+d.rule(state,"TURN_READY_TIMEOUT_SECONDS")*cfg.TICK_RATE
      if state._start_requested then deadline=math.max(deadline,state._start_retry_tick or 0) end
    elseif state.bot_turn_pending then
      deadline = math.min(deadline,state.bot_turn_ready_tick)
    end
    if state._prestart_pending then deadline=math.min(deadline,state.join_deadline_tick) end
    return deadline
  end
  local function delay(state, t)
    if state._terminal_delivered then return 0 end
    return math.max(100,math.ceil((due(state)-t)*1000/cfg.TICK_RATE))
  end
  local function expired(state,t)
    if state.ended then return false end
    if state._prestart_pending then return t>=state.join_deadline_tick end
    -- The client should have asked at the next deadline. A closed app has
    -- the same reconnect grace as an absent player in a resident match.
    return t>=due(state)+d.rule(state,"RECONNECT_GRACE_SECONDS")*cfg.TICK_RATE
  end
  local function ensure_init(uid, run, version)
    if run.state then
      run.state.mine_origin_ms=run.created_ms
      return version
    end
    if nk.time()-run.created_ms>=90000 then
      -- The process may have stopped between writing the shell, binding the
      -- admission and issuing its tickets. Even a permanently failing init
      -- must not keep the player's reservation or current-match slot forever.
      local setup=run.setup
      local token=setup.pve_run.launch_token
      local ok,err,receipt=d.abort_setup(uid,token,run.match_id)
      assert(ok,err)
      local state={mode="pve",match_id=run.match_id,stats_result_id=token,
        owner_user_id=uid,pve_run=setup.pve_run,bot_user_id=setup.bot_user_id,
        ended=true,_terminal_delivered=true,_terminal_payload={matchCancelled=true,isDraw=true,
          winnerUserId="",endReason="admission_cancelled",refundRecorded=true,
          refundPending=receipt.status=="refund_pending"}}
      assert(d.terminal.publish(state,state._terminal_payload))
      run.state,run.setup,run.terminal=state,nil,true
      return store.write(uid,run,version)
    end
    run.state = d.init({match_id=run.match_id},run.setup)
    run.state.mine_origin_ms=run.created_ms
    run.setup=nil
    return store.write(uid,run,version)
  end
  function api.create(setup)
    local uid,token=setup.owner_user_id,setup.pve_run.launch_token
    local mid="mine-turn:"..token
    local run,version=store.read(uid)
    if not run or run.match_id~=mid then
      -- reserve() checked the actual paid ledger before reaching this point.
      if run and not run.terminal and run.state then return nil end
      setup.mine_turn_result_id=token
      run={match_id=mid,revision=0,created_ms=nk.time(),setup=setup}
      version=store.write(uid,run,version)
    end
    ensure_init(uid,run,version)
    if run.terminal then return nil end
    return mid
  end
  local function response(run, events)
    return {ok=true,match_id=run.match_id,revision=run.revision,events=#events>0 and events or nil,
      ended=run.terminal==true,next_poll_ms=delay(run.state,tick(run))}
  end
  local function collector(events)
    return {
      broadcast_message=function(op,data) events[#events+1]={op_code=op,data=data} end,
      match_kick=function() end,
    }
  end
  local function snapshot(run)
    local state,events=run.state,{}
    if state._terminal_payload then
      events[1]={op_code=cfg.OP_GAME_OVER,data=nk.json_encode(state._terminal_payload)}
    elseif state.started and not state.ended then
      d.sync(collector(events),state,state.presences,nil,false,nil,tick(run))
    end
    return response(run,events)
  end
  local function replay_events(uid, saved)
    local events = {}
    for _, event in ipairs(saved or {}) do
      if event.op_code == cfg.OP_BOARD_SYNC then
        events[#events+1] = {op_code=event.op_code, data=d.testers.revalidate_board(uid, event.data)}
      else
        events[#events+1] = event
      end
    end
    return events
  end
  local function bind_presence(state, uid, epoch, reconnect)
    local presence={user_id=uid,session_id=tostring(epoch)}
    local changed=state.owner_session_epoch~=epoch
    if state.started then
      if changed or reconnect then
        changed=d.testers.remember_unlisted(state, {presence}) or changed
      end
      state.presences[uid]=presence
    end
    state.owner_session_epoch=epoch
    state._recovery_epochs=state._recovery_epochs or {}
    state._recovery_epochs[uid]=epoch
    return presence,changed
  end
  local function execute(uid,run,version,cmd,epoch)
    local state,events,t=run.state,{},cmd.tick
    local dispatcher=collector(events)
    dispatcher.checkpoint=function(_,outcome)
      -- A crash after XP/loot delivery can replay the exact finish without
      -- rerolling a cascade or asking the bot to make another decision.
      run.outcome,run.finish_events=outcome,events
      version=store.write(uid,run,version)
    end
    local presence=bind_presence(state,uid,epoch,false)
    local signal_result
    if run.outcome then
      for _,event in ipairs(replay_events(uid,run.finish_events)) do events[#events+1]=event end
      d.settle(dispatcher,state,run.outcome)
    elseif state.ended then
      d.retry(dispatcher,state,t)
    elseif expired(state,t) then
      d.forfeit(dispatcher,state,uid,"reconnect_timeout")
    else
      -- Settle the bot's scheduled decision at its own tick, even if the phone
      -- returns only after the later turn deadline. Delaying a request cannot
      -- turn a strong bot move into a voluntary pass.
      local advanced=false
      for _=1,12 do
        if not state.started or state.ended or due(state)>t then break end
        local scheduled=due(state)
        d.loop({},dispatcher,scheduled,state,{})
        advanced=true
        if not state.ended and due(state)<=scheduled then break end
      end
      if not state.ended then
        if cmd.signal then
          local _,raw=d.lifecycle.signal(dispatcher,state,nk.json_encode(cmd.signal))
          signal_result=nk.json_decode(raw)
        elseif not state.started then
          assert(cmd.op_code==0,"mine_join_required")
          assert(d.join({},dispatcher,t,state,{presence}) and state.started,"mine_join_failed")
        elseif not advanced or cmd.op_code==cfg.OP_PLAYER_LEFT then
          local messages={}
          if cmd.op_code~=0 then messages[1]={sender=presence,op_code=cmd.op_code,data=cmd.data} end
          d.loop({},dispatcher,t,state,messages)
        elseif cmd.op_code==cfg.OP_ACTION_REQUEST then
          dispatcher.broadcast_message(cfg.OP_ACTION_REJECT,nk.json_encode({reason="turn_expired"}))
        end
      end
    end
    if state.ended and not state._terminal_delivered then d.retry(dispatcher,state,t) end
    run.terminal=state._terminal_delivered==true
    run.outcome,run.finish_events,run.pending,run.lease_until=nil,nil,nil,nil
    run.revision=run.revision+1
    if #events==0 and cmd.op_code==0 then events=snapshot(run).events or {} end
    local answer=response(run,events)
    -- The latest mutation is independently replayable even after read-only
    -- snapshots. Earlier revisions can never execute a second time.
    if cmd.request_id and not cmd.signal then
      run.last={id=cmd.request_id,op=cmd.op_code,data=cmd.data,base=cmd.revision,answer=answer}
    end
    store.write(uid,run,version)
    return answer,signal_result
  end
  local function handle(uid, epoch, p, signal)
    local run,version=store.read(uid)
    if not run or run.match_id~=p.match_id then return fail("match_unavailable") end
    version=ensure_init(uid,run,version)
    local state,t=run.state,tick(run)
    if not run.pending and signal and signal.kind=="duel_recover" then
      if signal.request_id and signal.request_id~=state.pve_run.request_id then return fail("admission_mismatch") end
      if not run.terminal and not expired(state,t) and not state.ended then
        -- HTTP mine turns have no stable socket. The recovery RPC marks a
        -- reconnect even if the login epoch survived a network change.
        if state.started then
          local _,changed=bind_presence(state,uid,epoch,true)
          if changed then store.write(uid,run,version) end
        end
        return d.describe(state,uid)
      end
    end
    if run.pending then
      if nk.time()<run.lease_until then return fail("turn_busy") end
      run.lease_until=nk.time()+LEASE_MS
      version=store.write(uid,run,version)
      execute(uid,run,version,run.pending,epoch)
      return handle(uid,epoch,p,signal)
    end
    if p.request_id and run.last and run.last.id==p.request_id and not signal then
      local r=run.last
      if r.base~=p.revision or r.op~=p.op_code or r.data~=p.data then return fail("request_mismatch") end
      if r.answer.revision==run.revision then
        return response(run, replay_events(uid, r.answer.events))
      end
      return fail("revision_conflict")
    end
    if run.terminal then
      if signal then return d.terminal.lookup(uid,run.match_id) or fail("result_pending") end
      return snapshot(run)
    end
    if not signal and p.op_code~=0 then
      if p.revision~=run.revision then return fail("revision_conflict") end
      if not state.started then return fail("mine_join_required") end
    end
    if not signal and p.op_code==0 and state.started and not state.ended and t<due(state)
        and state.owner_session_epoch==epoch then return snapshot(run) end
    local cmd={tick=t,op_code=p.op_code or 0,data=p.data,request_id=p.request_id,revision=p.revision}
    if signal and signal.kind~="duel_recover" then cmd.signal=signal end
    run.pending,run.lease_until=cmd,nk.time()+LEASE_MS
    -- Ordinary decisions only mutate this local board until the final CAS.
    -- A decisive cascade checkpoints its winning revision before settlement.
    -- Entry consumption, refunds and forfeits require an intent up front.
    if state._prestart_pending or state.ended or signal or expired(state,t) or cmd.op_code==cfg.OP_PLAYER_LEFT then
      version=store.write(uid,run,version)
    end
    local board,ack=execute(uid,run,version,cmd,epoch)
    if not signal then return board end
    if signal.kind=="duel_recover" and not run.terminal then
      if run.state.ended then return fail("result_pending") end
      return d.describe(run.state,uid)
    end
    return ack or d.terminal.lookup(uid,run.match_id) or fail("result_pending")
  end
  local function safely(uid,epoch,p,signal)
    local ok,result=pcall(handle,uid,epoch,p,signal)
    if ok then return result end
    if tostring(result):find("version",1,true) then return fail("turn_busy") end
    nk.logger_error("mine turn deferred: "..tostring(result))
    return fail("turn_unavailable")
  end
  function api.signal(mid,raw)
    local s=nk.json_decode(raw)
    return nk.json_encode(safely(s.user_id,tonumber(s.session_epoch),{match_id=mid},s))
  end
  function api.rpc(ctx,payload)
    if type(payload)~="string" or #payload>2048 then return nk.json_encode(fail("bad_payload")) end
    local ok,p=pcall(nk.json_decode,payload)
    if not ok or type(p)~="table" or not store.is_id(p.match_id) then return nk.json_encode(fail("bad_payload")) end
    if type(ctx.escape_session_epoch)~="number" or p.session_epoch~=ctx.escape_session_epoch then
      return nk.json_encode(fail("session_stale"))
    end
    local op=p.op_code
    if op~=0 and op~=17 and op~=cfg.OP_ACTION_REQUEST and op~=cfg.OP_PLAYER_LEFT then
      return nk.json_encode(fail("bad_payload"))
    end
    if op~=0 and (not valid_request(p.request_id) or type(p.revision)~="number" or p.revision<0
        or p.revision~=math.floor(p.revision)) then return nk.json_encode(fail("bad_payload")) end
    if p.data~=nil and (type(p.data)~="string" or #p.data>1024) then return nk.json_encode(fail("bad_payload")) end
    return nk.json_encode(safely(ctx.user_id,p.session_epoch,p))
  end
  return api
end
return M
