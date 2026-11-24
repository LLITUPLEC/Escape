"""Summarize local population_capacity.mjs run directories. Output is JSON on stdout."""
import argparse
import json
import math
from datetime import datetime
from pathlib import Path


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig")) if path.exists() else {}


def epoch(utc):
    return datetime.fromisoformat(utc.replace("Z", "+00:00")).timestamp()


def queue_counts(row):
    roles = row["phases"]
    return {
        "capacityPvpUsers": roles["pvp"].get("capacity_wait", 0),
        "capacityMineUsers": roles["mine"].get("capacity_wait", 0),
        "matchmakerUsers": roles["pvp"].get("queue", 0),
        "bracketScreenUsers": roles["pvp"].get("tournament_bracket", 0),
    }


def best_sample(rows):
    if not rows:
        return None
    # Tie-break with concurrent mines, then the healthy online count. All
    # returned fields belong to exactly the same battle observation.
    best = max(rows, key=lambda r: (r["movingPairs"], r["movingMines"], r.get("freshOnline", 0)))
    fields = ("utc", "elapsed", "freshOnline", "shelterFresh", "movingPairs", "movingMines",
              "pvpPairs", "mineBattles", "activeTournaments", "tournamentPairs")
    return {**{key: best.get(key) for key in fields}, **queue_counts(best)}


def observed_window(rows, qualifying):
    """Conservative observed span. Never extrapolate between disjoint peaks."""
    longest_ms = 0
    first = previous = None
    matches = {row["elapsed"] for row in qualifying}
    for row in rows:
        current = row["elapsed"]
        if current not in matches:
            previous = None
            continue
        if previous is None or current - previous > 2500:
            first = current
        longest_ms = max(longest_ms, current - first)
        previous = current
    return {"samples": len(qualifying), "longestObservedSpanSeconds": round(longest_ms / 1000, 2)}


def cpu_usage(rows, seconds_key, cores_key):
    measured = [r for r in rows if r.get(seconds_key) is not None and r.get("monotonic") is not None]
    if len(measured) < 2:
        return None
    span = measured[-1]["monotonic"] - measured[0]["monotonic"]
    if span <= 0:
        return None
    intervals = sorted(r[cores_key] for r in measured[1:] if r.get(cores_key) is not None)
    return {
        "meanCores": round((measured[-1][seconds_key] - measured[0][seconds_key]) / span, 3),
        "intervalP95Cores": round(intervals[math.ceil(len(intervals) * .95) - 1], 3) if intervals else None,
        "intervalPeakCores": round(max(intervals), 3) if intervals else None,
        "sampledSeconds": round(span, 2),
    }


def database_rates(rows):
    measured = [r for r in rows if r.get("database")]
    if len(measured) < 2:
        return None
    first, last = measured[0], measured[-1]
    span = epoch(last["utc"]) - epoch(first["utc"])
    if span <= 0:
        return None
    commits = last["database"]["commits"] - first["database"]["commits"]
    rollbacks = last["database"]["rollbacks"] - first["database"]["rollbacks"]
    if min(commits, rollbacks) < 0:
        return None
    return {"commitsPerSecond": round(commits / span, 2), "rollbacksPerSecond": round(rollbacks / span, 2),
            "sampledSeconds": round(span, 2)}


