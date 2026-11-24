-- A seat is granted before a paid operation. Only the creator can convert seats
-- into a room. All decisions that increase capacity use the same node lock.
local nk = require("nakama")
local M = {}
local budget_key = "escape:capacity:budget"
local pressure_key = "escape:capacity:slow-ticks"
local function maximum() return (assert(nk.localcache_get(budget_key),"capacity_not_initialized")) end
local modes = {mine_turn=true,mine=true,classic=true,pro=true,race=true,arena=true,friendly=true,boss=true,practice=true}
local node_key = "escape:capacity:node"
local function node() return (assert(nk.localcache_get(node_key), "capacity_not_initialized")) end
local function sql(statement,args) return nk.sql_query(statement,args) end

-- Measure wall-clock dispatch intervals only while a human
-- is present in a started, non-terminal match. Each match keeps its own
-- sample history. A slow match briefly pauses new grants on this node.
function M.observe_tick(state)
  if not state.started or state.ended or state._prestart_cancel or not state.presences
      or not next(state.presences) or not nk.time or not nk.localcache_put then
    state._capacity_tick_ms,state._capacity_slow_tick=nil,nil
    return
  end
  local now=nk.time()
  local previous=state._capacity_tick_ms
  state._capacity_tick_ms=now
  if previous then
    local elapsed=now-previous
    if elapsed>2000 or (elapsed>900 and state._capacity_slow_tick) then
      nk.localcache_put(pressure_key,true,5)
    end
    state._capacity_slow_tick=elapsed>900
  end
  return now
end

