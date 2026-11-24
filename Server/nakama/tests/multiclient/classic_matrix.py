"""Run Classic comparisons or 1000-player soak tests in quota-limited localhost fixtures.

Usage: python -B classic_matrix.py --qa-nakama <local-build/nakama.exe>
Add --soak for 12-minute Go/6 Hz cells at 100, 150 and 250 pairs.
Comparison cells have 600 real accounts and sockets, including 100 miners. Measurements
and the incremental matrix.json are saved under .cache/qa. Both engines use
the same process image, admission budget, instrumentation and client scenario.
"""
import argparse
from datetime import datetime, timedelta, timezone
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time

from build_classic_qa_nakama import QA, ROOT, checksum, verified_binary
from classic_concurrency_report import cell_report, hold


HERE = Path(__file__).resolve().parent
POPULATION = QA / "shelter-capacity"
# Balance which language and frequency runs first across the two populations.
CELLS = [(100, "lua", 6), (100, "go", 6), (100, "go", 3), (100, "lua", 3),
         (150, "lua", 3), (150, "go", 3), (150, "go", 6), (150, "lua", 6)]


def json_file(path):
    return json.loads(path.read_text(encoding="utf8"))


def input_digest():
    files = [*sorted((ROOT / "Server/nakama/modules").glob("*.lua")),
             *sorted((ROOT / "Server/nakama/data").rglob("*.json")),
             *(HERE / name for name in ("native_population_stack.py", "native_windows_stack.py",
                                        "capacity_battles.mjs", "population_capacity.mjs", "classic_turn_probe.lua",
                                        "classic_turn_probe.py", "classic_turn_report.mjs"))]
    inputs = {p.relative_to(ROOT).as_posix(): checksum(p) for p in files}
    return hashlib.sha256(json.dumps(inputs, sort_keys=True).encode()).hexdigest()


def target_duration(report, pairs):
    shape = report["requested"]
    total = shape["pvp"] + shape["mine"] + shape["shelter"]
    measured = hold(report["battles"], lambda row: row["movingPairs"] == pairs and row["movingMines"] == shape["mine"]
                    and row["freshOnline"] == total and row["shelterFresh"] == shape["shelter"])
    return measured["observations"], round(measured["longestSeconds"], 2)


def work_resources(out, report):
    start, end = (datetime.fromisoformat(report[k]) for k in ("workStarted", "workFinished"))
    with (out / "nakama-samples.jsonl").open(encoding="ascii") as stream:
        samples = [s for line in stream if (s := json.loads(line)).get("alive")
                   and start <= datetime.fromisoformat(s["utc"]) <= end]
    if len(samples) < 2:
        raise ValueError("Insufficient process accounting samples")
    first, last = samples[0], samples[-1]
    elapsed = last["monotonic"] - first["monotonic"]
    stationary_start = start + timedelta(seconds=report["requested"].get("roleRampSeconds", 0))
    first_minute = [s["privateBytes"] for s in samples if stationary_start <= datetime.fromisoformat(s["utc"])
                    < stationary_start + timedelta(minutes=1)]
    last_minute = [s["privateBytes"] for s in samples if datetime.fromisoformat(s["utc"]) >= end - timedelta(minutes=1)]
    return {"seconds": round(elapsed, 2),
            "nakamaMeanCores": round((last["cpuSeconds"] - first["cpuSeconds"]) / elapsed, 3),
            "postgresMeanCores": round((last["postgresJobCpuSeconds"] - first["postgresJobCpuSeconds"]) / elapsed, 3),
            "postgresPeakCommitBytes": max(s["postgresJobPeakCommitBytes"] for s in samples),
            "nakamaPeakWorkingSetBytes": max(s["workingSetBytes"] for s in samples),
            "hostMinAvailableBytes": min(s["freeHostPhysicalBytes"] for s in samples),
            "nakamaMeanPrivateBytesFirstStationaryMinute": round(sum(first_minute)/len(first_minute)) if first_minute else None,
            "nakamaMeanPrivateBytesLastMinute": round(sum(last_minute)/len(last_minute)) if last_minute else None,
            "nakamaPeakPrivateBytes": max(s["privateBytes"] for s in samples)}


