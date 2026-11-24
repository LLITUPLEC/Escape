"""Correlate native local room failures with a completed Classic population run."""
import argparse
from collections import Counter, defaultdict
from datetime import datetime
import json
from pathlib import Path
import re


CALLBACK = re.compile(r"Classic room ([\da-f-]+)\.escape-test callback (\w+)/(\d+) failed: (.*)")
KINDS = ("init", "join_attempt", "join", "loop", "leave", "signal", "terminate")
UNAVAILABLE = ("duel_native_combat_unavailable", "duel_native_bot_unavailable", "native combat mode step unavailable")
MATCH_ID = re.compile(r"[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}\.escape-test")


def room_failures(directory):
    directory = Path(directory).resolve()
    name = (directory / "log-name.txt").read_text(encoding="ascii").strip()
    if not re.fullmatch(r"native-\d+\.log", name):
        raise ValueError("Unexpected local fixture log")
    log = directory.parent.parent / "native-session-stack" / name
    data = json.loads((directory / "population.json").read_text(encoding="utf8"))
    start, end = (datetime.fromisoformat(data[k].replace("Z", "+00:00")) for k in ("workStarted", "workFinished"))
    ack_file = directory / "classic-first-room-acks.json"
    first_acks = json.loads(ack_file.read_text(encoding="utf8")) if ack_file.is_file() else None
    if first_acks is not None and (not isinstance(first_acks,dict) or any(
            not MATCH_ID.fullmatch(key) or type(stamp) is not int or not start.timestamp()*1000 <= stamp <= end.timestamp()*1000
            for key, stamp in first_acks.items()) or bool(first_acks) != bool(data["gameplay"]["pvp"]["swapsVerified"])):
        raise ValueError("Invalid trace of first confirmed client swaps")
    results = {}
    for phase in ("work", "outsideWork"):
        results[phase] = {"queueFull": 0, "queueShards": set(), "rooms": [], "engineFallbacks": Counter(),
                          "lifecycleErrors": Counter(), "nativeFailures": Counter()}
    with log.open(encoding="utf8", errors="replace") as lines:
        for line in lines:
            if not any(marker in line for marker in ("Match handler signal queue full", "failed: ",
                                                      "_go_fallback", "classic_lifecycle_failed:", *UNAVAILABLE)):
                continue
            record = json.loads(line)
            stamp = datetime.fromisoformat(record["ts"])
            scope = results["work" if start <= stamp <= end else "outsideWork"]
            message = record["msg"]
            if message == "Match handler signal queue full":
                scope["queueFull"] += 1
                scope["queueShards"].add(record["mid"])
            elif (event := CALLBACK.fullmatch(message)):
                room, kind, seq, cause = event.groups()
                client_ack = first_acks.get(room + ".escape-test") if first_acks is not None else None
                # The millisecond of the client receipt must have ENDED before the server logged the failure.
                acknowledged = client_ack is not None and client_ack + 1 <= stamp.timestamp() * 1000
                scope["rooms"].append({"room": room, "kind": kind, "seq": int(seq), "cause": cause,
                                       "acknowledged": acknowledged})
            elif message in ("classic_go_fallback", "duel_board_go_fallback"):
                scope["engineFallbacks"][message] += 1
            elif message.partition(":")[0] in UNAVAILABLE:
                scope["nativeFailures"][message.partition(":")[0]] += 1
            elif message.startswith("classic_lifecycle_failed: "):
                # Keep the Lua error, omitting machine-specific absolute paths.
                detail = message.rsplit(": ", 1)[-1]
                scope["lifecycleErrors"][detail] += 1
    for scope in results.values():
        failures = scope.pop("rooms")
        scope["queueShards"] = len(scope["queueShards"])
        scope["engineFallbacks"] = {key: scope["engineFallbacks"][key] for key in
                                    ("classic_go_fallback", "duel_board_go_fallback")}
        affected = defaultdict(set)
        for event in failures:
            affected[event["kind"]].add(event["room"])
        scope["uniquePublicRooms"] = len({e["room"] for e in failures})
        scope["uniqueRoomsByCallback"] = {k: len(affected[k]) for k in KINDS}
        scope["eventsByCause"] = dict(Counter(e["cause"] for e in failures))
        scope["uniqueBusyRoomsByCallback"] = {
            k: len({e["room"] for e in failures if e["kind"] == k and e["cause"] == "match busy"}) for k in KINDS}
        scope["uniqueOtherRoomsByCallback"] = {
            k: len({e["room"] for e in failures if e["kind"] == k and e["cause"] != "match busy"}) for k in KINDS}
        scope["previouslyAckedRoomsByCallback"] = None if first_acks is None else {
            k: len({e["room"] for e in failures if e["kind"] == k and e["acknowledged"]}) for k in KINDS}
        scope["firstLoopAfterInit"] = len({e["room"] for e in failures if e["kind"] == "loop" and e["seq"] == 2})
        scope["laterLoop"] = len({e["room"] for e in failures if e["kind"] == "loop" and e["seq"] > 2})
        loops = [e["seq"] for e in failures if e["kind"] == "loop"]
        scope["failedLoopSeqRange"] = [min(loops), max(loops)] if loops else []
    return {"run": directory.name, "distinctRoomsWithConfirmedSwap": len(first_acks) if first_acks is not None else None,
            **results}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path, nargs="+")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    output = {"cells": [room_failures(d) for d in args.directory],
              "definitions": {"firstLoopAfterInit": "seq 2 immediately follows successful init, before any join",
                              "laterLoop": "seq >2; the sequence is not evidence of a player move",
                              "queueFull": "individual refused signals to private bridge/worker matches, including retries",
                              "previouslyAckedRoomsByCallback": "A local client had already received a coordinate-matching confirmed swap in this room before the failure. Unknown without a trace. Absence of an earlier ACK does not establish the room was idle.",
                              "uniquePublicRooms": "distinct public room IDs with any logged failed callback"}}
    args.output.write_text(json.dumps(output, indent=2) + "\n", encoding="utf8")
