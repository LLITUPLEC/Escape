"""Summarize Classic 600-player comparisons and 1000-player soak tests."""
import argparse
from bisect import bisect_right
from datetime import datetime
import json
import math
from pathlib import Path
import re

from summarize_turn_population import best_sample


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def hold(rows, qualifying):
    """Count only intervals bracketed by consecutive qualifying observations."""
    samples = span = longest = total = 0
    previous = None
    for row in rows:
        if not qualifying(row):
            span, previous = 0, None
            continue
        samples += 1
        elapsed = row["elapsed"]
        delta = elapsed - previous if previous is not None else 0
        if 0 <= delta <= 3000:
            span += delta
            total += delta
        else:
            span = 0
        longest = max(longest, span)
        previous = elapsed
    return {"observations": samples, "longestSeconds": longest / 1000, "totalObservedSeconds": total / 1000}


def count_metrics(metrics, label, key):
    return sum(m.get(key, 0) for name, m in metrics.items() if name.rsplit("/", 1)[-1] == label)


def utc_time(value):
    stamp = datetime.fromisoformat(value)
    if stamp.utcoffset() is None:
        raise ValueError("Missing timezone in fixture timestamps")
    return stamp


def intervals(rows, qualifying):
    """Disjoint measured ranges. A single qualifying sample has no duration."""
    spans = []
    for left, right in zip(rows, rows[1:]):
        if not qualifying(left) or not qualifying(right) or not 0 < right["elapsed"] - left["elapsed"] <= 3000:
            continue
        begin, end = utc_time(left["utc"]), utc_time(right["utc"])
        if not 0 < (end-begin).total_seconds() <= 3:
            continue
        if spans and begin == spans[-1][1]:
            spans[-1] = (spans[-1][0], end)
        else:
            if spans and begin < spans[-1][1]:
                raise ValueError("Clock moved backwards across qualifying ranges")
            spans.append((begin, end))
    return spans


def window_turns(directory, rows, active, all_roles):
    groups = {"pvpTarget": intervals(rows, active),
              "pvpTargetAnd100MovingMines": intervals(rows, lambda r: active(r) and r["movingMines"] == 100),
              "pvpTargetAndAllRoles": intervals(rows, all_roles)}
    result = dict.fromkeys(groups)
    if not any(groups.values()):
        return result
    starts = {key: [start for start, _ in spans] for key, spans in groups.items()}
    profile_path = directory / "classic-turns.json"
    saved = read(profile_path) if profile_path.is_file() else {}
    log_name = (directory / "log-name.txt").read_text(encoding="ascii").strip()
    if not re.fullmatch(r"native-\d+\.log", log_name):
        raise ValueError("Unexpected fixture log name")
    log = directory.parent.parent / "native-session-stack" / log_name
    if not saved.get("valid") or not log.is_file():
        for key, spans in groups.items():
            if spans:
                result[key] = {"samples": None, "stages": None, "reason": "Validated turn profile or raw log unavailable"}
        return result
    fields = ("queueMs", "dbMs", "serviceMs", "shardQueueMs", "resolveMs")
    samples = {key: [] for key in groups}
    with log.open(encoding="utf8", errors="replace") as stream:
        for line in stream:
            if "escape_turn_profile " not in line:
                continue
            record = json.loads(line)
            stamp = utc_time(record["ts"])
            sample = json.loads(record["msg"].removeprefix("escape_turn_profile "))
            if sample["engine"] != saved["expectedEngine"]:
                raise ValueError("Unexpected engine in validated log")
            for key, spans in groups.items():
                i = bisect_right(starts[key], stamp)-1
                if i >= 0 and stamp <= spans[i][1]:
                    samples[key].append(sample)
    for key, spans in groups.items():
        if not spans:
            continue
        turns = samples[key]
        stages = {}
        for field in fields:
            values = sorted(t[field] for t in turns if t.get(field) is not None)
            stages[field] = {"n": len(values), "mean": round(sum(values)/len(values), 3),
                             "p95": values[math.ceil(len(values)*.95)-1]} if values else None
        result[key] = {"samples": len(turns), "intervals": len(spans),
                       "observedSeconds": round(sum((end-begin).total_seconds() for begin, end in spans), 3),
                       "stages": stages if turns else None}
    return result


