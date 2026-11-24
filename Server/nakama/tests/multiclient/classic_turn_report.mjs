// Regenerate a fixture report with: node classic_turn_report.mjs <run-directory> <lua|go>
import fs from 'node:fs';
import path from 'node:path';
import {createInterface} from 'node:readline';
import {fileURLToPath} from 'node:url';

const qa = fileURLToPath(new URL('../../../../.cache/qa/',import.meta.url));
const marker = 'escape_turn_profile ';
const phases = ['queueMs','shardQueueMs','preActionMs','guardMs','validateMs','commitMs','resolveMs','cascadeMs',
  'finishMs','syncMs','dbMs','dbCalls','serviceMs','nativeMs'];

function distribution(values) {
  if (!values.length) return null;
  values.sort((a,b)=>a-b);
  const q = p => values[Math.ceil(values.length*p)-1];
  return {n:values.length,mean:+(values.reduce((a,b)=>a+b,0)/values.length).toFixed(3),
    p50:q(.5),p95:q(.95),p99:q(.99),max:values.at(-1)};
}

export async function collectClassicTurns(directory, expectedEngine, requireSamples = true, requireNativeRoom = false) {
  const output = path.resolve(directory);
  if (path.dirname(output)!==path.join(qa,'shelter-capacity') || !['lua','go'].includes(expectedEngine))
    throw Error('Expected a disposable local Classic benchmark');
  const name = fs.readFileSync(path.join(output,'log-name.txt'),'ascii');
  if (!/^native-\d+\.log$/.test(name)) throw Error('Unexpected fixture log');
  const file = path.join(qa,'native-session-stack',name);
  const rows = Object.fromEntries(phases.map(k=>[k,[]]));
  const engines = {lua:0,go:0};
  let fallbacks=0, unavailable=0, malformed=0, badClocks=0, confirmedNativeRoom=0;
  const lines = createInterface({input:fs.createReadStream(file),crlfDelay:Infinity});
  for await (const line of lines) {
    if (line.includes('classic_go_fallback')) fallbacks++;
    if (line.includes('duel_native_combat_unavailable:')) unavailable++;
    if (!line.includes(marker)) continue;
    try {
      const msg = JSON.parse(line).msg;
      if (!msg.startsWith(marker)) throw Error();
      const sample = JSON.parse(msg.slice(marker.length));
      if (!Object.hasOwn(engines,sample.engine)) throw Error();
      if (sample.engine==='go' && sample.loopOrigin==='nativeRoom' && Number.isFinite(sample.shardQueueMs) &&
          sample.workerProfileEnabled===true && Number.isFinite(sample.nativeMs) && Number.isFinite(sample.cascadeMs))
        confirmedNativeRoom++;
      const required = ['queueMs','preActionMs','guardMs','validateMs','commitMs','resolveMs','finishMs','serviceMs'];
      if (!required.every(key=>Number.isFinite(sample[key]))) throw Error();
      if (sample.serviceMs !== sample.guardMs + sample.validateMs + sample.commitMs + sample.resolveMs + sample.finishMs ||
          phases.some(key=>sample[key]!==undefined && (!Number.isFinite(sample[key]) || sample[key]<0))) {
        badClocks++;
        continue;
      }
      engines[sample.engine]++;
      for (const field of phases) if (Number.isFinite(sample[field])) rows[field].push(sample[field]);
    } catch {malformed++;}
  }
  const wrongEngine = expectedEngine==='go' ? engines.lua : engines.go;
  const valid = !fallbacks && !unavailable && !malformed && !badClocks && !wrongEngine &&
    (!requireSamples || engines[expectedEngine]>0) && (!requireNativeRoom || engines.go===confirmedNativeRoom);
  const limits = {queueMs:'Nakama match ingress to authoritative match-loop entry (same server clock)',
    shardQueueMs:'authoritative Go loop entry to Lua lifecycle callback entry; zero for a Lua room',
    preActionMs:'Lua callback entry to OP13 action handling', serviceMs:'decode through completed broadcast/turn finalization',
    cascadeMs:'subset of resolveMs', syncMs:'subset of finishMs, build/encode/enqueue only',
    dbMs:'time in database-facing Nakama Lua API calls within serviceMs, also counted in the enclosing phase',
    nativeMs:'Go worker body within resolveMs',quantization:'millisecond wall clock for outer server phases',
    client:'population.json gameplay.pvp.swapLatencyMs uses one client monotonic clock from send to coordinate-matching board'};
  const result = {expectedEngine,engines,confirmedNativeRoom,fallbacks,unavailable,malformed,badClocks,valid,requireSamples,requireNativeRoom,
    stages:Object.fromEntries(Object.entries(rows).map(([key,values])=>[key,distribution(values)])),definitions:limits};
  fs.writeFileSync(path.join(output,'classic-turns.json'),JSON.stringify(result,null,2));
  return result;
}

if (process.argv[1] && path.resolve(process.argv[1])===fileURLToPath(import.meta.url)) {
  const result=await collectClassicTurns(process.argv[2],process.argv[3],true,process.argv[3]==='go');
  console.log(JSON.stringify({valid:result.valid,engines:result.engines,malformed:result.malformed,
    fallbacks:result.fallbacks,unavailable:result.unavailable,badClocks:result.badClocks}));
  if (!result.valid) process.exitCode=2;
}