function M.bootstrap(ctx)
  local name = assert(ctx and ctx.node, "capacity_node_missing")
  local limit=tonumber(ctx.env and ctx.env.ESCAPE_MATCH_CAPACITY or 16)
  local ceiling = name=="escape-test" and ctx.env and ctx.env.ESCAPE_LOCAL_CAPACITY_BENCH=="1" and 250 or 64
  assert(limit and limit==math.floor(limit) and limit>=1 and limit<=ceiling,"invalid_escape_match_capacity")
  -- Queue positions and the per-second counter are disposable after a DB
  -- crash. Live room tokens and every wallet/admission receipt are durable.
  nk.sql_exec([[CREATE UNLOGGED TABLE IF NOT EXISTS escape_capacity_seat (
    node text NOT NULL, owner text NOT NULL, mode text NOT NULL, request text NOT NULL,
    seq bigserial NOT NULL, status text NOT NULL, until_at timestamptz NOT NULL, socket text,
    PRIMARY KEY(node,owner))]])
  nk.sql_exec([[CREATE INDEX IF NOT EXISTS escape_capacity_order ON escape_capacity_seat(node,status,seq)]])
  nk.sql_exec([[CREATE INDEX IF NOT EXISTS escape_capacity_lane_order ON escape_capacity_seat(node,mode,status,seq)]])
  nk.sql_exec([[CREATE INDEX IF NOT EXISTS escape_capacity_expiry ON escape_capacity_seat(node,until_at) WHERE socket IS NULL]])
  nk.sql_exec([[ALTER TABLE escape_capacity_seat ADD COLUMN IF NOT EXISTS cancel_pending boolean NOT NULL DEFAULT false]])
  nk.sql_exec([[ALTER TABLE escape_capacity_seat ADD COLUMN IF NOT EXISTS ticket text]])
  nk.sql_exec([[CREATE TABLE IF NOT EXISTS escape_capacity_room (
    node text NOT NULL, token text PRIMARY KEY, match_id text,
    created_at timestamptz NOT NULL DEFAULT now())]])
  nk.sql_exec([[ALTER TABLE escape_capacity_room ADD COLUMN IF NOT EXISTS confirmed boolean NOT NULL DEFAULT false]])
  nk.sql_exec([[CREATE UNLOGGED TABLE IF NOT EXISTS escape_capacity_grants (
    node text PRIMARY KEY, stamp timestamptz NOT NULL, grants int NOT NULL)]])
  nk.sql_exec([[CREATE OR REPLACE FUNCTION escape_capacity_take(n text, who text, lane text, req text, lim int)
  RETURNS text LANGUAGE plpgsql AS $$
  DECLARE seat escape_capacity_seat; candidate escape_capacity_seat; occupied int; complement boolean;
          classics int; pros int; races int; promote int; grant_count int;
  BEGIN
    -- Most clients only register or refresh a waiting seat. A busy scheduler
    -- never makes them wait for its node lock or tie up a DB connection.
    IF NOT pg_try_advisory_xact_lock(1919246707,hashtext(n)) THEN
      INSERT INTO escape_capacity_seat(node,owner,mode,request,status,until_at)
        VALUES(n,who,lane,req,'wait',now()+interval '90 seconds') ON CONFLICT DO NOTHING;
      SELECT * INTO seat FROM escape_capacity_seat WHERE node=n AND owner=who;
      IF seat.mode<>lane OR (req<>'' AND seat.request<>'' AND req<>seat.request) THEN RETURN 'other'; END IF;
      IF seat.status='cancelled' THEN RETURN 'cancelled'; END IF;
      IF seat.status IN('ready','search') AND (seat.socket IS NOT NULL OR seat.until_at>now()) THEN RETURN 'ready'; END IF;
      IF seat.status='wait' AND seat.until_at<now()+interval '60 seconds' THEN
        UPDATE escape_capacity_seat SET until_at=now()+interval '90 seconds'
          WHERE node=n AND owner=who AND status='wait' AND seq=seat.seq;
      END IF;
      IF (SELECT count(*) FROM (SELECT 1 FROM escape_capacity_seat WHERE node=n AND status='wait' AND seq<seat.seq LIMIT 32) first_waiters)<32 THEN RETURN 'near'; END IF;
      RETURN 'wait';
    END IF;
    DELETE FROM escape_capacity_seat WHERE node=n AND until_at<now() AND socket IS NULL;
    SELECT * INTO seat FROM escape_capacity_seat WHERE node=n AND owner=who;
    IF FOUND THEN
      IF seat.status='cancelled' THEN
        IF req<>'' AND req=seat.request THEN RETURN 'cancelled'; END IF;
        DELETE FROM escape_capacity_seat WHERE node=n AND owner=who;
      ELSIF seat.mode<>lane OR (req<>'' AND seat.request<>'' AND req<>seat.request) THEN
        RETURN 'other';
      ELSE
        IF (seat.status='wait' AND seat.until_at<now()+interval '60 seconds') OR (req<>'' AND seat.request='') THEN
          UPDATE escape_capacity_seat SET until_at=CASE WHEN status='wait' THEN now()+interval '90 seconds' ELSE until_at END,
            request=CASE WHEN req<>'' THEN req ELSE request END WHERE node=n AND owner=who;
        END IF;
        IF seat.status IN ('ready','search') THEN RETURN 'ready'; END IF;
      END IF;
    END IF;
    INSERT INTO escape_capacity_seat(node,owner,mode,request,status,until_at)
      VALUES(n,who,lane,req,'wait',now()+interval '90 seconds') ON CONFLICT DO NOTHING;
    -- Existing ready tickets returned above can complete. While live combat
    -- is lagging, new requests keep their FIFO sequence and pay no entry fee.
    SELECT * INTO seat FROM escape_capacity_seat WHERE node=n AND owner=who;
    IF lim=0 THEN
      IF (SELECT count(*) FROM (SELECT 1 FROM escape_capacity_seat WHERE node=n AND status='wait' AND seq<seat.seq LIMIT 32) first_waiters)<32 THEN RETURN 'near'; END IF;
      RETURN 'wait';
    END IF;
    SELECT (SELECT count(*) FROM escape_capacity_room WHERE node=n)
      +count(*) FILTER(WHERE mode NOT IN('classic','pro','race'))
      +(count(*) FILTER(WHERE mode='classic')+1)/2 +(count(*) FILTER(WHERE mode='pro')+1)/2
      +(count(*) FILTER(WHERE mode='race')+1)/2,
      count(*) FILTER(WHERE mode='classic'),count(*) FILTER(WHERE mode='pro'),count(*) FILTER(WHERE mode='race')
      INTO occupied,classics,pros,races FROM escape_capacity_seat WHERE node=n AND status='ready';
    INSERT INTO escape_capacity_grants(node,stamp,grants) VALUES(n,now(),0)
      ON CONFLICT(node) DO UPDATE SET stamp=now(),grants=0
      WHERE escape_capacity_grants.stamp<now()-interval '1 second';
    SELECT grants INTO grant_count FROM escape_capacity_grants WHERE node=n;
    -- An unmatched native ticket must not monopolise the last room. Its
    -- socket keeps searching; when a second player arrives, the two can use
    -- that player's room together. If both are parked and a different match
    -- took the slot, the matched callback notifies them to retry uncharged.
    IF occupied>=lim AND grant_count<4 AND (classics%2=1 OR pros%2=1 OR races%2=1) THEN
      SELECT * INTO candidate FROM escape_capacity_seat s WHERE s.node=n AND s.status='ready'
        AND s.socket IS NOT NULL AND NOT s.cancel_pending
        AND ((s.mode='classic' AND classics%2=1) OR (s.mode='pro' AND pros%2=1) OR (s.mode='race' AND races%2=1))
        AND NOT EXISTS(SELECT 1 FROM escape_capacity_seat w WHERE w.node=n AND w.mode=s.mode AND w.status='wait')
        AND EXISTS(SELECT 1 FROM escape_capacity_seat w WHERE w.node=n AND w.mode<>s.mode AND w.status='wait')
        ORDER BY s.seq DESC LIMIT 1;
      IF FOUND THEN
        UPDATE escape_capacity_seat SET status='search' WHERE node=n AND owner=candidate.owner;
        occupied=occupied-1;
        IF candidate.mode='classic' THEN classics=classics-1;
        ELSIF candidate.mode='pro' THEN pros=pros-1;
        ELSE races=races-1; END IF;
      END IF;
    END IF;
    promote=0;
    -- Each poll can promote a whole FIFO batch. When all slots are held, a
    -- compatible second human can still use the already allocated half.
    FOR i IN 1..11 LOOP
      EXIT WHEN (occupied>=lim OR grant_count+promote>=4) AND classics%2=0 AND pros%2=0 AND races%2=0;
      SELECT * INTO candidate FROM escape_capacity_seat WHERE node=n AND status='wait'
        AND ((occupied<lim AND grant_count+promote<4)
          OR (mode='classic' AND classics%2=1) OR (mode='pro' AND pros%2=1) OR (mode='race' AND races%2=1))
        ORDER BY seq LIMIT 1;
      EXIT WHEN NOT FOUND;
      complement=(candidate.mode='classic' AND classics%2=1) OR (candidate.mode='pro' AND pros%2=1)
        OR (candidate.mode='race' AND races%2=1);
      IF NOT complement THEN occupied=occupied+1; promote=promote+1; END IF;
      IF candidate.mode='classic' THEN classics=classics+1;
      ELSIF candidate.mode='pro' THEN pros=pros+1;
      ELSIF candidate.mode='race' THEN races=races+1; END IF;
      UPDATE escape_capacity_seat SET status='ready',until_at=now()+interval '75 seconds'
        WHERE node=n AND owner=candidate.owner;
    END LOOP;
    IF promote>0 THEN UPDATE escape_capacity_grants SET grants=grants+promote WHERE node=n; END IF;
    IF EXISTS(SELECT 1 FROM escape_capacity_seat WHERE node=n AND owner=who AND status='ready') THEN RETURN 'ready'; END IF;
    IF (SELECT count(*) FROM (SELECT 1 FROM escape_capacity_seat WHERE node=n AND status='wait' AND seq<seat.seq LIMIT 32) first_waiters)<32 THEN RETURN 'near'; END IF;
    RETURN 'wait';
  END $$]])
  nk.sql_exec([[CREATE OR REPLACE FUNCTION escape_capacity_start(n text, owners jsonb, lane text, reservation text, lim int)
  RETURNS boolean LANGUAGE plpgsql AS $$
  DECLARE used int; seats int;
  BEGIN
    PERFORM pg_advisory_xact_lock(1919246707,hashtext(n));
    -- Parked native searches hold no reservation. They cannot claim a fresh
    -- room during a slowdown. A pair with an already granted seat can finish.
    IF lim<0 THEN
      IF NOT EXISTS(SELECT 1 FROM escape_capacity_seat WHERE node=n AND mode=lane AND status='ready'
        AND NOT cancel_pending AND (socket IS NOT NULL OR until_at>now()) AND owner IN (SELECT jsonb_array_elements_text(owners))) THEN RETURN false; END IF;
      lim=abs(lim);
    END IF;
    SELECT count(*) INTO seats FROM escape_capacity_seat WHERE node=n AND mode=lane AND status IN ('ready','search') AND NOT cancel_pending
      AND (socket IS NOT NULL OR until_at>now()) AND owner IN (SELECT jsonb_array_elements_text(owners));
    IF seats=0 OR (lane IN ('classic','pro') AND (seats<>2 OR jsonb_array_length(owners)<>2))
      OR (lane='race' AND (seats<>jsonb_array_length(owners) OR seats>2)) THEN RETURN false; END IF;
    IF lane='race' AND jsonb_array_length(owners)=1 AND NOT EXISTS(SELECT 1 FROM escape_capacity_seat
       WHERE node=n AND owner=owners->>0 AND status='ready' AND socket IS NULL) THEN RETURN false; END IF;
    SELECT (SELECT count(*) FROM escape_capacity_room WHERE node=n)
      + count(*) FILTER(WHERE mode NOT IN ('classic','pro','race'))+(count(*) FILTER(WHERE mode='race')+1)/2
      + (count(*) FILTER(WHERE mode='classic')+1)/2 + (count(*) FILTER(WHERE mode='pro')+1)/2
      INTO used FROM escape_capacity_seat WHERE node=n AND status='ready'
        AND NOT (mode=lane AND owner IN (SELECT jsonb_array_elements_text(owners)));
    IF used>=lim AND lane='race' AND jsonb_array_length(owners)=1 AND
      (SELECT count(*) FROM escape_capacity_seat WHERE node=n AND mode='race' AND status='ready' AND owner<>owners->>0)%2=1 THEN
      -- Two compatible human tickets reserve one room between them. When both
      -- withdraw to use a bot, one can enter now and the other waits unpaid.
      UPDATE escape_capacity_seat SET status=CASE WHEN socket IS NULL THEN 'wait' ELSE 'search' END,
        until_at=CASE WHEN socket IS NULL THEN now()+interval '90 seconds' ELSE until_at END WHERE node=n AND owner=(
        SELECT owner FROM escape_capacity_seat WHERE node=n AND mode='race' AND status='ready'
          AND owner NOT IN (SELECT jsonb_array_elements_text(owners)) ORDER BY seq DESC LIMIT 1);
      IF FOUND THEN used=used-1; END IF;
    END IF;
    IF used>=lim THEN RETURN false; END IF;
    DELETE FROM escape_capacity_seat WHERE node=n AND mode=lane AND status IN ('ready','search')
      AND owner IN (SELECT jsonb_array_elements_text(owners));
    INSERT INTO escape_capacity_room(node,token) VALUES(n,reservation);
    RETURN true;
  END $$]])
  -- This node starts with a new empty match registry. Other nodes keep their leases.
  nk.sql_exec("DELETE FROM escape_capacity_room WHERE node=$1",{name})
  nk.sql_exec("DELETE FROM escape_capacity_seat WHERE node=$1",{name})
  nk.localcache_put(node_key,name)
  nk.localcache_put(budget_key,limit)