def summarize(directory):
    population = read_json(directory / "population.json")
    runtime = read_json(directory / "nakama-summary.json")
    native = directory / "nakama-samples.jsonl"
    resources = [json.loads(line) for line in native.read_text().splitlines() if line.strip()] if native.exists() else []
    shape = population.get("requested", {})
    battles = population.get("battles", [])
    samples = [r for r in population.get("samples", []) if r["phase"] == "work"]
    requested_players = sum(shape.get(role, 0) for role in ("pvp", "mine", "shelter"))
    pairs = shape.get("pvp", 0) // 2
    # Membership in these sets must be established by the same observation.
    # Independent 5-second console samples cannot establish an exact joint peak.
    full = [r for r in battles if r.get("freshOnline") == requested_players]
    two = [r for r in full if r.get("activeTournaments") == 2]
    proof = [r for r in two if r["movingPairs"] >= pairs]
    all_roles = [r for r in full if r["movingPairs"] == pairs
                 and r.get("activeTournaments", 0) == shape.get("tournaments", 0)
                 and r["movingMines"] == shape.get("mine") and r.get("shelterFresh") == shape.get("shelter")]
    with_tournament = [r for r in full if r.get("activeTournaments", 0) >= 1 and r["movingPairs"] >= pairs]
    work = population.get("workStarted")
    end = population.get("workFinished")
    # An interrupted test has no workFinished. Use its last actual gameplay or
    # console sample instead of including time spent shutting down the fixture.
    if not end:
        end = max((r["utc"] for r in [*samples, *battles] if r.get("utc")), key=epoch, default=None)
    def active_utc(r):
        return bool(work and end and epoch(work) <= epoch(r["utc"]) <= epoch(end))
    resources_work = [r for r in resources if r.get("alive") and active_utc(r)]
    samples_work = [r for r in samples if active_utc(r)]
    ramp_end = epoch(work) + shape.get("roleRampSeconds", 0) if work else 0
    after_ramp = [r for r in resources_work if epoch(r["utc"]) >= ramp_end]
    samples_after_ramp = [r for r in samples_work if epoch(r["utc"]) >= ramp_end]
    queues = [queue_counts(r) for r in battles]
    gameplay = population.get("gameplay", {})
    roles = {}
    for role in ("pvp", "mine"):
        data = gameplay.get(role, {})
        roles[role] = {k: data.get(k) for k in ("swapsSent", "swapsVerified", "swapLatencyMs",
            "botActions", "usersEverQueued", "admissionsAfterWait", "admissionWaitMs", "transientPollErrors", "errors")}
    brackets = gameplay.get("tournaments", [])
    finished = sum(sorted(t["finished"]) == ["final","qf","qf","qf","qf","sf","sf"] and
                   t["humans"] == 8 and t["finalCompleted"] for t in brackets)
    peak_private = max((r["peakPrivateBytes"] for r in resources if "peakPrivateBytes" in r), default=None)
    if runtime.get("peakPrivateBytes") is not None:
        peak_private = max(peak_private or 0, runtime["peakPrivateBytes"])
    guard = population.get("metrics", {})
    return {
        "directory": directory.name, "scenario": population.get("scenario"),
        "requested": {"online": requested_players, "pvpPairs": pairs, "miners": shape.get("mine"), "shelter": shape.get("shelter")},
        "completed": population.get("completed"), "failure": population.get("failure"), "stop": population.get("stopped"),
        "unexpectedExitCode": runtime.get("unexpectedExitCode"), "hostSafetyStop": runtime.get("hostSafetyStop"),
        "runtimeSamplingError": runtime.get("samplingError"), "forcedCloses": population.get("forcedCloses"),
        "unexpectedCloses": population.get("unexpectedCloses"),
        "peakFreshOnline": max((r["freshOnline"] for r in battles if "freshOnline" in r), default=None),
        "bestWithFullOnline": best_sample(full), "bestWithFullOnlineAndTwoFightingTournaments": best_sample(two),
        "bestWithAnyOnline": best_sample(battles),
        "fullOnlineAndRequestedPairs": observed_window(battles, [r for r in full if r["movingPairs"] >= pairs]),
        "fullOnlineAndRequestedPairsAndAnyTournament": observed_window(battles, with_tournament),
        "fullOnlineAndRequestedPairsAndTwoTournaments": observed_window(battles, proof),
        "fullRoleMixAtOnce": observed_window(battles, all_roles),
        "exactJointSamples": sum("freshOnline" in r for r in battles),
        "bothTournamentFinalsConfirmed": len(brackets) == 2 and finished == 2 if "tournaments" in gameplay else None,
        "tournaments": brackets,
        "peakQueuesUsers": {k: max(row[k] for row in queues) for k in queues[0]} if queues else None,
        "lastBattleSample": best_sample(battles[-1:]), "roles": roles,
        "guardLatencyMs": {phase: guard.get(phase + "/guard") for phase in ("entry", "steady")},
        "nakamaPeakPrivateMiB": round(peak_private / 2**20, 1) if peak_private is not None else None,
        "postgresPeakJobCommitMiB": max((round(r["postgresJobPeakCommitBytes"] / 2**20, 1) for r in resources
                                        if r.get("postgresJobPeakCommitBytes") is not None), default=None),
        "cpuAfterRamp": {"nakama": cpu_usage(after_ramp, "cpuSeconds", "cpuCoresInInterval"),
                         "postgres": cpu_usage(after_ramp, "postgresJobCpuSeconds", "postgresCpuCoresInInterval")},
        "dbTransactionsAfterRamp": database_rates(samples_after_ramp),
        "cpuWholeWork": {"nakama": cpu_usage(resources_work, "cpuSeconds", "cpuCoresInInterval"),
                         "postgres": cpu_usage(resources_work, "postgresJobCpuSeconds", "postgresCpuCoresInInterval")},
        "dbTransactionsWholeWork": database_rates(samples_work),
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", type=Path, nargs="+", help="Directories created by native_population_stack.py")
    args = parser.parse_args()
    for directory in args.run:
        if not directory.is_dir():
            parser.error(f"Run directory does not exist: {directory}")
    print(json.dumps([summarize(directory) for directory in args.run], indent=2))
