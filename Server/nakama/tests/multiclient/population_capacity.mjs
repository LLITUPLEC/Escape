// Usage via native_population_stack.py: node population_capacity.mjs {config} {measurements} <scenario>
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import {randomUUID} from 'node:crypto';
import {monitorEventLoopDelay, performance} from 'node:perf_hooks';
import {setTimeout as delay} from 'node:timers/promises';
import {fileURLToPath} from 'node:url';
import {execFile} from 'node:child_process';
import {promisify} from 'node:util';

const [configFile, outputDirectory, scenario] = process.argv.slice(2);
const local = '127.0.0.1', api = 28353, consolePort = 28351;
const config = JSON.parse(fs.readFileSync(configFile, 'utf8'));
const repo = fileURLToPath(new URL('../../../../', import.meta.url));
const qa = path.join(repo, '.cache/qa');
const output = path.resolve(outputDirectory);
if (path.dirname(output) !== path.join(qa, 'shelter-capacity') ||
    config.name !== 'escape-test' || config.socket.address !== local || config.socket.port !== api ||
    config.console.address !== local || config.console.port !== consolePort || config.console.username !== 'test-admin' ||
    config.database.address.length !== 1 || !config.database.address[0].startsWith('escape_test:') ||
    !config.database.address[0].endsWith('@127.0.0.1:28432/escape_test?sslmode=disable'))
  throw Error('Requires the disposable native loopback fixture');
const shapes = {
  smoke: {pvp:4, mine:2, shelter:6, seconds:36},
  shelter: {pvp:0, mine:0, shelter:1000, seconds:156, admission:65},
  burst: {pvp:0, mine:0, shelter:1000, seconds:75},
  synchronized: {pvp:0, mine:0, shelter:1000, seconds:75, sceneAfterGuard:true},
  mixed: {pvp:1000, mine:500, shelter:500, seconds:180, admission:68, simultaneousRoles:true},
  gradual: {pvp:1000, mine:500, shelter:500, seconds:300, admission:248, simultaneousRoles:true, roleRampSeconds:240},
};
for (const pairs of [32,64,100,150]) {
  shapes['pairs'+pairs] = {pvp:pairs*2, mine:100, shelter:500-pairs*2, seconds:205,
    admission:34, roleRampSeconds:48, tournaments:2, turnMine:true, simultaneousRoles:true};
}
shapes.turnSmoke = {pvp:20, mine:3, shelter:3, seconds:145, admission:12,
  roleRampSeconds:8, tournaments:2, turnMine:true, simultaneousRoles:true};
for (const pairs of [100,150]) {
  shapes['classic'+pairs] = {...shapes['pairs'+pairs], tournaments:0, classicOnly:true};
}
for (const pairs of [100,150,250]) {
  shapes['classicSoak'+pairs] = {pvp:2*pairs, mine:100, shelter:900-2*pairs, seconds:720,
    admission:75, roleRampSeconds:120, tournaments:0, turnMine:true, simultaneousRoles:true,
    classicOnly:true, captureSwapTimes:true};
}
shapes.classicSmoke = {pvp:8, mine:2, shelter:2, seconds:48, admission:10,
  roleRampSeconds:8, tournaments:0, turnMine:true, simultaneousRoles:true, classicOnly:true};
// Let quarterfinals play naturally well beyond the 150-room admission ramp.
shapes.pairs150Hold = {...shapes.pairs150, seconds:305, arenaConcedeSeconds:195};
if (!Object.hasOwn(shapes, scenario)) throw Error('Unknown profile');
const shape = shapes[scenario], total = shape.pvp + shape.mine + shape.shelter;
const swapTimings = shape.captureSwapTimes ? [] : null;
const firstRoomAcks = shape.captureSwapTimes ? new Map() : null;
const duelGo = config.runtime.env?.some(flag=>flag==='ESCAPE_DUEL_GO=1' || flag==='ESCAPE_LOCAL_DUEL_GO=1');
const nativeGo = duelGo || config.runtime.env?.includes('ESCAPE_LOCAL_CLASSIC_GO=1');
if (swapTimings && (!duelGo ||
    !config.runtime.env.includes('ESCAPE_CLASSIC_TICK_RATE=6')))
  throw Error('The 1000-player soak requires the local 6 Hz Go duel profile');
