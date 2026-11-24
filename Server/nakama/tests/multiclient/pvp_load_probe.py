"""Run bounded ordinary Classic and Pro traffic on the Windows loopback fixture."""
import argparse
import base64
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
from statistics import median
from threading import Barrier
import time
import traceback
from types import SimpleNamespace
from uuid import uuid4

from run import Suite, http, valid_swap


def fixture_player(suite):
    suffix = uuid4().hex
    status, tokens = http("http://127.0.0.1:28353", "POST",
                          "/v2/account/authenticate/device?create=true&username=load_" + suffix,
                          {"id": "escape-load-" + suffix}, suite.basic)
    if status != 200:
        raise RuntimeError(f"Disposable account creation received HTTP {status}")
    body = tokens["token"].split(".")[1]
    uid = json.loads(base64.urlsafe_b64decode(body + "=" * (-len(body) % 4)))["uid"]
    player = {"uid": uid, "token": tokens["token"], "epoch": 0}
    suite.players.append(player)
    player["epoch"] = suite.rpc(player, "duel_session_epoch_get")["session_epoch"]
    suite.rpc(player, "duel_match3_stats_get")
    return player


def board_event(socket, match, predicate):
    def read_board(message):
        return json.loads(base64.b64decode(message["match_data"]["data"]))

    def matches(message):
        data = message.get("match_data", {})
        if data.get("match_id") != match:
            return False
        if str(data.get("op_code")) == "14":
            raise RuntimeError("Server rejected normal match input: " + str(read_board(message)))
        return str(data.get("op_code")) == "10" and predicate(read_board(message))

    return read_board(socket.await_message(matches))


def start_turn(socket, mid, pending):
    socket.match_data(mid, 17)
    return board_event(socket, mid, lambda b: not b.get("turnPaused") and b.get("turnEndsAtUnixMs", 0) > 0
                       and b["activeUserId"] == pending["activeUserId"] and b["roundNumber"] == pending["roundNumber"]
                       and b["board"] == pending["board"])


def proof(suite, players, loser, winner, mid, mode, before):
    expected = {loser: (0, 10), winner: (75, 50)}
    for p, prior in zip(players, before):
        uid = p["uid"]
        after = suite.storage("duel_match3_progress", "profile", uid)
        delta = tuple(after.get(name, 0) - prior.get(name, 0) for name in ("gold", "xp"))
        if delta != expected[uid]:
            raise RuntimeError(f"{mode}: did not commit the exact gold and XP deltas")
        mailbox = suite.storage("duel_match3_terminal", "v1", uid)
        terminal = next(row for row in mailbox["receipts"] if row["match_id"] == mid)
        journal = suite.storage("duel_match3_journal", "result:" + terminal["result_id"] + ":pvp", uid)
        if (journal.get("reward_status") != "committed" or journal.get("status") != "complete"
                or journal.get("plan", {}).get("winner") != winner or journal["plan"]["mode"] != mode):
            raise RuntimeError(f"{mode}: did not record a durable reward receipt for both players")


def play(suite, players, mode, active_matches):
    before = time.monotonic()
    a, b = players
    wallet_before = [suite.storage("duel_match3_progress", "profile", p["uid"]) for p in players]
    mid, wa, wb, board = suite.pair(a, b, mode)
    sockets = {a["uid"]: wa, b["uid"]: wb}
    board = start_turn(sockets[board["activeUserId"]], mid, board)
    match_ms = 1_000 * (time.monotonic() - before)
    active_matches.wait(timeout=15)
    swap_ms = []
    for _ in range(4):
        active = board["activeUserId"]
        socket = sockets[active]
        if board.get("turnPaused"):
            board = start_turn(socket, mid, board)
        started = time.monotonic()
        socket.match_data(mid, 13, valid_swap(board["board"], race=True))
        sent_at = board["serverNowUnixMs"]
        board = board_event(socket, mid, lambda b: b.get("actionType") == 1 and b.get("actionActorUserId") == active
                            and b["serverNowUnixMs"] >= sent_at)
        swap_ms.append(1_000 * (time.monotonic() - started))
    started = time.monotonic()
    params = {"match_id": mid}
    original = suite.rpc(a, "duel_match3_forfeit", params)
    final_a, final_b = wa.event(mid, 11), wb.event(mid, 11)
    retry = suite.rpc(a, "duel_match3_forfeit", params)
    if not (original.get("accepted") and retry.get("terminal")
            and final_a.get("winnerUserId") == final_b.get("winnerUserId") == b["uid"]
            and final_b.get("rewardGold") == 75 and final_b.get("rewardXp") == 50):
        raise RuntimeError("Both players must receive the same terminal result and a durable replay")
    payout_ms = 1_000 * (time.monotonic() - started)
    proof(suite, players, a["uid"], b["uid"], mid, mode, wallet_before)
    wa.close()
    wb.close()
    return {"mode": mode, "match_ms": round(match_ms, 2),
            "swap_ms": [round(ms, 2) for ms in swap_ms], "payout_replay_ms": round(payout_ms, 2)}


