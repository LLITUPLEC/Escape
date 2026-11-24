"""Verify a real on-demand mine across a lost reply and a Nakama restart."""
import json
import time
from types import SimpleNamespace
from uuid import uuid4

from run import Suite, valid_swap


def instrument_native_mine(runtime):
    # This is only called on the runner's private copy of the Lua modules.
    module = runtime / "duel_classic_go.lua"
    code = module.read_text(encoding="utf-8")
    for marker, event in [('  assert(#reply.board == 48 and #reply.queues == 6', "move"),
                          ('  return choice.action', "choice")]:
        if code.count(marker) != 1:
            raise ValueError(f"Go mine {event} hook changed")
        witness = f'  if state.mine_turn and reply.engine=="go" then nk.logger_warn("escape_qa_mine_native_{event}") end\n'
        code = code.replace(marker, witness + marker)
    module.write_text(code, encoding="utf-8")


def verify_native_moves(log, offset, require_bot=False):
    with log.open("rb") as stream:
        stream.seek(offset)
        segment = stream.read()
    if (b"escape_qa_mine_native_move" not in segment or b"duel_native_combat_unavailable" in segment
            or b"duel_native_bot_unavailable" in segment):
        raise RuntimeError("Missing a confirmed mine move on Go or observed a failed native turn")
    if require_bot and b"escape_qa_mine_native_choice" not in segment:
        raise RuntimeError("The natural mine encounter did not confirm a native bot decision")


def verify_replay(config_path, restart_nakama):
    args = SimpleNamespace(url="http://127.0.0.1:28350", console_url="http://127.0.0.1:28351", config=config_path)
    suite = Suite(args)
    suite.isolated_only("Mine turn process restart")
    player = suite.player()

    def active_rooms():
        status, rooms = suite.console("GET", "/match?limit=100&authoritative=true")
        assert status == 200 and not rooms.get("cursor"), "Incomplete disposable room inventory"
        return {row["api_match"]["match_id"] for row in rooms.get("matches") or []}

    service_rooms = active_rooms()

    def rpc(name, **kwargs):
        return suite.rpc(player, name, kwargs)

    catalog = rpc("duel_match3_pve_catalog_get", difficulty="easy")
    floor = next(f for f in catalog["mine_floors"] if f["unlocked"] and not f["respawn_left_seconds"])
    create = dict(turn_protocol=1, difficulty="easy", floor=floor["floor"], bot_id=floor["bot_id"],
                  request_id=uuid4().hex, relic_catalog_version=2)
    first = rpc("duel_match3_pve_create", **create)
    assert first.get("ok") and first["match_id"].startswith("mine-turn:"), first.get("err")
    mid = first["match_id"]
    same = rpc("duel_match3_pve_create", **create)
    assert same.get("match_id") == mid and first["energy"] == rpc("duel_player_resources_get")["energy"]
    assert active_rooms() == service_rooms, "A turn-based mine must not occupy an authoritative room"
    revision = 0

    def command(op, data=None, request=None):
        nonlocal revision
        message = request or dict(match_id=mid, op_code=op, request_id=uuid4().hex, revision=revision,
                                  data=json.dumps(data or {}))
        reply = rpc("duel_mine_turn", **message)
        assert reply.get("ok"), reply.get("err")
        revision = reply["revision"]
        events = [(e["op_code"], json.loads(e["data"]) if isinstance(e["data"], str) else e["data"])
                  for e in reply.get("events") or []]
        return message, reply, events

    def last_board(events):
        return next((body for op, body in reversed(events) if int(op) == 10), None)

    _, reply, events = command(0)
    board = last_board(events)
    assert board and len(board["board"]) == 36
    deadline = time.monotonic() + 35
    while board.get("turnPaused") or board["activeUserId"] != player["uid"]:
        assert time.monotonic() < deadline, "Player did not receive a turn"
        if board.get("turnPaused"):
            _, reply, events = command(17)
        else:
            time.sleep(max(.1, min(5, reply.get("next_poll_ms", 600) / 1000)))
            _, reply, events = command(0)
        board = last_board(events) or board
    move = valid_swap(board["board"], race=True)
    request, saved, events = command(13, move)
    moved = last_board(events)
    assert moved and moved.get("actionActorUserId") == player["uid"] and moved.get("actionType") == 1
    _, replay, repeated_events = command(13, request=request)
    assert replay["revision"] == saved["revision"] and repeated_events == events
    print("PASS real mine receives a server-confirmed move, retries the same revision and occupies zero rooms", flush=True)
    restart_nakama()
    suite = Suite(args)
    recovered = rpc("duel_match3_recover", match_id=mid)
    assert recovered.get("active") and recovered.get("match_id") == mid, recovered.get("err")
    _, replay, repeated_events = command(13, request=request)
    assert replay["revision"] == saved["revision"] and repeated_events == events
    _, _, events = command(0)
    restored = last_board(events)
    assert restored and len(restored["board"]) == 36
    ended = rpc("duel_match3_forfeit", match_id=mid)
    assert ended.get("accepted") and ended.get("terminal"), ended.get("err")
    balance = rpc("duel_player_resources_get")
    again = rpc("duel_match3_forfeit", match_id=mid)
    assert again.get("terminal")
    after = rpc("duel_player_resources_get")
    assert all(after[k] == balance[k] for k in ("gold", "ore", "matter", "energy"))
    print("PASS mine recovers through Nginx after real Nakama process loss and settles a repeated surrender once", flush=True)

    player = suite.player()
    create["request_id"] = uuid4().hex
    fresh = rpc("duel_match3_pve_create", **create)
    assert fresh.get("ok"), fresh.get("err")
    mid, revision = fresh["match_id"], 0
    _, reply, events = command(0)
    board = last_board(events)
    deadline = time.monotonic() + 180
    while not reply.get("ended"):
        assert time.monotonic() < deadline, "Natural mine battle did not settle"
        if board.get("turnPaused"):
            _, reply, events = command(17)
        elif board["activeUserId"] == player["uid"]:
            _, reply, events = command(13, valid_swap(board["board"], race=True))
        else:
            time.sleep(max(.1, min(8, reply.get("next_poll_ms", 600) / 1000)))
            _, reply, events = command(0)
        board = last_board(events) or board
    result = next(body for op, body in events if int(op) == 11)
    assert result.get("winnerUserId") and not result.get("matchCancelled")
    paid = rpc("duel_player_resources_get")
    _, final, repeated_events = command(0)
    assert final["ended"] and any(int(op)==11 and body["winnerUserId"]==result["winnerUserId"] for op,body in repeated_events)
    replay_wallet = rpc("duel_player_resources_get")
    assert all(paid[k] == replay_wallet[k] for k in ("gold", "ore", "matter", "energy"))
    print("PASS legal swaps and server-controlled bot turns reach a natural terminal result with a stable wallet", flush=True)