if (shape.classicOnly && nativeGo &&
    !config.runtime.env.includes('ESCAPE_LOCAL_TURN_PROFILE=1'))
  throw Error('Classic Go load testing requires the turn probe to verify actual worker use');
const agent = new http.Agent({keepAlive:true, maxSockets:total, maxFreeSockets:total});
const utc = () => new Date().toISOString();
const now = () => performance.now();
const leaseMs = 15000;
// Stable, independent jitter per fixture account and probe. The normal client
// draws its jitter locally; fixing it here keeps successive runs comparable.
function jitter(index, turn) {
  return ((index * 7919 + turn * 1933) % 1001) / 1001;
}
const tag = 'pop-' + randomUUID().slice(0,8);
const actors = Array.from({length:total}, (_, index) => ({
  index, name:tag + '-' + index, entry:randomUUID(), pending:new Map(), guards:0, snapshots:0,
  role:index < shape.pvp ? 'pvp' : index < shape.pvp + shape.mine ? 'mine' : 'shelter',
}));
// Interleave the three roles during admission rather than filling all PvP
// slots before the first miner or shelter visitor can enter the game.
function arrivalDelay(a) {
  let order = a.index;
  if (shape.turnMine) {
    // Uniform arrivals for arbitrary role proportions, including the first
    // and the last player in each of the four differently sized scenarios.
    const start = a.role==='pvp' ? 0 : a.role==='mine' ? shape.pvp : shape.pvp+shape.mine;
    order = (a.index-start)*total/shape[a.role];
  } else if (shape.simultaneousRoles) {
    if (a.role==='pvp') order = Math.floor(a.index/2)*4 + a.index%2;
    if (a.role==='mine') order = (a.index-shape.pvp)*4 + 2;
    if (a.role==='shelter') order = (a.index-shape.pvp-shape.mine)*4 + 3;
  }
  return (shape.admission-8)*1000*order/total;
}
const capacitySetting = config.runtime.env?.find(s=>s.startsWith('ESCAPE_MATCH_CAPACITY='));
const report = {scenario, requested:shape, startedUtc:utc(), samples:[], battles:[], directLoopback:true,
  capacitySetting:capacitySetting || 'runtime default',
  guardPolicy:{healthyIntervalSeconds:[7,8],softDeadlineSeconds:3,transportDeadlineSeconds:12,leaseSeconds:15},
  guardOverThreeSeconds:{}, lateGuardAcks:{}};