def timed_forfeit(suite, players, mode):
    a, b = players
    before = [suite.storage("duel_match3_progress", "profile", p["uid"]) for p in players]
    mid, wa, wb, board = suite.pair(a, b, mode)
    sockets = {a["uid"]: wa, b["uid"]: wb}
    first = board["activeUserId"]
    second = next(uid for uid in sockets if uid != first)
    # Both players miss their first active turn. Only the first player will
    # reach a second miss, despite the other player's independent first miss.
    for active, next_player in ((first, second), (second, first), (first, None)):
        ws = sockets[active]
        ready = start_turn(ws, mid, board)
        budget = ready["turnEndsAtUnixMs"] - ready["serverNowUnixMs"]
        if budget <= 0 or budget > 5_000:
            raise RuntimeError(f"{mode}: test did not capture the five-second timeout setting")
        if next_player is not None:
            board = board_event(ws, mid, lambda b: b["activeUserId"] == next_player and b.get("turnPaused")
                                and b["serverNowUnixMs"] > ready["serverNowUnixMs"])
    results = [ws.event(mid, 11) for ws in (wa, wb)]
    if not all(result.get("winnerUserId") == second and result.get("endReason") == "consecutive_turn_timeouts"
               and result.get("rewardGold") == 75 for result in results):
        raise RuntimeError(f"{mode}: expected the second consecutive missed turn to settle the match")
    proof(suite, players, first, second, mid, mode, before)
    print(f"PASS {mode}: two real turn timeouts settle only the losing player's streak")
    return {"mode": mode, "finished": True}


def verify_timeouts(suite):
    settings = "/storage/duel_server_settings/balance/00000000-0000-0000-0000-000000000000"
    status, _ = suite.console("GET", settings)
    if status != 404:
        raise RuntimeError("The timeout scenario requires disposable default balance settings")
    status, _ = suite.console("PUT", settings, {"version": "*", "permission_read": 0, "permission_write": 0,
        "value": json.dumps({"schema": 1, "values": {"combat.turn_seconds": 5}})})
    if status != 200:
        raise RuntimeError("Could not set the fixture's five-second turn duration")
    try:
        time.sleep(1.1)  # Expire the previous server settings snapshot in the fixture.
        players = [fixture_player(suite) for _ in range(4)]
        with ThreadPoolExecutor(max_workers=2) as pool:
            classic = pool.submit(timed_forfeit, suite, players[:2], "classic")
            pro = pool.submit(timed_forfeit, suite, players[2:], "pro")
            return [classic.result(), pro.result()]
    finally:
        suite.console("DELETE", settings)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--pairs", type=int, default=12, choices=range(2, 17))
    parser.add_argument("--verify-timeouts", action="store_true")
    args = parser.parse_args()
    config = json.loads(args.config.read_text())
    if config["console"]["username"] != "test-admin" or not all(
        address.rsplit("/", 1)[-1].split("?", 1)[0] == "escape_test" for address in config["database"]["address"]
    ):
        parser.error("Use the isolated test database and console account")
    suite = Suite(SimpleNamespace(config=args.config, url="http://127.0.0.1:28350",
                                  console_url="http://127.0.0.1:28351", fail_fast=True))
    rows, errors, timeouts = [], [], []
    try:
        players = [fixture_player(suite) for _ in range(2 * args.pairs)]
        active_matches = Barrier(args.pairs)
        with ThreadPoolExecutor(max_workers=args.pairs) as pool:
            futures = [pool.submit(play, suite, players[i * 2:i * 2 + 2],
                                   "classic" if i % 2 == 0 else "pro", active_matches) for i in range(args.pairs)]
            for future in futures:
                try:
                    rows.append(future.result())
                except (RuntimeError, OSError, KeyError, ValueError) as error:
                    errors.append(f"{type(error).__name__}: {error}")
                    if len(errors) == 1:
                        traceback.print_exc()
        if args.verify_timeouts:
            try:
                timeouts = verify_timeouts(suite)
            except (RuntimeError, OSError, KeyError, ValueError) as error:
                errors.append(f"{type(error).__name__}: {error}")
                traceback.print_exc()
    finally:
        suite.cleanup()
        errors.extend(suite.errors)
        errors.extend(suite.failures)
        samples = sorted(ms for row in rows for ms in row["swap_ms"])
        report = {"matches_requested": args.pairs, "matches_passed": len(rows), "clients": 2 * args.pairs,
                  "swaps_verified": len(samples), "swap_p50_ms": median(samples) if samples else None,
                  "swap_p95_ms": samples[(len(samples) * 95 + 99) // 100 - 1] if samples else None,
                  "matches": rows, "timeouts": timeouts, "errors": errors}
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, indent=2), encoding="utf-8")
        print(json.dumps({key: value for key, value in report.items() if key != "matches"}))
    return int(bool(errors or suite.failures))


if __name__ == "__main__":
    raise SystemExit(main())
