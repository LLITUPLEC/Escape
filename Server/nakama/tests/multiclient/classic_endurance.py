"""Measure ongoing Classic fights with 50000 HP per seat in a fresh loopback fixture.

python -B classic_endurance.py --self-test
python -B classic_endurance.py --qa-nakama PATH --pairs 100 [--seconds 300|720]
Run once per desired pair target, sequentially, with the ordinary localhost fixture idle.
Longer fights reduce the frequency of new matchmaking, admissions and reward writes.
The default 300-second work interval includes a 120-second role ramp.
"""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time

from build_classic_qa_nakama import QA, ROOT, checksum, verified_binary
from classic_concurrency_report import cell_report, hold, intervals
from classic_matrix import input_digest, work_resources
from duel_lifecycle_report import room_failures


HERE = Path(__file__).resolve().parent
HP = 50000
AFTER_STATS = "    state.stats[state.players_sorted[2]] = new_stats(state)"
SET_HEALTH = """
    if state.classic_go_worker and Runtime.ClassicClock.eligible(state) then
      for _, uid in ipairs(state.players_sorted) do
        state.stats[uid].hp, state.stats[uid].max_hp = %d, %d
      end
    end""" % (HP, HP)


def unique(text, anchor, replacement):
    if text.count(anchor) != 1:
        raise ValueError("Endurance fixture anchor changed: " + anchor)
    return text.replace(anchor, replacement, 1)


def server_source(text):
    return unique(text, AFTER_STATS, AFTER_STATS + SET_HEALTH)


def client_sources(seconds):
    client = (HERE / "capacity_battles.mjs").read_text(encoding="utf8")
    client = "import {checkHealth} from './classic_endurance_hp.mjs';\n" + client
    anchor = "  const stats = {pvp: counters(), mine: counters()};"
    client = unique(client, anchor, anchor + f"\n  const diagnosticHealth = checkHealth({HP});")
    # Same parsed, authoritative board used by the real swap/ack logic.
    anchor = "    if (s.recovering && !s.joined) return;"
    client = unique(client, anchor, anchor + "\n    diagnosticHealth.observe(s, data);")
    anchor = "  return {targetPvpPairs: pvp.length / 2,"
    client = unique(client, anchor, "  return {diagnosticHealth: diagnosticHealth.summary(), targetPvpPairs: pvp.length / 2,")
    population = (HERE / "population_capacity.mjs").read_text(encoding="utf8")
    anchor = "shelter:900-2*pairs, seconds:720,"
    population = unique(population, anchor, f"shelter:900-2*pairs, seconds:{seconds},")
    return {"capacity_battles.mjs": client, "population_capacity.mjs": population,
            "classic_endurance_hp.mjs": (HERE / "classic_endurance_hp.mjs").read_text(encoding="utf8"),
            "classic_turn_report.mjs": (HERE / "classic_turn_report.mjs").read_text(encoding="utf8")}


def valid_observations(report):
    pvp = report["gameplay"]["pvp"]
    evidence = report["gameplay"]["diagnosticHealth"]
    return (evidence["expected"] == HP and not evidence["mismatches"] and evidence["mineBoards"] > 0
            and evidence["roomsSeenAtFullStart"] > 0 and evidence["boardsShowingDamage"] > 0
            and evidence["first"]["knownStarterAndSwap"] > 0 and evidence["first"]["firstDamageByOpponent"] > 0
            and evidence["classicBoards"] >= pvp["swapsVerified"] > 0
            and evidence["rooms"] >= pvp["matchesWithVerifiedSwap"] > 0
            and evidence["players"] >= pvp["playersWithVerifiedSwap"] > 0)


