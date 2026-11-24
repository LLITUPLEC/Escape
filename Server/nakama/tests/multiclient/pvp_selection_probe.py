"""Verify private selection and authoritative move playback with paired loopback clients."""
import base64
import json
import time
from uuid import uuid4

from paid_capacity_probe import FundedMatchProbe
from pvp_load_probe import board_event
from run import valid_swap
from session_gateway_probe import ProbeFailure, main


def matching_cells(board):
    return {cell for i in range(36)
            for step, in_bounds in ((1, i % 6 < 4), (6, i // 6 < 4))
            if in_bounds and board[i] == board[i + step] == board[i + 2 * step] > 0
            for cell in (i, i + step, i + 2 * step)}


def adjacent_swaps(board):
    for y in range(6):
        for x in range(6):
            for tx, ty in ((x + 1, y), (x, y + 1)):
                if tx >= 6 or ty >= 6:
                    continue
                i, j = 6 * y + x, 6 * ty + tx
                if board[i] == board[j]:
                    continue
                cells = list(board)
                cells[i], cells[j] = cells[j], cells[i]
                yield {"actionType": 1, "fromX": x, "fromY": y, "toX": tx, "toY": ty}, cells


def invalid_swap(board):
    for move, cells in adjacent_swaps(board):
        if not matching_cells(cells):
            return move
    raise ProbeFailure("Fixture did not find an adjacent swap with no match")


def cascade_swap(board):
    for move, cells in adjacent_swaps(board):
        cleared = matching_cells(cells)
        if not cleared:
            continue
        # Prefer a move with a guaranteed cascade among the visible tiles.
        # Ignore the unknown tiles that could fall in from above.
        falling = [0] * 36
        for x in range(6):
            visible = [i for i in range(x, 36, 6) if i not in cleared]
            for source, target in zip(reversed(visible), range(30 + x, -1, -6)):
                falling[target] = cells[source]
        if matching_cells(falling):
            return move
    return valid_swap(board, race=True)


def position(board):
    return board["board"], board["activeUserId"], board["roundNumber"]


class SelectionProbe(FundedMatchProbe):
    def matchmaker_pair(self, mode):
        players = [self.funded_guest() for _ in range(2)]
        sockets = [self.connect(player, self.epochs[player.uid]) for player in players]
        for player, ws in zip(players, sockets):
            request = str(uuid4())
            self.check(self.game_rpc(player, "duel_match_capacity_wait", mode=mode, request_id=request).get("ready"),
                       f"{mode} admits the disposable player")
            if mode == "race":
                self.check(self.game_rpc(player, "duel_match3_race_enter", capacity_request_id=request).get("ok"),
                           "Descent admits a paid human entrant")
            ticket = ws.command("matchmaker_add", {"min_count": 2, "max_count": 2, "count_multiple": 1,
                "query": "+properties.mode:match3 +properties.rules:" + mode,
                "string_properties": {"mode": "match3", "rules": mode, "capacity_request_id": request}})
            self.check(bool(ticket.get("matchmaker_ticket", {}).get("ticket")), f"{mode} issues a real matchmaking ticket")
        mids = [ws.await_message(lambda m: "matchmaker_matched" in m, timeout=35)["matchmaker_matched"].get("match_id")
                for ws in sockets]
        self.check(bool(mids[0]) and mids[0] == mids[1], f"{mode} pairs two human sockets in the same room")
        self.verify_room(mode, mids[0], dict(zip((player.uid for player in players), sockets)), players)

    def tournament_pair(self):
        players = [self.funded_guest(tournament=True) for _ in range(8)]
        for player in players:
            request = str(uuid4())
            deadline = time.monotonic() + 70
            while True:
                entry = self.game_rpc(player, "duel_arena_queue_join", capacity_request_id=request, **self.tier)
                if entry.get("ok") or entry.get("err") != "capacity_queued" or time.monotonic() >= deadline:
                    break
                time.sleep(entry.get("retry_after_seconds", 8))
            self.check(entry.get("ok"), f"The gold bracket admits a disposable human entrant ({entry.get('err', 'ok')})")
        deadline = time.monotonic() + 60
        while time.monotonic() < deadline:
            status = self.game_rpc(players[0], "duel_arena_queue_poll", **self.tier)
            quarterfinals = status.get("tournament", {}).get("qf") or []
            pair = next((row for row in quarterfinals if row.get("status") == "fighting" and row.get("match_id")), None)
            if pair:
                break
            time.sleep(1)
        else:
            raise ProbeFailure("The gold bracket did not open a human quarterfinal")
        members = [player for player in players if player.uid in (pair["uid_a"], pair["uid_b"])]
        self.check(len(members) == 2, "The gold quarterfinal pairs two human clients")
        sockets = {player.uid: self.connect(player, self.epochs[player.uid]) for player in members}
        self.verify_room("arena", pair["match_id"], sockets, members)

    def request_snapshot(self, mode, ws, mid, expected):
        # A later request on the same room gives us a reply after earlier data
        # was processed, and lets us observe unexpected frames without sleeps.
        ws.match_data(mid, 16)
        message = ws.await_message(lambda m: m.get("match_data", {}).get("match_id") == mid or "error" in m)
        data = message.get("match_data", {})
        opcode = str(data.get("op_code"))
        self.check(opcode == "10", f"{mode} receives only a BoardSync at the snapshot boundary (opcode {opcode})")
        snapshot = json.loads(base64.b64decode(data["data"], validate=True))
        self.check(position(snapshot) == position(expected) and snapshot["actionType"] == 0 and not snapshot.get("animSteps"),
                   f"{mode} snapshot preserves the board and turn and carries no action to animate")

    def ready(self, mid, sockets, board):
        sockets[board["activeUserId"]].match_data(mid, 17)
        first, _ = [board_event(ws, mid, lambda b: not b["turnPaused"] and b["turnEndsAtUnixMs"] > 0
                                and position(b) == position(board)) for ws in sockets.values()]
        return first

    def verify_room(self, mode, mid, sockets, players):
        for uid, ws in sockets.items():
            self.join_match(ws, mid, self.epochs[uid])
        first, second = [ws.event(mid, 10) for ws in sockets.values()]
        same_room = self.game_rpc(players[0], "duel_match3_recover", match_id=mid)
        self.check(same_room.get("active") and same_room.get("mode") == "pvp"
                   and same_room.get("pvp_pro") == (mode == "pro") and same_room.get("pvp_race") == (mode == "race")
                   and bool(same_room.get("arena_round")) == (mode == "arena") and position(first) == position(second),
                   f"{mode} clients see the same initial board in the requested mode")
        board = self.ready(mid, sockets, first)
        actor_uid = board["activeUserId"]
        actor = sockets[actor_uid]
        peer_uid = next(uid for uid in sockets if uid != actor_uid)
        peer = sockets[peer_uid]
        for x, selected in ((0, True), (1, True), (1, False)):
            actor.match_data(mid, 15, {"x": x, "y": 0, "selected": selected})
        self.request_snapshot(mode, actor, mid, board)
        self.request_snapshot(mode, peer, mid, board)

        actor.match_data(mid, 13, invalid_swap(board["board"]))
        self.check(actor.event(mid, 14).get("reason") == "invalid_swap", f"{mode} rejects the adjacent swap with no match")
        self.request_snapshot(mode, peer, mid, board)

        for _ in range(16):
            active = board["activeUserId"]
            move = cascade_swap(board["board"])
            sockets[active].match_data(mid, 13, move)
            results = [board_event(ws, mid, lambda b: b.get("actionActorUserId") == active and b.get("actionType") == 1)
                       for ws in sockets.values()]
            board = results[0]
            steps = board.get("animSteps") or []
            expected_phases = [1, 2] * (len(steps) // 2)
            self.check(results[0] == results[1] and all(board[key] == value for key, value in move.items())
                       and bool(steps) and [frame["phase"] for frame in steps] == expected_phases
                       and all(len(frame["board"]) == 36 for frame in steps),
                       f"{mode} both clients receive the same swap coordinates, clear and fall frames, board and next turn")
            if len(steps) >= 4:
                break
            board = self.ready(mid, sockets, board)
        else:
            raise ProbeFailure(f"{mode} did not produce a second cascade within 16 swaps")
        self.check(len(steps) >= 4, f"{mode} delivers a follow-up cascade to both clients")

        actor.close()
        self.sockets.remove(actor)
        self.check(peer.event(mid, 18).get("disconnectedUserId") == actor_uid,
                   f"{mode} the peer observes a real disconnect")
        player = next(player for player in players if player.uid == actor_uid)
        actor = self.connect(player, self.epochs[actor_uid])
        self.join_match(actor, mid, self.epochs[actor_uid])
        restored = actor.event(mid, 10)
        self.check(position(restored) == position(board) and restored["actionType"] == 0 and not restored.get("animSteps"),
                   f"{mode} reconnect restores the same board and turn without replaying the previous swap")
        self.request_snapshot(mode, peer, mid, restored)
        actor.match_data(mid, 12)
        self.check(peer.event(mid, 11).get("winnerUserId") == peer_uid, f"{mode} settles normally after reconnect")
        for ws in (actor, peer):
            ws.close()
            self.sockets.remove(ws)

    def run(self):
        self.authenticate_console()
        for mode in ("classic", "pro", "race"):
            self.stage = mode
            self.matchmaker_pair(mode)
        self.stage = "gold tournament quarterfinal"
        self.tournament_pair()


if __name__ == "__main__":
    raise SystemExit(main(SelectionProbe))