end

-- Called outside the seat lock. Compare the observed match/socket again in
-- the DELETE so a concurrently reused seat can never be released accidentally.
local function reap(n)
  local key="escape:capacity:probe"
  if nk.localcache_get(key) then return end
  nk.localcache_put(key,true,5)
  nk.sql_exec([[DELETE FROM escape_capacity_room WHERE node=$1 AND match_id IS NULL
    AND created_at<now()-interval '10 minutes']],{n})
  local rooms=sql([[SELECT token,match_id FROM escape_capacity_room WHERE node=$1 AND match_id IS NOT NULL
    AND (confirmed OR created_at<now()-interval '10 minutes')]],{n})
  for _,r in ipairs(rooms) do
    local ok,live,err=pcall(nk.match_get,r.match_id)
    if ok and not live and not err then nk.sql_exec("DELETE FROM escape_capacity_room WHERE node=$1 AND token=$2 AND match_id=$3",{n,r.token,r.match_id}) end
  end
  local seats=sql([[SELECT owner,socket FROM escape_capacity_seat
    WHERE node=$1 AND socket IS NOT NULL AND until_at<now() LIMIT 64]],{n})
  for _,s in ipairs(seats) do
    local ok,presences=pcall(nk.stream_user_list,{mode=0,subject=s.owner},true,true)
    if ok and type(presences)=="table" then
      local live=false
      for _,p in ipairs(presences) do if p.session_id==s.socket then live=true;break end end
      if live then nk.sql_exec("UPDATE escape_capacity_seat SET until_at=now()+interval '60 seconds' WHERE node=$1 AND owner=$2 AND socket=$3",{n,s.owner,s.socket})
      else nk.sql_exec("DELETE FROM escape_capacity_seat WHERE node=$1 AND owner=$2 AND socket=$3",{n,s.owner,s.socket}) end
    end
  end