def run_cell(args, project, pairs, engine, hz, node):
    soak = args.soak is not None
    online = 1000 if soak else 600
    name = f"{project}-{pairs}-{engine}{hz}"
    out = POPULATION / name
    cmd = [sys.executable, "-B", HERE / "native_population_stack.py", "--run-label", name,
           "--nakama-memory-mib", "5120", "--nakama-cpu", "1.75", "--postgres-memory-mib", "1024",
           "--postgres-cpu", "1.75", "--gomaxprocs", "2", "--go-memory-mib", str(args.go_memory_mib),
           "--match-capacity", str(min(pairs + 8, 250 if soak else 150)), "--classic-tick-rate", str(hz),
           "--profile-classic", "--qa-nakama", args.qa_nakama]
    if engine == "go":
        cmd.append("--duel-go" if soak else "--classic-go")
    else:
        cmd.append("--lua")
    scenario = f"classicSoak{pairs}" if soak else f"classic{pairs}"
    cmd.extend(["--", node, HERE / "population_capacity.mjs", "{config}", "{measurements}", scenario])
    print(f"Starting {name}", flush=True)
    code = subprocess.run(cmd, cwd=ROOT).returncode
    result = {"pairs": pairs, "engine": engine, "hz": hz, "run": name, "exitCode": code, "onlineTarget": online}
    if not (out / "population.json").is_file() or not (out / "nakama-summary.json").is_file():
        return {**result, "status": "fixture_error"}
    report = json_file(out / "population.json")
    summary = json_file(out / "nakama-summary.json")
    reason = report.get("stopped", {}).get("reason")
    if summary.get("hostSafetyStop") or summary.get("samplingError"):
        return {**result, "status": "fixture_error", "reason": reason or summary}
    if code or not report.get("completed") or summary.get("unexpectedExitCode") is not None:
        status = "out_of_memory" if reason == "local runtime reports out of memory" else "fixture_error"
        return {**result, "status": status, "reason": reason or report.get("failure")}
    process = subprocess.run([node, HERE / "classic_turn_report.mjs", out, engine], cwd=ROOT)
    if process.returncode:
        return {**result, "status": "invalid_engine_or_profile"}
    profile = json_file(out / "classic-turns.json")
    shape = report["requested"]
    if shape["pvp"] != pairs * 2 or shape["shelter"] + pairs * 2 != online - 100 or shape["mine"] != 100:
        return {**result, "status": "fixture_error", "reason": "unexpected population"}
    joint, longest = target_duration(report, pairs)
    if joint != report["classicTarget"]["jointSamples"] or bool(joint) != report["targetObserved"]:
        return {**result, "status": "fixture_error", "reason": "inconsistent active pair counters"}
    observed = bool(joint)
    if soak:
        stats = cell_report(out, result)
        at_target = stats["fresh1000AndPvpTarget"]
        observed = bool(at_target["observations"])
        result.update(steadyTarget=stats["steadyMovingPairsAt1000"], peakAt1000=stats["peakMovingAt1000"],
                      bestJointSample=stats["bestJointSample"], fresh1000Observations=stats["fresh1000Observations"],
                      peakFreshOnline=max((r["freshOnline"] for r in report["battles"]), default=0),
                      pvpAt1000=at_target, fullMixAt1000=stats["fresh1000AndFullMix"],
                      clientWindowLatencyMs=stats["clientWindowLatencyMs"], timeouts=stats["timeouts"],
                      driverEventLoopP99ms=report["eventLoopP99ms"],
                      peakSockets=max((s["sockets"] for s in report["samples"]), default=0),
                      confirmedPlayers=report["gameplay"]["pvp"]["playersWithVerifiedSwap"],
                      matchesWithVerifiedSwap=report["gameplay"]["pvp"]["matchesWithVerifiedSwap"],
                      observedSecondsAt1000=hold(report["battles"], lambda r: r["freshOnline"] == online)["totalObservedSeconds"])
        if shape["seconds"] != 720 or report["battles"][-1]["elapsed"] < 719_000 or not stats["clientWindowLatencyMs"]:
            return {**result, "status": "fixture_error", "reason": "incomplete soak evidence"}
    return {**result, "status": "observed" if observed else "target_missed",
            "jointSamples": joint, "longestJointSeconds": longest, "maxMovingPairs": report["classicTarget"]["maxMovingPairs"],
            "verifiedSwaps": report["gameplay"]["pvp"]["swapsVerified"],
            "clientTurnMs": report["gameplay"]["pvp"]["swapLatencyMs"], "peakPrivateBytes": summary["peakPrivateBytes"],
            "workResources": work_resources(out, report),
            "engineSamples": profile["engines"], "turnStages": profile["stages"],
            "forcedCloses": report["forcedCloses"], "unexpectedCloses": report["unexpectedCloses"]}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--qa-nakama", type=Path, required=True)
    parser.add_argument("--soak", type=int, nargs="*", choices=(100, 150, 250),
                        help="Run 1000 clients at 6 Hz for 12 minutes per target (default: all three)")
    parser.add_argument("--go-memory-mib", type=int, choices=(1280, 4096), default=4096,
                        help="Local Go runtime soft memory target in MiB; the process limit remains 5120 MiB.")
    args = parser.parse_args()
    if args.soak and len(args.soak) != len(set(args.soak)):
        parser.error("Specify each soak target once")
    args.qa_nakama = verified_binary(args.qa_nakama)
    node = shutil.which("node")
    if not node:
        parser.error("node executable unavailable")
    project = ("classic-soak-" if args.soak is not None else "classic-matrix-") + str(time.time_ns())
    destination = QA / "classic-matrices" / project
    destination.mkdir(parents=True)
    output = destination / "matrix.json"
    snapshot = input_digest()
    report = {"startedUtc": datetime.now(timezone.utc).isoformat(), "inputSHA256": snapshot,
              "binarySHA256": checksum(args.qa_nakama), "platform": "windows-static-initializer",
              "limits": {"goMemoryMiB": args.go_memory_mib, "nakamaHardMiB": 5120,
                         "nakamaCpuCores": 1.75, "postgresHardMiB": 1024, "postgresCpuCores": 1.75},
              "cells": []}
    def save():
        temp = output.with_suffix(".tmp")
        temp.write_text(json.dumps(report, indent=2) + "\n", encoding="utf8")
        temp.replace(output)
    print(f"Matrix: {output}", flush=True)
    save()
    cells = [(pairs, "go", 6) for pairs in (args.soak or (100, 150, 250))] if args.soak is not None else CELLS
    for pairs, engine, hz in cells:
        if input_digest() != snapshot:
            raise ValueError("Benchmark source inputs changed during the matrix")
        cell = run_cell(args, project, pairs, engine, hz, node)
        if input_digest() != snapshot:
            cell.update(status="fixture_error", reason="benchmark inputs changed during cell")
        report["cells"].append(cell)
        save()
        print(f'{pairs} pairs, {engine} at {hz} Hz: {cell["status"]}', flush=True)
        if cell["status"] not in {"observed", "target_missed", "out_of_memory"}:
            return 2
    report["finishedUtc"] = datetime.now(timezone.utc).isoformat()
    save()
    return 0


if __name__ == "__main__":
    sys.exit(main())