def timeouts(report):
    guards = menus = other = 0
    for name, metric in report.get("metrics", {}).items():
        for message, count in metric.get("errors", {}).items():
            if not any(word in message.lower() for word in ("deadline", "timed out", "timeout")):
                continue
            rpc = name.rsplit("/", 1)[-1]
            if rpc == "guard":
                guards += count
            elif rpc in ("duel_shelter_get", "duel_mail_get", "duel_daily_get", "duel_player_guidance_get", "friends"):
                menus += count
            else:
                other += count
    by_role = {}
    for role in ("pvp", "mine"):
        data = report.get("gameplay", {}).get(role)
        by_role[role] = None if data is None else sum(n for error, n in data.get("errors", {}).items()
            if any(word in error.lower() for word in ("deadline", "timeout", "timed out")))
    return {"guardDeadline": guards, "menuDeadline": menus, "otherMeasuredDeadline": other,
            "recordedBattleErrorsWithTimeout": by_role,
            "guardsExceededSoft3s": sum(report.get("guardOverThreeSeconds", {}).values()),
            "lateGuardAcksReceived": sum(report.get("lateGuardAcks", {}).values())}


def client_window_latencies(directory, rows, active, steady_start, expected_count):
    # All times are relative to the same Node monotonic clock at battle start.
    # Count only swaps both sent and acknowledged inside a measured interval.
    path = directory / "classic-client-swaps.json"
    if not path.is_file():
        return None
    moves = read(path)
    if len(moves) != expected_count or any(not 0 <= sent <= received for sent, received in moves):
        raise ValueError("Invalid confirmed swap timing data")
    ranges = []
    for left, right in zip(rows, rows[1:]):
        begin, end = left["elapsed"], right["elapsed"]
        if active(left) and active(right) and 0 < end-begin <= 3000:
            if ranges and ranges[-1][1] == begin:
                ranges[-1][1] = end
            else:
                ranges.append([begin, end])
    starts = [begin for begin, _ in ranges]
    steady, at_target = [], []
    for sent, received in moves:
        latency = received - sent
        if sent >= steady_start:
            steady.append(latency)
        i = bisect_right(starts, sent) - 1
        if i >= 0 and received <= ranges[i][1]:
            at_target.append(latency)

    def distribution(values):
        values.sort()
        return {"n": len(values), **{f"p{p}": round(values[math.ceil(len(values)*p/100)-1], 2)
                                    for p in (50, 95, 99)}} if values else None
    return {"afterRoleRamp": distribution(steady), "atOnlineAndPairTarget": distribution(at_target)}