end

function M.queued()
  return {ok=false,err="capacity_queued",queued=true,retry_after_seconds=8}
end
function M.take(uid,mode,request)
  assert(type(uid)=="string" and uid~="" and modes[mode],"invalid_capacity_request")
  local n=node()
  if mode=="mine_turn" then
    -- These floors take turns on demand. Only pressure from a lagging battle
    -- and cancellation of this exact request can prevent a new purchase.
    local rows=sql([[SELECT 1 FROM escape_capacity_seat WHERE node=$1 AND owner=$2
      AND mode=$3 AND request=$4 AND status='cancelled' AND until_at>now()]],{n,uid,mode,request or ""})
    if rows[1] then return "cancelled" end
    return nk.localcache_get(pressure_key) and "near" or "ready"
  end
  reap(n)
  local budget=nk.localcache_get(pressure_key) and 0 or maximum()
  local rows=sql("SELECT escape_capacity_take($1,$2,$3,$4,$5) AS state",{n,uid,mode,request or "",budget})
  return assert(rows[1].state)
end
function M.before(uid,mode,request)
  if request~=nil and (type(request)~="string" or #request<1 or #request>80 or not request:match("^[%w_-]+$")) then return false end
  local state=M.take(uid,mode,request)
  return state=="ready"
end
function M.pin(uid,mode,socket,ticket,request)
  if not socket or socket=="" or not ticket or ticket=="" then return false end
  local rows=sql([[UPDATE escape_capacity_seat SET socket=$4,ticket=$5,until_at=now()+interval '60 seconds'
     WHERE node=$1 AND owner=$2 AND mode=$3 AND status IN('ready','search') AND NOT cancel_pending
       AND ($6='' OR request=$6) RETURNING owner]],{node(),uid,mode,socket,ticket,request or ""})
  return #rows==1
end
function M.unpin(uid,socket,ticket)
  if not ticket or ticket=="" then return end
  nk.sql_exec([[UPDATE escape_capacity_seat SET socket=NULL,ticket=NULL,status=CASE WHEN cancel_pending THEN 'cancelled' WHEN status='search' THEN 'wait' ELSE status END,
    until_at=now()+CASE WHEN cancel_pending OR status='search' THEN interval '90 seconds' ELSE interval '75 seconds' END
    WHERE node=$1 AND owner=$2 AND socket=$3 AND ticket=$4]],{node(),uid,socket,ticket})
end
function M.cancel(uid,mode,request)
  if not request or request=="" then
    nk.sql_exec("DELETE FROM escape_capacity_seat WHERE node=$1 AND owner=$2 AND mode=$3 AND socket IS NULL",{node(),uid,mode})
  else
    -- A cancellation may arrive before its first poll. Remember that attempt
    -- without replacing a different/newer attempt by the same player.
    nk.sql_exec([[INSERT INTO escape_capacity_seat(node,owner,mode,request,status,until_at,cancel_pending)
      VALUES($1,$2,$3,$4,'cancelled',now()+interval '90 seconds',true)
      ON CONFLICT(node,owner) DO UPDATE SET cancel_pending=true,
        status=CASE WHEN escape_capacity_seat.socket IS NULL THEN 'cancelled' ELSE escape_capacity_seat.status END,
        until_at=now()+interval '90 seconds'
      WHERE escape_capacity_seat.mode=$3 AND escape_capacity_seat.request=$4]],{node(),uid,mode,request})
  end
end
function M.bind(token,match_id)
  local rows=sql([[UPDATE escape_capacity_room SET match_id=$2,created_at=now()
    WHERE token=$1 AND match_id IS NULL RETURNING token]],{token,match_id})
  assert(#rows==1,"capacity_reservation_lost")
end
function M.release(token)
  if token then nk.sql_exec("DELETE FROM escape_capacity_room WHERE token=$1",{token}) end
end
function M.claim(mode,owners)
  local token=nk.uuid_v4()
  local budget=maximum()
  if nk.localcache_get(pressure_key) then budget=-budget end
  local rows=sql("SELECT escape_capacity_start($1,$2::jsonb,$3,$4,$5) AS granted",
    {node(),nk.json_encode(owners),mode,token,budget})
  return rows[1].granted and token or nil
end
function M.with_claim(token,fn)
  local ok,result=pcall(fn)
  nk.sql_exec("DELETE FROM escape_capacity_room WHERE token=$1 AND match_id IS NULL",{token})
  if not ok then error(result) end
  return result
end
function M.create(setup,fn)
  local mode,owners
  if setup.arena_mirror then mode="arena"
  elseif setup.global_boss then mode=setup.global_boss.practice and "practice" or "boss"
  elseif setup.friendly_match then mode="friendly"
  elseif setup.pvp_race then mode="race"
  elseif setup.mode=="pve" then mode="mine"
  else mode=setup.pvp_pro and "pro" or "classic" end
  if setup.capacity_owner then owners={setup.capacity_owner}
  elseif setup.owner_user_id then owners={setup.owner_user_id}
  else
    owners={}
    for _,u in ipairs(setup.invited or {}) do owners[#owners+1]=(u.presence or u).user_id end
  end
  if #owners==0 then return nil,"capacity_queued" end
  -- Later rounds of an existing tournament can obtain another admission on
  -- demand. Both human competitors may already have paid their bracket fee.
  if mode=="arena" then
    for _,uid in ipairs(owners) do if M.before(uid,mode) then break end end
  end
  local token=setup.capacity_token or M.claim(mode,owners)
  if not token then return nil,"capacity_queued" end
  setup.capacity_token=token
  local ok,mid=pcall(fn,setup)
  if ok and mid then
    nk.sql_exec("UPDATE escape_capacity_room SET confirmed=true WHERE token=$1 AND match_id=$2",{token,mid})
    return mid
  end
  M.release(token)
  if not ok then nk.logger_error("authoritative match creation failed: "..tostring(mid)) end
  return nil,"match_create_failed"
end
function M.rpc(ctx,payload,cancel)
  local ok,p=pcall(nk.json_decode,payload or "{}")
  if not ok or type(p)~="table" or not modes[p.mode] or type(p.request_id)~="string"
    or #p.request_id<1 or #p.request_id>80 or not p.request_id:match("^[%w_-]+$") then
    return nk.json_encode({ok=false,err="bad_payload"})
  end
  if cancel then M.cancel(ctx.user_id,p.mode,p.request_id); return nk.json_encode({ok=true}) end
  local state=M.take(ctx.user_id,p.mode,p.request_id)
  if state=="cancelled" then return nk.json_encode({ok=false,err="capacity_cancelled"}) end
  return nk.json_encode({ok=true,ready=state=="ready",queued=state~="ready",retry_after_seconds=state=="near" and 3 or 35})
end
return M