def self_test(node):
    # No sockets, DB or game processes. Compile the actual current client anchors,
    # exercise the observation rule, and prove that only Classic seats get extra HP.
    for source in client_sources(300).values():
        subprocess.run([node, "--input-type=module", "--check"], input=source, text=True, check=True)
    health = (HERE / "classic_endurance_hp.mjs").as_uri()
    js = """
      const h=checkHealth(50000), s={role:'pvp',rules:'classic',uid:'a',mid:'room'};
      const b={aMaxHp:50000,bMaxHp:50000,aHp:50000,bHp:50000,actionType:0,roundNumber:1,activeUserId:'a',serverNowUnixMs:10};
      h.observe(s,b); h.observe({...s,uid:'b'},b);
      h.observe(s,{...b,actionType:1,actionActorUserId:'a',bHp:49999,serverNowUnixMs:11});
      h.observe({role:'mine'},{aMaxHp:150,bMaxHp:100});
      const good=h.summary(); h.observe(s,{...b,aMaxHp:150});
      if (good.rooms!==1 || good.players!==2 || good.roomsSeenAtFullStart!==1 || good.boardsShowingDamage!==1 ||
          good.first.starterA!==1 || good.first.firstSwapByStarter!==1 || good.first.firstDamageToB!==1 ||
          good.first.firstDamageByOpponent!==1 || good.first.firstDamageToStarter!==0 ||
          good.mineBoards!==1 || good.mismatches || h.summary().mismatches!==1) process.exit(1);
    """
    subprocess.run([node, "--input-type=module"], input=f"import {{checkHealth}} from {json.dumps(health)};\n" + js,
                   text=True, check=True)
    sys.path.insert(0, str(ROOT / ".cache/lua-test-runtime"))
    from lupa.lua51 import LuaRuntime
    full = (ROOT / "Server/nakama/modules/duel_match3.lua").read_text(encoding="utf8")
    vm = LuaRuntime()
    vm.globals().candidate = server_source(full)
    vm.execute("assert(loadstring(candidate))")
    vm.execute("""
      local Runtime={ClassicClock=dofile("Server/nakama/modules/duel_classic_clock.lua")}
      for _, state in ipairs({{mode="pvp",classic_go_worker="worker"}, {mode="pvp",pvp_pro=true,classic_go_worker="worker"},
                              {mode="pvp",friendly_match=true,classic_go_worker="worker"}, {mode="pve",classic_go_worker="worker"},
                              {mode="pvp"}, {mode="pvp",arena_mirror={},classic_go_worker="worker"}}) do
        state.players_sorted={"a","b"}; state.stats={a={hp=150,max_hp=150},b={hp=150,max_hp=150}}
        """ + SET_HEALTH + """
        local wanted=(state.mode=="pvp" and state.classic_go_worker and not state.pvp_pro and
                      not state.friendly_match and not state.arena_mirror) and 50000 or 150
        for _,s in pairs(state.stats) do assert(s.hp==wanted and s.max_hp==wanted) end
      end""")
    print("PASS private Lua injection, isolated Classic seats, client sources, public HP and damage checks")


