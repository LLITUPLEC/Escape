"""Replay a persisted ore semifinal across a real Nakama process loss on the disposable native stack."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from types import SimpleNamespace
import time
import uuid

from run import Suite


SYSTEM = "00000000-0000-0000-0000-000000000000"
TIER = {"arena_kind": "ore", "bet_tier": "2000"}


def verify_replay(config_path, restart_nakama):
    runtime_file = config_path.parents[1] / "runtime/arena_tournament.lua"
    print("Testing arena_tournament.lua SHA256 " + hashlib.sha256(runtime_file.read_bytes()).hexdigest(), flush=True)
    args = SimpleNamespace(url="http://127.0.0.1:28350", console_url="http://127.0.0.1:28351", config=config_path)
    suite = Suite(args)
    suite.isolated_only("Arena process restart")
    owner, spectator = suite.player(), suite.player()
    uid, tid = owner["uid"], str(uuid.uuid4())
    suite.seed_tournament_access(owner, ore=8000)
    joined = suite.rpc(owner, "duel_arena_queue_join", TIER)
    assert joined["ok"] and joined["entry_cost"]["amount"] == 2000
    registry = suite.storage("arena_queue", "state", SYSTEM)
    ref = registry["users"][uid]
    cost = dict(ref["entry_cost"])
    registry["queues"] = {}
    ref["tid"] = tid

    def store(collection, key, value):
        path = f"/storage/{collection}/{key}/{SYSTEM}"
        status, before = suite.console("GET", path)
        assert status in (200, 404)
        payload = {"value": json.dumps(value), "version": before.get("version", "*") if status == 200 else "*",
                   "permission_read": 0, "permission_write": 0}
        assert suite.console("PUT", path, payload)[0] == 200

    def pair(a, b, winner=None):
        return {"uid_a": a, "uid_b": b, "display_a": parts[a]["display"], "display_b": parts[b]["display"],
                "bot_a": a != uid, "bot_b": b != uid, "status": "done" if winner else "pending",
                "match_id": "", "winner_uid": winner or ""}

    bots = [f"zz-bot-{i}" for i in range(7)]
    parts = {key: {"bot": True, "display": "Bot " + str(n)} for n, key in enumerate(bots)}
    parts[uid] = {"bot": False, "display": "Explorer", "entry_cost": cost}
    if ref.get("debit_at_start"):
        parts[uid]["debit_at_start"] = True
        assert suite.rpc(owner, "duel_player_resources_get")["ore"] == 8000, "Charged while waiting"
    quarter = [pair(uid, bots[0], uid), pair(bots[1], bots[2], bots[1]),
               pair(bots[3], bots[4], bots[3]), pair(bots[5], bots[6], bots[5])]
    other_semi = pair(bots[3], bots[5], bots[5])
    record = {"id": tid, "phase": "sf", "kind": "ore", "bet_tier": "2000", "bracket_size": 8,
              "parts": parts, "qf": quarter, "sf": [pair(uid, bots[1]), other_semi], "final": [],
              "eliminated": {}, "bet_score": {uid: 1}, "bet_wins": {uid: 2}, "bet_losses": {uid: 1},
              "side_bets": {}, "bets_resolved": {"qf": True}, "bet_counted": {}}
    store("arena_tournament", tid, record)
    store("arena_queue", "state", registry)

    def poll(player):
        reply = suite.rpc(player, "duel_arena_queue_poll", TIER)
        assert reply["ok"], reply.get("err")
        return reply["tournament"]

    def enter(mid):
        ws = suite.connect(owner)
        assert "match" in ws.command("match_join", {"match_id": mid})
        board = ws.event(mid, 10)
        assert board["arenaRound"] == "sf"
        return ws

    old_mid = poll(owner)["join_match_id"]
    original = enter(old_mid)
    assert suite.rpc(owner, "duel_player_resources_get")["ore"] == 6000, "First room must debit the stake once"
    before_loss = suite.storage("arena_tournament", tid, SYSTEM)
    restart_nakama()
    original.close()
    suite = Suite(args)
    assert not poll(spectator).get("active")
    assert suite.storage("arena_tournament", tid, SYSTEM) == before_loss
    assert not suite.rpc(owner, "duel_match3_recover", {"match_id": old_mid}).get("active")
    first = poll(owner)
    assert first["phase"] == "sf" and first["id"] == tid and not first.get("join_match_id")
    deadline = time.monotonic() + 45
    new_mid = ""
    while not new_mid and time.monotonic() < deadline:
        time.sleep(1)
        with ThreadPoolExecutor(max_workers=3) as pool:
            observed = {row.get("join_match_id") for row in pool.map(poll, [owner] * 3)} - {"", None}
        assert len(observed) <= 1 and old_mid not in observed
        if observed:
            new_mid, = observed
    assert new_mid and new_mid != old_mid
    assert poll(owner)["join_match_id"] == new_mid
    replay = enter(new_mid)
    try:
        deadline = time.monotonic() + 8
        service_labels = {"service=escape_classic_lifecycle", "escape_classic_rules_go"}
        while True:
            status, matches = suite.console("GET", "/match?limit=100&authoritative=true")
            assert status == 200 and not matches.get("cursor"), "Incomplete fixture room inventory"
            rooms = [row["api_match"] for row in matches["matches"]]
            public_rooms = {room["match_id"] for room in rooms if room.get("label") not in service_labels}
            if public_rooms == {new_mid}:
                break
            assert time.monotonic() < deadline, ("Unexpected number of public matches", len(public_rooms))
            time.sleep(.25)
        after = suite.storage("arena_tournament", tid, SYSTEM)
        for key in ("qf", "parts", "bet_wins", "bet_losses", "bet_score"):
            assert after[key] == before_loss[key], key
        assert after["sf"][1] == before_loss["sf"][1]
        assert suite.rpc(owner, "duel_player_resources_get")["ore"] == 6000
        result = suite.forfeit_with_lost_ack_retry(owner, new_mid)
        assert result.get("terminal") and result.get("accepted"), result.get("err")
        completed = suite.storage("arena_tournament", tid, SYSTEM)
        assert completed["sf"][0]["winner_uid"] == bots[1] and completed["phase"] == "done"
        assert not poll(owner).get("active")
    finally:
        replay.close()
    print("PASS real process restart, owner-only replay, parallel polling, preserved bracket/stake and durable result", flush=True)
