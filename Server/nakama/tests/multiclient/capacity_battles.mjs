// Gameplay component of the disposable native_windows_stack.py capacity fixture.
// The fixture owner authenticates unique new players and keeps their WS sessions open.
import http from 'node:http';
import { randomUUID } from 'node:crypto';
import { setMaxListeners } from 'node:events';
import { performance } from 'node:perf_hooks';
import { setTimeout as delay } from 'node:timers/promises';

const host = '127.0.0.1';
const port = 28353;
const deadline = 10000;
function transient(e) {
  return /^(deadline|http_(408|429|500|502|503|504)|socket hang up|read ECONNRESET|connect ECONNREFUSED)$/.test(e.message);
}

function guard(config, actors) {
  if (config?.name !== 'escape-test' || config.socket?.address !== host || config.socket.port !== port ||
      config.console?.username !== 'test-admin' || config.console.port !== 28351 ||
      config.database?.address?.length !== 1 ||
      !config.database.address[0].endsWith('@127.0.0.1:28432/escape_test?sslmode=disable')) {
    throw Error('Expected the disposable native Escape fixture');
  }
  const ids = new Set();
  for (const actor of actors) {
    const url = new URL(actor.socket.url);
    const uid = JSON.parse(Buffer.from(actor.token.split('.')[1], 'base64url')).uid;
    if (url.origin !== 'ws://127.0.0.1:28353' || url.pathname !== '/ws' ||
        url.searchParams.get('token') !== actor.token || !uid || ids.has(uid) || actor.socket.readyState !== 1) {
      throw Error('Expected unique connected local fixture players');
    }
    ids.add(uid);
  }
}

// Return a legal swap on the public 6 x 6 board. A legal new line must
// pass through one of the two moved cells because the board already settled.
function swapFor(board) {
  const line = (x, y) => {
    const value = board[6 * y + x];
    if (!(value > 0)) return false;
    for (const [dx, dy] of [[1, 0], [0, 1]]) {
      let size = 1;
      for (const dir of [-1, 1]) {
        let a = x + dir * dx, b = y + dir * dy;
        while (a >= 0 && a < 6 && b >= 0 && b < 6 && board[6 * b + a] === value) {
          size++;
          a += dir * dx;
          b += dir * dy;
        }
      }
      if (size >= 3) return true;
    }
    return false;
  };
  for (let y = 0; y < 6; y++) {
    for (let x = 0; x < 6; x++) {
      for (const [a, b] of [[x + 1, y], [x, y + 1]]) {
        if (a === 6 || b === 6) continue;
        const i = 6 * y + x, j = 6 * b + a;
        if (board[i] === board[j]) continue;
        [board[i], board[j]] = [board[j], board[i]];
        const valid = line(x, y) || line(a, b);
        [board[i], board[j]] = [board[j], board[i]];
        if (valid) return {actionType: 1, fromX: x, fromY: y, toX: a, toY: b};
      }
    }
  }
}

function httpRpc(agent, signal, actor, name, payload) {
  const body = JSON.stringify(JSON.stringify(payload));
  return new Promise((resolve, reject) => {
    const req = http.request({hostname: host, port, agent, signal, method: 'POST', path: '/v2/rpc/' + name,
      headers: {'Authorization': 'Bearer ' + actor.token, 'Content-Type': 'application/json',
        'Content-Length': Buffer.byteLength(body)}}, res => {
      let raw = '';
      res.setEncoding('utf8');
      res.on('data', chunk => { raw += chunk; });
      res.on('error', reject);
      res.on('end', () => {
        try {
          if (res.statusCode !== 200) throw Error('http_' + res.statusCode);
          const value = JSON.parse(JSON.parse(raw).payload);
          if (value.ok === false && value.err !== 'capacity_queued') throw Error(String(value.err || 'rejected'));
          resolve(value);
        } catch (e) { reject(e); }
      });
    });
    const timer = setTimeout(() => req.destroy(Error('deadline')), deadline);
    req.on('close', () => clearTimeout(timer));
    req.on('error', reject);
    req.end(body);
  });
}