def run(args, node):
    import native_population_stack as stack
    binary = verified_binary(args.qa_nakama)
    before = input_digest()
    name = f"classic-endurance-{args.pairs}-{args.seconds}s-go{args.go_memory_mib}mib-{time.time_ns()}"
    out = stack.HERE / name
    # Four parents between the copied JS files and repo, as in their regular
    # multiclient location. Their existing localhost/output-path guards still run.
    clients = QA / "classic-endurance-clients" / name
    clients.mkdir(parents=True)
    if clients.parents[3] != ROOT:
        raise ValueError("Unexpected generated client path")
    for filename, text in client_sources(args.seconds).items():
        (clients / filename).write_text(text, encoding="utf8")
    frozen_clients = {path.name: checksum(path) for path in clients.iterdir()}
    read_runtime = stack.validate_runtime

    def instrument_fresh(root):
        evidence = read_runtime(root)
        private = root.resolve(strict=True)
        if private.parent != stack.fixture.QA_ROOT.resolve() or not private.name.startswith("fixture-"):
            raise ValueError("Requires fresh native loopback fixture")
        target = (private / "runtime/duel_match3.lua").resolve(strict=True)
        if target.parent != private / "runtime":
            raise ValueError("Unexpected private Lua path")
        target.write_text(server_source(target.read_text(encoding="utf8")), encoding="utf8")
        evidence["normalDuelSHA256"] = evidence["sha256"][target.name]
        evidence["sha256"][target.name] = checksum(target)
        evidence["source"] = "disposable diagnostic with 50000 HP in human Classic"
        return evidence

    stack.validate_runtime = instrument_fresh
    sys.argv = [sys.argv[0], "--run-label", name, "--nakama-memory-mib", "5120", "--nakama-cpu", "1.75",
                "--postgres-memory-mib", "1024", "--postgres-cpu", "1.75", "--gomaxprocs", "2",
                "--go-memory-mib", str(args.go_memory_mib),
                "--match-capacity", str(min(250,args.pairs+8)), "--classic-tick-rate", "6", "--profile-classic", "--duel-go",
                "--qa-nakama", str(binary), "--", node, str(clients / "population_capacity.mjs"), "{config}",
                "{measurements}", "classicSoak" + str(args.pairs)]
    code = stack.main()
    if before != input_digest() or any(checksum(clients / k) != v for k, v in frozen_clients.items()):
        raise ValueError("Base fixture inputs changed during the diagnostic")
    if code:
        return code
    report = json.loads((out / "population.json").read_text(encoding="utf8"))
    summary = json.loads((out / "nakama-summary.json").read_text(encoding="utf8"))
    scheduler = json.loads((out / "go-runtime.json").read_text(encoding="utf8"))
    if (not report.get("completed") or report["requested"]["seconds"] != args.seconds or
            report["battles"][-1]["elapsed"] < (args.seconds-1)*1000 or not report["turnProfile"]["valid"]
            or not report["turnProfile"]["confirmedNativeRoom"] or not valid_observations(report)
            or scheduler["requestedGoMemoryLimitMiB"] != args.go_memory_mib
            or scheduler["observedSchedulerProcessors"] != 2 or summary["privateCommitLimitBytes"] != 5120*1024**2
            or summary["hostSafetyStop"] or summary["samplingError"] or summary["unexpectedExitCode"] is not None):
        raise ValueError("Incomplete diagnostic evidence; see " + str(out))
    data = cell_report(out, {"scenario":"synthetic long Classic fights", "workSeconds":args.seconds,
                             "goSoftMemoryMiB":args.go_memory_mib, "nakamaHardPrivateMiB":5120,
                             "normalInputSHA256":before, "binarySHA256":checksum(binary),
                             "diagnosticClientSHA256":frozen_clients,
                             "clientHealth":report["gameplay"]["diagnosticHealth"],
                             "workResources":work_resources(out,report),
                             "peakPrivateBytes":summary["peakPrivateBytes"],
                             "gameplayErrors":{role:report["gameplay"][role].get("errors", {}) for role in ("pvp","mine")},
                             "lifecycle":room_failures(out),
                             "turnProfile":report["turnProfile"]})
    steady = [r for r in report["battles"] if r["elapsed"] >= 1000*report["requested"]["roleRampSeconds"]]
    def exact(row):
        return row["movingPairs"] == args.pairs and row["freshOnline"] == 1000
    data["exactTargetAfterRamp"] = hold(steady, exact)
    data["exactTargetAfterRamp"]["utcWindows"] = [[a.isoformat(),b.isoformat()] for a,b in intervals(steady,exact)]
    stack.write_json(out / "endurance.json", data)
    print(out / "endurance.json")
    return 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--pairs", type=int, choices=(100,150,250))
    parser.add_argument("--seconds", type=int, choices=(300,720), default=300)
    parser.add_argument("--go-memory-mib", type=int, choices=(1280,4096), default=4096)
    parser.add_argument("--qa-nakama", type=Path)
    args = parser.parse_args()
    node = shutil.which("node")
    if not node:
        parser.error("node executable unavailable")
    if args.self_test:
        self_test(node)
    elif args.qa_nakama and args.pairs:
        sys.exit(run(args, node))
    else:
        parser.error("Provide --self-test or both --qa-nakama and --pairs")