def cell_report(directory, identity):
    population = directory / "population.json"
    if not population.is_file():
        return {**identity, "dataAvailable": False}
    data = read(population)
    shape = data["requested"]
    pairs = shape["pvp"] // 2
    total = shape["shelter"] + shape["mine"] + shape["pvp"]
    supported = {600: (100, 150), 1000: (100, 150, 250)}
    if not shape.get("classicOnly") or shape["mine"] != 100 or pairs not in supported.get(total, ()):
        raise ValueError(f"{directory.name}: unexpected Classic comparison or soak population")
    rows = data.get("battles", [])
    fresh = [r for r in rows if r["freshOnline"] == total]
    active = lambda r: r["movingPairs"] == pairs and r["freshOnline"] == total
    all_roles = lambda r: active(r) and r["movingMines"] == 100 and r["shelterFresh"] == shape["shelter"]
    steady = sorted(r["movingPairs"] for r in fresh if r["elapsed"] >= shape["roleRampSeconds"] * 1000)
    metrics = data.get("metrics", {})
    pvp = data.get("gameplay", {}).get("pvp", {})
    by_role = {role: {k: run.get(k) for k in ("closed", "replacedSockets", "resumedRooms", "resumedEntries",
                                               "recoveryChecks", "reconciledInactive", "recoverySnapshots")}
               for role, run in data.get("gameplay", {}).items() if role in ("pvp", "mine")}
    return {**identity, "run": directory.name, "pairs": pairs, "onlineTarget": total, "completed": data.get("completed"),
            "failure": data.get("failure") or data.get("stopped"), "dataAvailable": True,
            f"fresh{total}Observations": len(fresh), "battleObservations": len(rows),
            f"peakMovingAt{total}": best_sample(fresh), "bestJointSample": best_sample(rows),
            f"steadyMovingPairsAt{total}": {"observations": len(steady),
                "p10": steady[math.ceil(.1*len(steady))-1] if steady else None,
                "p50": steady[math.ceil(.5*len(steady))-1] if steady else None,
                "max": steady[-1] if steady else None},
            f"fresh{total}AndPvpTarget": hold(rows, active),
            f"fresh{total}AndPvpTargetAnd100MovingMines": hold(rows, lambda r: active(r) and r["movingMines"] == 100),
            f"fresh{total}AndFullMix": hold(rows, all_roles),
            "clientWindowLatencyMs": client_window_latencies(directory, rows, active, shape["roleRampSeconds"]*1000,
                                                             pvp.get("swapsVerified", 0)),
            "serverStagesWithinTargetWindows": window_turns(directory, rows, active, all_roles),
            "pvpVerifiedSwaps": pvp.get("swapsVerified"), "pvpRoomsEverConfirmed": pvp.get("matchesWithVerifiedSwap"),
            "forcedSocketCloses": data.get("forcedCloses"), "unexpectedSocketCloses": data.get("unexpectedCloses"),
            "socketReconnectAttempts": count_metrics(metrics, "reconnect", "started"),
            "socketReopensConfirmed": count_metrics(metrics, "reconnect", "ok"),
            "battleRecoveryAttempts": by_role, "timeouts": timeouts(data)}


def collect(path):
    if path.is_dir() and (path / "matrix.json").is_file():
        path = path / "matrix.json"
    if path.name == "matrix.json":
        matrix = read(path)
        population = path.parent.parent.parent / "shelter-capacity"
        for cell in matrix["cells"]:
            name = cell["run"]
            if Path(name).name != name:
                raise ValueError("Invalid matrix run name")
            identity = {k: cell[k] for k in ("run", "pairs", "engine", "hz", "status")}
            yield cell_report(population / name, identity)
    else:
        directory = path.parent if path.name == "population.json" else path
        if not (directory / "population.json").is_file():
            raise ValueError(f"No saved population.json in {directory}")
        yield cell_report(directory, {"run": directory.name})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("inputs", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, help="Optional JSON output (default: stdout)")
    args = parser.parse_args()
    report = {"definitions": {
        "fresh": "Every socket in the requested population is open with authenticated heartbeat in the previous 15 s, in the same observation.",
        "movingPairs": "Two ready participants with fresh heartbeats in the same room, at least one coordinate-matched swap in the preceding 15 s.",
        "hold": "Observed spans between consecutive qualifying samples, broken on a failed sample or a gap over 3 s. A single sample spans zero seconds.",
        "steady": "After the configured player-role admission ramp; quantiles across observations with every socket fresh.",
        "serverStagesWithinTargetWindows": "Accepted turn samples by the completion timestamp in the raw server log, between consecutive qualifying observations at most 3 seconds apart. Null group means no interval. Client timings are not paired to these samples.",
        "reconnect": "Reopens count successful WebSocket connections. Room/entry resume counters are attempts; recorded role counts can overlap transport counts.",
        "timeouts": "Recorded deadline errors only. Slow guard acks and recovered transport errors are separate; role errors can include recovery retries."
    }, "cells": [cell for arg in args.inputs for cell in collect(arg.resolve())]}
    output = json.dumps(report, indent=2, ensure_ascii=False)
    if args.output:
        args.output.write_text(output + "\n", encoding="utf-8")
    else:
        print(output)