function counters() {
  return {launches: 0, capacityPolls:0, transientPollErrors:0, queuedResponses:0, usersEverQueued:0, admissionsAfterWait:0,
    confirmedSwapsDuringQueue:0, tickets: 0, catalogs: 0, paidEntries: 0, energySpent: 0, matchedPlayers: 0,
    joins: 0, firstBoards: 0, readySent: 0, swapsSent: 0, swapsVerified: 0, botActions: 0,
    playersWithVerifiedSwap: 0, matchesWithVerifiedSwap: 0, completedPlayers: 0, closed: 0,
    replacedSockets: 0, resumedRooms: 0, resumedEntries: 0, mineResyncs:0, mineRetries:0,
    reconciledInactive:0, recoveryChecks:0, recoverySnapshots:0,
    selectionReceived:0, selectionEcho:0, errored: 0, errors: {}, swapLatencyMs: [], admissionWaitMs: []};
}

export async function runRoleBattles({config, pvp, mine, durationSeconds, roleRampSeconds, turnMine = false, classicOnly = false,
    arenaConcedeSeconds = 85, onSample = () => {}, onPvpSwap, shouldStop = () => false}) {
  if (!Number.isFinite(durationSeconds) || durationSeconds < 5 || durationSeconds > 720 ||
      pvp.length > 1000 || mine.length > 500 || pvp.length % 2) throw Error('Invalid local capacity scenario');
  guard(config, [...pvp, ...mine]);
  const started = performance.now();
  if (roleRampSeconds !== undefined && (!Number.isFinite(roleRampSeconds) || roleRampSeconds < 1 || roleRampSeconds >= durationSeconds))
    throw Error('Invalid local role ramp');
  const rampMs = roleRampSeconds === undefined
    ? Math.min(60000, durationSeconds * 350, Math.max(pvp.length, mine.length) * 60)
    : roleRampSeconds*1000;
  const agent = new http.Agent({keepAlive: true, maxSockets: Math.max(pvp.length + mine.length, 1)});
  const stop = new AbortController();
  // A single test cancellation signal intentionally fans out to concurrent HTTP requests.
  setMaxListeners(0, stop.signal);
  const stats = {pvp: counters(), mine: counters()};
  const states = [];
  const tasks = new Set();
  const lastVerifiedMove = new Map();
  const arenas = new Map();
  const tournamentPlayers = new Map(pvp.filter(a=>a.arena).map(a=>[a.id,a.arena.bet_tier]));
  let seq = 0;
  let stopped = false;
  let queueOccupied = false;
  const peak = {pvpPairs: 0, mineBattles: 0, battlePlayers: 0, movingPlayers: 0};
  let bestJointSample;
  const work = (s, task) => {
    tasks.add(task);
    s.inFlight++;
    task.finally(() => { tasks.delete(task); s.inFlight--; }).catch(() => {});
  };
  const error = (s, phase, reason) => {
    if (stopped) return;
    const key = phase + '/' + String(reason?.message || reason || 'error').slice(0, 96);
    s.c.errors[key] = (s.c.errors[key] || 0) + 1;
  };
  function rpc(s, name, data) {
    return httpRpc(agent, stop.signal, s.actor, name, {session_epoch: s.epoch, ...data});
  }
  function command(s, name, payload) {
    if (s.socket !== s.actor.socket || s.socket.readyState !== 1 || s.phase === 'closed') throw Error('socket_closed');
    const cid = 'battle-' + (++seq);
    return new Promise((resolve, reject) => {
      const end = (msg, issue) => {
        clearTimeout(timer);
        s.pending.delete(cid);
        if (issue || msg?.error) reject(Error(issue || (/capacity_queued/.test(msg.error.message || '')
          ? 'capacity_queued' : 'nakama_' + msg.error.code)));
        else resolve(msg);
      };
      const timer = setTimeout(() => end(null, 'deadline'), deadline);
      s.pending.set(cid, end);
      try {s.socket.send(JSON.stringify({cid, [name]: payload}));}
      catch {end(null, 'socket_closed');}
    });
  }
  function send(s, opcode, payload) {
    if (s.turnMine) {
      work(s, mineCommand(s,opcode,payload).catch(e=>fail(s,'mine_command',e)));
      return;
    }
    s.socket.send(JSON.stringify({match_data_send: {match_id: s.mid, op_code: String(opcode),
      data: payload ? Buffer.from(JSON.stringify(payload)).toString('base64') : ''}}));
  }
  function fail(s, phase, issue) {
    if (stopped || s.phase === 'failed' || s.phase === 'closed') return;
    error(s, phase, issue);
    s.c.errored++;
    s.phase = 'failed';
    clearTimeout(s.timer);
  }
  function schedule(s, ms, fn) {
    clearTimeout(s.timer);
    if (!stopped) s.timer = setTimeout(() => {
      if (!stopped && !s.didClose && s.socket === s.actor.socket && s.socket.readyState === 1) {
        work(s, Promise.resolve().then(fn).catch(e => fail(s, s.phase, e)));
      }
    }, ms);
  }
  async function join(s, mid) {
    const socket=s.socket;
    s.mid = mid;
    s.phase = 'join';
    if (s.turnMine) {
      if (!mid.startsWith('mine-turn:')) throw Error('expected_turn_based_mine');
      s.joined=true; s.c.joins++;
      return mineCommand(s,0);
    }
    let answer;
    try {answer = await command(s,'match_join',{match_id:mid,metadata:{session_epoch:String(s.epoch)}});}
    catch (e) {
      if (classicOnly && s.role==='pvp' && !s.didClose && !stopped && s.mid===mid && s.socket===socket &&
          (transient(e) || ['nakama_4','nakama_5','nakama_7'].includes(e.message))) {
        error(s,'join_reconcile',e);
        return scheduleRecovery(s,mid);
      }
      if (!stopped && !s.didClose && transient(e) && (s.joinRetries || 0)<3) {
        s.joinRetries=(s.joinRetries || 0)+1;
        return schedule(s,1500,()=>join(s,mid));
      }
      throw e;
    }
    if (s.didClose || stopped || s.mid!==mid || s.socket!==socket) return;
    if (answer.match?.match_id !== mid) throw Error('unexpected_match');
    s.joinRetries=0;
    s.joined = true;
    s.c.joins++;
    if (s.phase === 'join') s.phase = 'await_board';
    if (s.recovering) {
      s.recovering=false;
      s.c.recoverySnapshots++;
      send(s,16,{});
    }
  }
  // A replaced socket can miss GameOver. Ask the same authenticated recovery
  // RPC as Unity before trying the old match or reserving another ticket.
  function scheduleRecovery(s,mid) {
    if (s.recoveryTimer || s.didClose || stopped) return;
    const socket=s.socket;
    s.recovering=true;
    s.joined=false;
    s.phase='recover';
    const attempts=s.recoveryAttempts || 0;
    if (attempts>=5) return fail(s,'recover','retry_limit');
    s.recoveryAttempts=attempts+1;
    const delayMs=attempts ? Math.min(8000,1000*2**(attempts-1)) : 0;
    s.recoveryTimer=setTimeout(()=>{
      s.recoveryTimer=null;
      if (stopped || s.didClose || s.socket!==socket || s.actor.socket!==socket || s.mid!==mid) return;
      work(s,(async()=>{
        s.epoch=s.actor.epoch;
        s.c.recoveryChecks++;
        const reply=await rpc(s,'duel_match3_recover',{match_id:mid});
        if (stopped || s.didClose || s.socket!==socket || s.actor.socket!==socket || s.mid!==mid) return;
        if (!reply.ok || reply.match_id!==mid) throw Error('unexpected_recovery_reply');
        if (reply.active===true) {
          await join(s,mid);
        } else if (reply.active===false && !reply.pending_admission) {
          s.c.reconciledInactive++;
          resetEntry(s);
        } else throw Error('pending_recovery');
      })().catch(e=>{
        if (stopped || s.didClose || s.socket!==socket || s.actor.socket!==socket || s.mid!==mid) return;
        error(s,'recovery',e);
        if (transient(e) || ['pending_recovery','match_signal_unavailable','result_pending','match_unavailable',
            'match_probe_unavailable','recovery_storage_unavailable'].includes(e.message)) scheduleRecovery(s,mid);
        else fail(s,'recover',e);
      }));
    },delayMs);
  }
  async function mineCommand(s, op, data) {
    const mid=s.mid;
    const message={match_id:mid,revision:s.revision ?? 0,op_code:op,
      request_id:randomUUID(),data:data ? JSON.stringify(data) : ''};
    let reply;
    for (let attempt=0; ; attempt++) {
      try {reply=await rpc(s,'duel_mine_turn',message); break;}
      catch (e) {
        if (e.message==='revision_conflict' && op!==0) {
          s.swap=null; s.c.mineResyncs++;
          return schedule(s,200,()=>mineCommand(s,0));
        }
        if (stopped || s.didClose) return;
        if (attempt>=3) {
          if (e.message==='turn_busy' || transient(e)) {
            s.swap=null; s.c.mineResyncs++; s.phase='mine_recover';
            return schedule(s,2000,()=>mineCommand(s,0));
          }
          throw e;
        }
        if (!transient(e) && !['turn_busy','turn_unavailable'].includes(e.message)) throw e;
        s.c.mineRetries++;
        await delay(200*(2**attempt));
      }
    }
    if (stopped || s.didClose || mid!==s.mid) return;
    if (!reply.ok || !Number.isInteger(reply.revision)) throw Error(reply.err || 'invalid_mine_revision');
    s.revision=reply.revision;
    for (const event of Array.isArray(reply.events) ? reply.events : []) {
      const payload=typeof event.data==='string' ? JSON.parse(event.data) : event.data;
      if (Number(event.op_code)===10) board(s,payload);
      if (Number(event.op_code)===14) {
        if (payload.reason!=='turn_expired') throw Error(payload.reason || 'mine_action_rejected');
        s.swap=null; s.c.mineResyncs++;
        return schedule(s,200,()=>mineCommand(s,0));
      }
      if (Number(event.op_code)===11) {endMatch(s,payload); return;}
    }
    if (s.latest && !s.latest.turnPaused && s.latest.activeUserId!==s.uid)
      schedule(s, Math.max(100,Number(reply.next_poll_ms)||1000),()=>mineCommand(s,0));
  }
  async function pollTournament(s) {
    s.phase='tournament_bracket';
    if (s.pollingBracket) return;
    s.pollingBracket=true;
    let status;
    try {
      status=await rpc(s,'duel_arena_queue_poll',{...s.actor.arena,bracket_updates:1,
        known_id:s.bracket?.id || '',known_revision:s.bracket?.revision || 0});
    } catch (e) {
      if (!transient(e)) throw e;
      s.c.transientPollErrors++;
      return schedule(s,2000+(s.index%8)*71,()=>pollTournament(s));
    } finally {s.pollingBracket=false;}
    if (stopped || s.didClose) return;
    const t=status.unchanged_id && s.bracket?.id===status.unchanged_id
      ? {...s.bracket,countdown_left:status.countdown_left} : status.tournament;
    s.bracket=t;
    if (t?.active && !t.eliminated) {
      if (!arenas.has(t.id)) arenas.set(t.id,{id:t.id,stake:s.actor.arena.bet_tier,humanIds:new Set(),rounds:new Map(),finished:new Set()});
      const arena=arenas.get(t.id);
      s.arenaId=t.id;
      for (const [stage,pairs] of [['qf',t.qf],['sf',t.sf],['final',t.final_pairs]]) {
        for (const pair of Array.isArray(pairs) ? pairs : []) {
          for (const uid of [pair.uid_a,pair.uid_b].filter(Boolean)) {
            if (tournamentPlayers.get(uid)!==arena.stake) throw Error('unexpected_bracket_participant');
            arena.humanIds.add(uid);
          }
          if (pair.match_id) arena.rounds.set(pair.match_id,stage);
        }
      }
      if (t.join_match_id && t.join_match_id!==s.lastFinished) return join(s,t.join_match_id);
    } else if (t?.eliminated || (s.arenaId && !t?.active)) {
      s.arenaDone=true;
      return launch(s);
    }
    const next=s.bracketDirty ? 160 : t?.countdown_left>0 ? Math.min(4400,t.countdown_left*1000)+100 : 4050+(s.index%8)*70;
    s.bracketDirty=false;
    schedule(s,next,()=>pollTournament(s));
  }
  async function launch(s) {
    if (!s.capacityId) {
      s.capacityId = randomUUID(); s.spendId = randomUUID().replaceAll('-', '');
      s.c.launches++;
    }
    // Unity opens the game after its first validated connection heartbeat.
    // That packet already carries the epoch; an extra RPC per launch would
    // measure a request the new client never makes.
    if (!Number.isInteger(s.actor.epoch) || !(s.actor.lastGuard >= performance.now()-15000)) {
      s.phase = 'await_login';
      return schedule(s, 400, () => launch(s));
    }
    s.epoch = s.actor.epoch;
    if (s.actor.arena && !s.arenaDone) return pollTournament(s);
    const mode = s.turnMine ? 'mine_turn' : s.role === 'mine' ? 'mine' : s.rules;
    s.c.capacityPolls++;
    let access;
    try {
      access = await rpc(s,'duel_match_capacity_wait',{mode,request_id:s.capacityId});
      s.pollFailures = 0;
    } catch (err) {
      if (!transient(err)) throw err;
      if (s.didClose || stopped) return;
      s.phase = 'retry_poll';
      s.c.transientPollErrors++;
      s.pollFailures = Math.min(3, (s.pollFailures || 0) + 1);
      return schedule(s, s.pollFailures*6000 + (s.index%17)*83, () => launch(s));
    }
    if (s.didClose || stopped) return;
    if (access.queued && !access.ready) return waitForCapacity(s,access);
    if (access.ready !== true) throw Error('unexpected capacity response');
    if (s.hasWaited) {
      s.c.admissionsAfterWait++;
      s.c.admissionWaitMs.push(performance.now()-s.queueStarted);
      s.hasWaited=false;
    }
    if (s.role === 'pvp') {
      s.phase = 'queue';
      const rules = s.rules;
      let msg;
      try {
        msg = await command(s, 'matchmaker_add', {min_count: 2, max_count: 2, count_multiple: 1,
          query: '+properties.mode:match3 +properties.rules:' + rules,
          string_properties: {mode: 'match3', rules, capacity_request_id:s.capacityId}});
      } catch (err) {
        if (err.message === 'capacity_queued') return waitForCapacity(s,{});
        throw err;
      }
      if (!msg.matchmaker_ticket?.ticket) throw Error('missing_ticket');
      s.ticket = msg.matchmaker_ticket.ticket;
      s.c.tickets++;
      return;
    }
    s.phase = 'mine_catalog';
    const catalog = await rpc(s, 'duel_match3_pve_catalog_get', {difficulty: 'easy'});
    if (s.didClose || stopped) return;
    s.c.catalogs++;
    const floor = catalog.mine_floors?.findLast(f => f.unlocked && f.respawn_left_seconds === 0);
    if (!floor) {
      s.phase = 'mine_respawn';
      const available = catalog.mine_floors?.filter(f => f.unlocked && f.respawn_left_seconds > 0);
      if (!available?.length) throw Error('no_accessible_floor');
      return schedule(s, Math.max(1000, Math.min(...available.map(f => f.respawn_left_seconds)) * 1000), () => launch(s));
    }
    s.phase = 'mine_create';
    const result = await rpc(s, 'duel_match3_pve_create', {bot_id: floor.bot_id, floor: floor.floor,
      difficulty: 'easy', request_id:s.spendId, capacity_request_id:s.capacityId, ...(s.turnMine ? {turn_protocol:1} : {}), relic_catalog_version: 2});
    if (s.didClose || stopped) return;
    if (result.queued || result.err === 'capacity_queued') return waitForCapacity(s,result);
    if (!result.match_id || result.bot_id !== floor.bot_id) throw Error('missing_mine_match');
    const delta = catalog.progression?.energy - result.energy;
    if (Number.isFinite(delta) && delta > 0) {
      s.c.paidEntries++;
      s.c.energySpent += delta;
    }
    await join(s, result.match_id);
  }
  function waitForCapacity(s,response) {
    s.phase = 'capacity_wait';
    if (!s.hasWaited) s.queueStarted = performance.now();
    s.hasWaited = true; s.c.queuedResponses++;
    if (!s.everQueued) {s.everQueued=true; s.c.usersEverQueued++;}
    const interval = Math.max(1,Math.min(60,Number(response.retry_after_seconds)||8));
    schedule(s,interval*1000+(s.index%31)*37,()=>launch(s));
  }

  function whenPlayable(s, data, action) {
    if (s.latest !== data) return;
    if (!(s.actor.lastGuard >= performance.now()-15000)) {
      return schedule(s,250,()=>whenPlayable(s,data,action));
    }
    action();
  }

  function board(s, data) {
    if (!Array.isArray(data.board) || data.board.length !== 36 || !data.activeUserId) return;
    if (s.recovering && !s.joined) return;
    if (s.recoveryAttempts && s.joined) s.recoveryAttempts=0;
    if (s.snapshotDue && data.actionType===0) {
      s.swap=null; // It was never acknowledged; never credit this move.
      s.snapshotDue=null;
    }
    if (!s.hasBoard) {s.hasBoard = true; s.c.firstBoards++;}
    s.phase = 'playing';
    if (s.swap && data.actionType === 1 && data.actionActorUserId === s.uid &&
        data.serverNowUnixMs >= s.swap.serverTime && ['fromX','fromY','toX','toY'].every(k => data[k] === s.swap.move[k])) {
      s.c.swapsVerified++;
      if (queueOccupied) s.c.confirmedSwapsDuringQueue++;
      const received = performance.now();
      s.c.swapLatencyMs.push(received - s.swap.at);
      if (onPvpSwap && s.role === 'pvp') onPvpSwap(s.swap.at-started, received-started, s.mid);
      if (!s.hasVerifiedMove) {
        s.hasVerifiedMove = true;
        s.c.playersWithVerifiedSwap++;
      }
      if (!lastVerifiedMove.has(s.mid)) s.c.matchesWithVerifiedSwap++;
      lastVerifiedMove.set(s.mid, performance.now());
      if (s.arenaId && !s.arenaDone && performance.now()-started > arenaConcedeSeconds*1000 && !s.conceded) {
        // Complete all bracket transitions within the fixed window. A real
        // acknowledged swap is required before a participant can concede.
        s.conceded=true;
        send(s,12);
      }
      s.swap = null;
      s.snapshotDue=null;
    }
    if (s.role === 'mine' && data.actionType > 0 && data.actionActorUserId && data.actionActorUserId !== s.uid &&
        s.botStamp !== data.serverNowUnixMs) {
      s.c.botActions++;
      s.botStamp = data.serverNowUnixMs;
    }
    if (!data.turnPaused && data.turnEndsAtUnixMs > 0) s.ready = true;
    s.latest = data;
    if (data.activeUserId !== s.uid && (s.role !== 'mine' || !data.turnPaused)) return;
    // Leave time for the board animations and normal human decision making.
    if (data.turnPaused) {
      schedule(s, 550 + (s.index % 13) * 45, () => whenPlayable(s,data,()=>{
        send(s, 17); s.c.readySent++;
      }));
    } else if (data.turnEndsAtUnixMs > 0 && !s.swap) {
      schedule(s, 1300 + (s.index % 19) * 95, () => whenPlayable(s,data,()=>{
        if (s.swap) return;
        const move = swapFor(data.board);
        if (!move) throw Error('no_legal_swap');
        s.swap = {move, at: performance.now(), serverTime: data.serverNowUnixMs};
        send(s, 13, move);
        s.c.swapsSent++;
      }));
    }
  }
  function endMatch(s,data) {
    if (s.arenaId && !s.arenaDone) {
      const arena=arenas.get(s.arenaId);
      if (!arena.rounds.has(s.mid) || !arena.humanIds.has(data.winnerUserId)) throw Error('invalid_tournament_finish');
      arena.finished.add(s.mid);
      if (data.winnerUserId!==s.uid || arena.rounds.get(s.mid)==='final') s.arenaDone=true;
    }
    s.c.completedPlayers++;
    resetEntry(s);
  }
  function resetEntry(s) {
    clearTimeout(s.recoveryTimer); s.recoveryTimer=null;
    s.lastFinished=s.mid;
    s.bracket=null;
    s.conceded=false;
    lastVerifiedMove.delete(s.mid);
    s.mid = null;
    s.capacityId = s.spendId = s.revision = null;
    s.hasBoard = s.ready = s.joined = false;
    s.recoveryAttempts=0; s.recovering=false; s.snapshotDue=null; s.ticket=null;
    s.latest = s.swap = null;
    s.phase = 'intermission';
    schedule(s, 4000 + (s.index % 10) * 180, () => launch(s));
  }
  function receive(s, event) {
    if (stopped) return;
    try {
      const m = JSON.parse(event.data);
      if (m.cid && s.pending.has(m.cid)) {s.pending.get(m.cid)(m); return;}
      if (s.phase === 'failed' || s.phase === 'closed') return;
      if (s.role === 'pvp' && !s.mid) {
        for (const n of m.notifications?.notifications || []) {
          if (Number(n.code)===10032 && s.phase==='tournament_bracket' && !s.arenaDone) {
            if (s.pollingBracket) s.bracketDirty=true;
            else schedule(s,120+s.index*11,()=>pollTournament(s));
          }
          if (Number(n.code) !== 10048) continue;
          const data = typeof n.content === 'string' ? JSON.parse(n.content) : n.content;
          if (data?.request_id === s.capacityId && (!data.ticket || data.ticket === s.ticket)) {
            s.ticket = null;
            return waitForCapacity(s,{});
          }
        }
      }
      if (m.matchmaker_matched && s.role === 'pvp' && !s.mid) {
        if (!m.matchmaker_matched.match_id) {
          s.ticket = null;
          return waitForCapacity(s,{});
        }
        s.c.matchedPlayers++;
        work(s, join(s, m.matchmaker_matched.match_id).catch(e => fail(s, 'join', e)));
      }
      const md = m.match_data;
      if (!s.mid || md?.match_id !== s.mid) return;
      const op = Number(md.op_code);
      if (op===15) {
        if (md.presence?.user_id===s.uid) s.c.selectionEcho++;
        else s.c.selectionReceived++;
      }
      if (![10, 11, 14].includes(op)) return;
      const data = JSON.parse(Buffer.from(md.data, 'base64').toString('utf8'));
      if (op === 10) board(s, data);
      else if (op===14 && ['turn_expired','not_your_turn','turn_paused'].includes(data.reason)) {
        error(s,'resync_after_rejection',data.reason);
        s.swap=null;
        send(s,16,{});
      }
      else if (op === 14) fail(s, 'action_rejected', data.reason || data.error || 'rejected');
      else endMatch(s,data);
    } catch (e) {fail(s, 'receive', e);}
  }
  function sample() {
    const pairs = new Map();
    const recentPairs = new Map();
    const activeArenas = new Set();
    let tournamentPairs = 0;
    let mineBattles = 0, movingMines = 0;
    const cutoff = performance.now() - 15000;
    const phases = {pvp: {}, mine: {}};
    for (const s of states) {
      if (s.actor.socket !== s.socket && s.actor.socket.readyState === 1 && !s.inFlight &&
          s.actor.lastGuard >= performance.now()-15000) {
        s.close();
        s.socket.removeEventListener('message', s.receive);
        s.socket.removeEventListener('close', s.close);
        s.socket = s.actor.socket;
        s.didClose = false;
        s.joined = s.ready = s.hasBoard = false;
        s.latest = s.swap = null;
        s.socket.addEventListener('message', s.receive);
        s.socket.addEventListener('close', s.close);
        s.c.replacedSockets++;
        if (s.mid) {
          s.c.resumedRooms++;
          if (classicOnly && s.role==='pvp') scheduleRecovery(s,s.mid);
          else schedule(s, 0, () => join(s, s.mid));
        } else {
          s.c.resumedEntries++;
          s.phase = 'resume_entry';
          schedule(s, 0, () => launch(s));
        }
      }
      // The actor never resends a lost swap. A fresh authoritative snapshot
      // either clears the pending input or recovery establishes a terminal room.
      const t=performance.now();
      if (classicOnly && s.role==='pvp' && s.swap && s.joined && !s.recovering && !s.inFlight &&
          s.phase==='playing' && s.actor.lastGuard>=t-15000 && s.socket===s.actor.socket && s.socket.readyState===1) {
        if (s.snapshotDue && t-s.snapshotDue>12000) {
          scheduleRecovery(s,s.mid);
        } else if (!s.snapshotDue && t-s.swap.at>12000) {
          s.snapshotDue=t; s.c.recoverySnapshots++; send(s,16,{});
        }
      }
      const grouped = phases[s.role];
      grouped[s.phase] = (grouped[s.phase] || 0) + 1;
      if (s.phase !== 'playing' || !s.joined || !s.ready || !s.hasBoard || s.socket.readyState !== 1 ||
          !(s.actor.lastGuard >= performance.now()-15000)) continue;
      // Count movement only when an actual local player's attempted swap received
      // a coordinate-matching authoritative acknowledgement in this exact match.
      const verifiedAt = lastVerifiedMove.get(s.mid);
      const moved = verifiedAt != null && verifiedAt >= cutoff;
      if (s.role === 'mine') {
        mineBattles++;
        if (moved) movingMines++;
      } else {
        pairs.set(s.mid, (pairs.get(s.mid) || 0) + 1);
        if (moved) recentPairs.set(s.mid, (recentPairs.get(s.mid) || 0) + 1);
      }
    }
    const pvpPairs = [...pairs.values()].filter(count => count === 2).length;
    queueOccupied = Boolean(phases.pvp.capacity_wait || phases.mine.capacity_wait);
    const battlePlayers = 2 * pvpPairs + mineBattles;
    const movingPairs = [...recentPairs.values()].filter(count => count === 2).length;
    for (const [id,arena] of arenas) {
      for (const mid of arena.rounds.keys()) if (recentPairs.get(mid)===2) {
        activeArenas.add(id); tournamentPairs++;
      }
    }
    const movingPlayers = 2 * movingPairs + movingMines;
    peak.pvpPairs = Math.max(peak.pvpPairs, pvpPairs);
    peak.mineBattles = Math.max(peak.mineBattles, mineBattles);
    peak.battlePlayers = Math.max(peak.battlePlayers, battlePlayers);
    peak.movingPlayers = Math.max(peak.movingPlayers, movingPlayers);
    const elapsed = Math.round(performance.now() - started);
    if (!bestJointSample || battlePlayers > bestJointSample.battlePlayers) {
      bestJointSample = {elapsed, battlePlayers, mineBattles, pvpPairs, movingPlayers, movingPairs, movingMines};
    }
    return {elapsed, pvpPairs, mineBattles, battlePlayers, movingPairs, movingMines, movingPlayers, phases,
      activeTournaments:activeArenas.size,tournamentPairs,
      pvpSwaps: stats.pvp.swapsVerified, mineSwaps: stats.mine.swapsVerified};
  }
  let last;
  try {
    for (const [role, roster] of [['pvp', pvp], ['mine', mine]]) {
      for (const [index, actor] of roster.entries()) {
        const s = {role, actor, socket: actor.socket, index, turnMine:turnMine && role==='mine',
          c: stats[role], rules: classicOnly || actor.arena || Math.floor(index / 2) % 2 === 0 ? 'classic' : 'pro',
          uid: JSON.parse(Buffer.from(actor.token.split('.')[1], 'base64url')).uid, epoch: actor.epoch,
          phase: 'scheduled', inFlight: 0, pending: new Map()};
        s.receive = ev => receive(s, ev);
        s.close = () => {
          if (s.didClose) return;
          s.didClose = true;
          s.c.closed++;
          s.phase = 'closed';
          clearTimeout(s.timer);
          clearTimeout(s.recoveryTimer); s.recoveryTimer=null; s.recovering=false; s.snapshotDue=null; s.recoveryAttempts=0;
          for (const end of [...s.pending.values()]) end(null, 'socket_closed');
        };
        s.socket.addEventListener('message', s.receive);
        s.socket.addEventListener('close', s.close);
        states.push(s);
        schedule(s, actor.arena ? Math.min(35000,rampMs*.7) : rampMs * index / roster.length, () => launch(s));
      }
    }
    while (performance.now() - started < durationSeconds * 1000 && !shouldStop()) {
      await delay(1000);
      last = sample();
      onSample(last);
    }
    last = sample();
  } finally {
    stopped = true;
    stop.abort();
    agent.destroy();
    for (const s of states) {
      clearTimeout(s.timer);
      clearTimeout(s.recoveryTimer);
      s.socket.removeEventListener('message', s.receive);
      s.socket.removeEventListener('close', s.close);
      for (const end of [...s.pending.values()]) end(null, 'fixture_stopped');
    }
    await Promise.allSettled([...tasks]);
  }
  for (const c of Object.values(stats)) for (const metric of ['swapLatencyMs','admissionWaitMs']) {
    const ms = c[metric].sort((a, b) => a - b);
    c[metric] = {n:ms.length,p50: ms.length ? Math.round(ms[Math.ceil(ms.length * .5) - 1]) : null,
      p95: ms.length ? Math.round(ms[Math.ceil(ms.length * .95) - 1]) : null,
      p99: ms.length ? Math.round(ms[Math.ceil(ms.length * .99) - 1]) : null,
      max: ms.length ? Math.round(ms.at(-1)) : null};
  }
  return {targetPvpPairs: pvp.length / 2, targetMineBattles: mine.length, rampSeconds: rampMs / 1000,
    elapsedSeconds: +((performance.now() - started) / 1000).toFixed(2), peak, bestJointSample, last,
    tournaments:[...arenas.values()].map(a=>({stake:a.stake,humans:a.humanIds.size,rooms:a.rounds.size,
      finished:[...a.finished].map(mid=>a.rounds.get(mid)),finalCompleted:[...a.finished].some(mid=>a.rounds.get(mid)==='final')})), ...stats};
}