const accountKey = 'Basic ' + Buffer.from(config.socket.server_key + ':').toString('base64');
let phase = 'setup', consoleToken, aborted, closing = false, start = 0, end = 0;
let logOffset = 0, unexpectedCloses = 0, forcedCloses = 0;
const logName = fs.readFileSync(path.join(output,'log-name.txt'),'ascii');
if (!/^native-\d+\.log$/.test(logName)) throw Error('Unexpected fixture log');
const logFile = path.join(qa,'native-session-stack', logName);
const lag = monitorEventLoopDelay({resolution:20});
const metrics = new Map();
const expectedCloses = new WeakSet();
function errorName(error) {
  return String(error?.message ?? error).slice(0,85);
}
async function measure(name, action) {
  const key = phase === 'work' ? (now()-start < 15000 ? 'entry' : 'steady') + '/' + name : phase + '/' + name;
  if (!metrics.has(key)) metrics.set(key,{started:0,latencies:[],errors:{}});
  const metric = metrics.get(key), began = now();
  metric.started++;
  try {
    const result = await action();
    metric.latencies.push(Math.round(now()-began));
    return result;
  } catch (error) {
    const key = errorName(error);
    metric.errors[key] = (metric.errors[key] ?? 0) + 1;
    return null;
  }
}
function results() {
  return Object.fromEntries([...metrics].map(([name,m]) => {
    const sorted = m.latencies.slice().sort((a,b)=>a-b);
    const quantile = q => sorted[Math.ceil(sorted.length*q)-1] ?? null;
    return [name,{started:m.started, ok:sorted.length, p50ms:quantile(.5), p95ms:quantile(.95), p99ms:quantile(.99), errors:m.errors}];
  }));
}
const resultFile = path.join(output,'population.json');
function save() {
  Object.assign(report,{metrics:results(), phase, unexpectedCloses, forcedCloses,
    usersWithGuardAck:actors.filter(a=>a.guards).length,
    shelterUsersWithSnapshot:actors.filter(a=>a.snapshots).length});
  fs.writeFileSync(resultFile+'.tmp',JSON.stringify(report,null,2));
  fs.renameSync(resultFile+'.tmp',resultFile);
}
function request(port,route,auth,body,timeoutMs=10000,method) {
  const payload = body === undefined ? null : JSON.stringify(body);
  return new Promise((resolve,reject)=>{
    const req = http.request({hostname:local,port,path:route,agent,method:method ?? (payload===null?'GET':'POST'),
      headers:{'Content-Type':'application/json', ...(auth ? {Authorization:auth}:{}),
        ...(payload===null?{}:{'Content-Length':Buffer.byteLength(payload)})}}, res=>{
      let text = '';
      res.setEncoding('utf8'); res.on('data',s=>{text+=s}); res.on('error',reject);
      res.on('end',()=>{
        if (res.statusCode !== 200) return reject(Error('HTTP ' + res.statusCode));
        try { resolve(JSON.parse(text || '{}')); } catch { reject(Error('invalid JSON')); }
      });
    });
    const timer = setTimeout(()=>req.destroy(Error('HTTP deadline '+timeoutMs/1000+'s')),timeoutMs);
    req.on('close',()=>clearTimeout(timer)); req.on('error',reject); req.end(payload);
  });
}
async function signup(a) {
  const answer = await request(api,'/v2/account/authenticate/device?create=true&username='+a.name,accountKey,{id:a.name+'-device'});
  if (!answer.created || !answer.token) throw Error('fixture account creation failed');
  a.token = answer.token;
  a.id = JSON.parse(Buffer.from(a.token.split('.')[1],'base64url')).uid;
  return true;
}
async function prepareTournaments() {
  const entrants = actors.slice(0,shape.tournaments*8);
  for (const [i,a] of entrants.entries()) {
    const profile = '/v2/console/storage/duel_match3_progress/profile/'+a.id;
    let stored;
    try {stored=await request(consolePort,profile,'Bearer '+consoleToken);}
    catch (e) {if (e.message!=='HTTP 404') throw e;}
    const value = stored?.value ? JSON.parse(stored.value) : {};
    value.gold = 5000;
    value.mine = {unlocked:{easy:1,medium:0,hard:0},floor_states:{'easy:1':{wins:10}}};
    await request(consolePort,profile,'Bearer '+consoleToken,{value:JSON.stringify(value),permission_read:0,
      permission_write:0,version:stored?.version || '*'},10000,'PUT');
    await heartbeat(a);
    a.arena = {arena_kind:'gold',bet_tier:i<8?'600':'2400'};
    const attempt = JSON.stringify({...a.arena,session_epoch:a.epoch,capacity_request_id:randomUUID()});
    const until = now()+75000;
    while (true) {
      const response = await request(api,'/v2/rpc/duel_arena_queue_join','Bearer '+a.token,attempt);
      const result = JSON.parse(response.payload);
      if (result.ok) break;
      if (result.err!=='capacity_queued' || now()>=until) throw Error('local tournament entry: '+result.err);
      await delay(1100);
    }
  }
}
function connect(a) {
  return new Promise((resolve,reject)=>{
    const ws = new WebSocket('ws://127.0.0.1:28353/ws?format=json&status=true&token='+encodeURIComponent(a.token));
    a.socket = ws;
    const pending = new Map();
    a.pending = pending;
    const timer = setTimeout(()=>{reject(Error('WS connect deadline')); ws.close()},10000);
    ws.addEventListener('open',()=>{clearTimeout(timer); resolve(true)});
    ws.addEventListener('error',()=>{clearTimeout(timer); reject(Error('WS transport error'))});
    ws.addEventListener('message',ev=>{
      try { const msg = JSON.parse(ev.data); pending.get(msg.cid)?.(msg); } catch { /* Malformed replies time out. */ }
    });
    ws.addEventListener('close',()=>{
      clearTimeout(timer);
      if (ws===a.socket) a.lastGuard = undefined;
      if (!closing && !expectedCloses.has(ws)) unexpectedCloses++;
      for (const done of pending.values()) done({});
    });
  });
}
let nextCid = 0;
function heartbeat(a) {
  const ws = a.socket, pending = a.pending, id = 'g'+(++nextCid);
  if (ws?.readyState !== WebSocket.OPEN) throw Error('WS closed');
  return new Promise((resolve,reject)=>{
    const window = phase === 'work' ? (now()-start < 15000 ? 'entry' : 'steady') : phase;
    let delayed = false;
    const slow = setTimeout(()=>{
      delayed = true;
      report.guardOverThreeSeconds[window] = (report.guardOverThreeSeconds[window] ?? 0)+1;
    },3000);
    const timer = setTimeout(()=>{clearTimeout(slow); pending.delete(id); reject(Error('guard deadline 12s'))},12000);
    pending.set(id,msg=>{
      pending.delete(id); clearTimeout(timer); clearTimeout(slow);
      try {
        const ping = JSON.parse(msg.rpc.payload);
        if (a.socket!==ws || ws.readyState!==WebSocket.OPEN || !ping.ok || !Number.isInteger(ping.session_epoch)) {
          throw Error('guard rejected');
        }
        if (delayed) report.lateGuardAcks[window]=(report.lateGuardAcks[window] ?? 0)+1;
        if (ping.entry_id === a.entry) a.entered = true;
        a.guards++; a.lastGuard = now();
        a.epoch = ping.session_epoch; resolve(ping);
      } catch { reject(Error('guard rejected or transport closed')); }
    });
    try { ws.send(JSON.stringify({cid:id,rpc:{id:'duel_connection_heartbeat',
      payload:JSON.stringify(a.entered ? {} : {entry_id:a.entry})}})); }
    catch { clearTimeout(timer); clearTimeout(slow); pending.delete(id); reject(Error('WS send failed')); }
  });
}
async function menuRpc(a,name) {
  const auth = 'Bearer '+a.token;
  if (name === 'friends') return request(api,'/v2/friend?state=2&limit=100', auth);
  const envelope = await request(api,'/v2/rpc/'+name,auth,'{}',name==='duel_shelter_get'?15000:10000);
  const result = JSON.parse(envelope.payload);
  if (!result || result.ok === false) throw Error('RPC ' + (result?.err || 'rejected'));
  if (name === 'duel_shelter_get') {
    if (result.username !== a.name || !result.resources?.ok ||
        !['played','wins','losses','level','xp'].every(k=>Number.isFinite(result[k])))
      throw Error('incomplete shelter snapshot');
    a.snapshots++;
  }
  return result;
}
async function parallel(items,limit,fn) {
  let i = 0;
  await Promise.all(Array.from({length:Math.min(limit,items.length)},async()=>{
    while (i < items.length && !aborted) await fn(items[i++]);
  }));
}
async function wait(ms) {
  const until = Math.min(end,now()+ms);
  while (!aborted && now()<until) await delay(Math.max(1,Math.min(500,until-now())));
}
async function guards(a) {
  await wait(shape.admission ? arrivalDelay(a) : a.index*1297%4000);
  let turn = 0, disconnects = 0;
  while (!aborted && now()<end) {
    if (a.socket?.readyState !== WebSocket.OPEN) {
      const opened = await measure('reconnect',()=>connect(a));
      if (!opened) {
        await wait((Math.min(30, 2**Math.min(5,disconnects++))+jitter(a.index,turn++))*1000);
        continue;
      }
    }
    const ok = await measure('guard',()=>heartbeat(a));
    if (ok) {
      disconnects = 0;
      await wait((7+jitter(a.index,turn++))*1000);
    } else {
      if (a.socket?.readyState === WebSocket.OPEN) {
        expectedCloses.add(a.socket); forcedCloses++; a.socket.close();
      }
      a.lastGuard = undefined;
      await wait((Math.min(30, 2**Math.min(5,disconnects++))+jitter(a.index,turn++))*1000);
    }
  }
}
const intervals = {
  duel_shelter_get:60000, duel_mail_get:30000, duel_daily_get:45000,
  duel_player_guidance_get:30000, friends:60000,
};
async function pollMenu(a,name,base) {
  if (shape.admission || shape.sceneAfterGuard) {
    // The shell becomes playable upon successful admission. Avoid an artificial
    // HTTP wave from devices that have not yet completed their first game entry.
    await wait(shape.admission ? arrivalDelay(a) : a.index*1879%5000);
    while (!aborted && now()<end && !a.guards) await wait(250);
  } else await wait(a.index*1879%5000);
  let turn = 0;
  while (!aborted && now()<end) {
    if ((shape.admission || shape.sceneAfterGuard) && ['duel_shelter_get','duel_mail_get'].includes(name) &&
        !(a.lastGuard >= now()-leaseMs)) { await wait(500); continue; }
    const result = await measure(name,()=>menuRpc(a,name));
    if (!base) return;
    const jitter = name==='duel_shelter_get' || name==='friends' ? (a.index*7919+turn++*1933)%15001 : 0;
    await wait(!result && name==='duel_shelter_get' ? 5000 : base+jitter);
  }
}
function stop(reason) {
  if (aborted) return;
  aborted = reason; report.stopped = {utc:utc(),reason}; save();
  console.log(utc(),reason);
}
function checkServer() {
  if (fs.existsSync(path.join(output,'host-safety-stop.json'))) {
    stop('fixture stopped after sustained low host memory'); return;
  }
  // Only read new bytes from the local fixture log. Never copy account data into reports.
  const length = fs.statSync(logFile).size;
  if (length <= logOffset) return;
  const file = fs.openSync(logFile,'r');
  const buffer = Buffer.alloc(Math.min(length-logOffset,256*1024));
  try {
    while (logOffset < length) {
      const count = fs.readSync(file,buffer,0,Math.min(buffer.length,length-logOffset),logOffset);
      if (!count) break;
      logOffset += count;
      if (/fatal error: out of memory|cannot allocate memory|runtime: out of memory/i.test(buffer.toString('utf8',0,count))) {
        stop('local runtime reports out of memory'); break;
      }
    }
  } finally {fs.closeSync(file)}
}
let sampling = false;
const runFile = promisify(execFile);
async function postgresCounters() {
  const psql = process.platform === 'win32' ? path.join(qa,'native-session-stack/vendor/pgsql/bin/psql.exe') : 'psql';
  const database = new URL('postgresql://'+config.database.address[0]);
  const result = await runFile(psql, ['-X','-w','-At','-h',local,'-p','28432','-U','escape_test','-d','escape_test',
    '-c',"SELECT xact_commit || ',' || xact_rollback FROM pg_stat_database WHERE datname=current_database()"], {
    windowsHide:true, timeout:3000, env:{...process.env,PGPASSWORD:decodeURIComponent(database.password),
      PGOPTIONS:'-c default_transaction_read_only=on -c statement_timeout=1500',PGSSLMODE:'disable'}});
  const [commits,rollbacks] = result.stdout.trim().split(',').map(Number);
  if (!Number.isFinite(commits) || !Number.isFinite(rollbacks)) throw Error('invalid PG counters');
  return {commits,rollbacks};
}
async function sample() {
  if (sampling) return;
  sampling = true;
  const connected = actors.filter(a=>a.socket?.readyState===WebSocket.OPEN);
  const fresh = connected.filter(a=>a.lastGuard >= now()-leaseMs);
  const row = {utc:utc(),phase,sockets:connected.length,
    recentlyAcknowledged:fresh.length, acknowledgedWithin7s:connected.filter(a=>a.lastGuard >= now()-7000).length,
    shelterWithSnapshot:fresh.filter(a=>a.role==='shelter' && a.snapshots).length};
  const pg = postgresCounters().then(value=>{row.database=value},()=>{row.pgCountersUnavailable=true});
  try {
    const answer = await request(consolePort,'/v2/console/status','Bearer '+consoleToken);
    row.sessions = Number(answer.nodes[0].session_count || 0);
    row.matches = Number(answer.nodes[0].match_count || 0);
  } catch (e) { row.error = errorName(e); }
  await pg; report.samples.push(row); save(); sampling = false;
}
async function main() {
  const auth = await request(consolePort,'/v2/console/authenticate',null,{username:config.console.username,password:config.console.password});
  consoleToken = auth.token;
  if (!consoleToken) throw Error('local console login failed');
  const poll = setInterval(()=>void sample(),5000);
  const watchdog = setInterval(checkServer,1000);
  try {
    phase = 'registration';
    await parallel(actors,12,a=>measure('signup',()=>signup(a)));
    if (actors.some(a=>!a.token)) throw Error('did not register all fixture users');
    phase = 'connection';
    for (let i=0; i<total && !aborted; i+=50) {
      await parallel(actors.slice(i,i+50),10,a=>measure('WS open',()=>connect(a)));
      await delay(250);
    }
    await sample();
    if (actors.some(a=>a.socket.readyState !== WebSocket.OPEN)) throw Error('did not open all sockets');
    if (shape.tournaments) await prepareTournaments();
    const battles = shape.mine || shape.pvp ? await import('./capacity_battles.mjs') : null;
    const warmup = shape.simultaneousRoles ? 0 : shape.admission || 0;
    phase = warmup ? 'admission' : 'work';
    start = now(); end = start + (shape.seconds+warmup)*1000; lag.enable();
    report.admissionStarted = utc(); report.shelterIntervalsMs = intervals;
    console.log(report.admissionStarted,scenario,total,'connected');
    const work = actors.map(guards);
    for (const a of actors.filter(a=>a.role==='shelter')) {
      for (const [name,ms] of Object.entries(intervals)) work.push(pollMenu(a,name,ms));
    }
    if (warmup) await wait(warmup*1000);
    phase = 'work'; start = now(); report.workStarted = utc();
    const online = actors.filter(a=>a.socket.readyState === WebSocket.OPEN);
    const mine = online.filter(a=>a.role==='mine'), pvp = online.filter(a=>a.role==='pvp');
    if (pvp.length % 2) pvp.pop();
    report.openAtGameStart = online.length;
    report.eligibleToStart = {pvp:pvp.length,mine:mine.length};
    const roles = !aborted && battles ? battles.runRoleBattles({config,pvp,mine,durationSeconds:shape.seconds,roleRampSeconds:shape.roleRampSeconds,turnMine:shape.turnMine,
      arenaConcedeSeconds:shape.arenaConcedeSeconds,classicOnly:shape.classicOnly,
      onPvpSwap:swapTimings ? (sent, received, matchId) => {
        swapTimings.push([sent, received]);
        if (!firstRoomAcks.has(matchId)) firstRoomAcks.set(matchId, Date.now());
      } : undefined,
      onSample:row=>{
        row.utc=utc();
        row.freshOnline=actors.filter(a=>a.socket?.readyState===WebSocket.OPEN && a.lastGuard>=now()-leaseMs).length;
        row.shelterFresh=actors.filter(a=>a.role==='shelter' && a.snapshots && a.socket?.readyState===WebSocket.OPEN && a.lastGuard>=now()-leaseMs).length;
        report.battles.push(row);
      },shouldStop:()=>Boolean(aborted)}) : null;
    if (roles) work.push(roles.then(result=>{report.gameplay=result}));
    await Promise.all(work);
    report.workFinished = utc(); report.eventLoopP99ms = Math.round(lag.percentile(99)/1e6);
    await sample(); report.completed = !aborted;
    // Completion means the measurement finished. Meeting the requested
    // population additionally requires fresh playable accounts and live rooms.
    const fullSamples = report.samples.filter(s=>s.phase==='work' &&
      s.recentlyAcknowledged===total && s.shelterWithSnapshot===shape.shelter);
    report.fullHealthySamples = fullSamples.length;
    if (shape.classicOnly) {
      const matched = report.battles.filter(b=>b.freshOnline===total && b.shelterFresh===shape.shelter &&
        b.movingPairs*2===shape.pvp && b.movingMines===shape.mine);
      report.classicTarget = {jointSamples:matched.length, samples:report.battles.length,
        firstElapsedMs:matched[0]?.elapsed ?? null, lastElapsedMs:matched.at(-1)?.elapsed ?? null,
        maxMovingPairs:Math.max(0,...report.battles.map(b=>b.movingPairs))};
    }
    report.targetObserved = shape.turnMine ? report.battles.some(b=>b.freshOnline===total && b.shelterFresh===shape.shelter &&
      b.movingPairs*2===shape.pvp && b.movingMines===shape.mine && b.activeTournaments===shape.tournaments) : fullSamples.some(s=>{
      if (!shape.pvp && !shape.mine) return true;
      const elapsed = Date.parse(s.utc)-Date.parse(report.workStarted);
      return report.battles.some(b=>Math.abs(b.elapsed-elapsed)<1500 &&
        b.pvpPairs*2===shape.pvp && b.mineBattles===shape.mine);
    });
    if (shape.classicOnly) {
      const env=config.runtime.env || [];
      const engine=nativeGo ? 'go' : 'lua';
      const profiling=env.includes('ESCAPE_LOCAL_TURN_PROFILE=1');
      const {collectClassicTurns}=await import('./classic_turn_report.mjs');
      const result=await collectClassicTurns(output,engine,profiling,engine==='go');
      report.turnProfile={engine,profiling,valid:result.valid,samples:result.engines,
        confirmedNativeRoom:result.confirmedNativeRoom,
        fallbacks:result.fallbacks,clockErrors:result.badClocks,malformed:result.malformed};
      if (!result.valid) throw Error('Invalid Classic benchmark profiling or Go fallback');
    }
  } finally {
    if (swapTimings) {
      fs.writeFileSync(path.join(output,'classic-client-swaps.json'),JSON.stringify(swapTimings));
      fs.writeFileSync(path.join(output,'classic-first-room-acks.json'),JSON.stringify(Object.fromEntries(firstRoomAcks)));
    }
    clearInterval(poll); clearInterval(watchdog);
    closing = true; phase = 'finished'; lag.disable();
    for (const actor of actors) if (actor.socket?.readyState === WebSocket.OPEN) actor.socket.close();
    agent.destroy(); save();
  }
}
main().then(()=>{console.log(utc(),'report',resultFile); process.exitCode = aborted ? 2 : 0;})
  .catch(error=>{report.failure=errorName(error); save(); console.error(report.failure); process.exitCode=1})
  .finally(()=>setTimeout(()=>process.exit(process.exitCode ?? 0),2500).unref());
