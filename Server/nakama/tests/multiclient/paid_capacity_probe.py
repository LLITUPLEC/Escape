"""Exercise paid human Race and an eight-human tournament on a capacity-one loopback fixture."""
import json
import time
from uuid import uuid4

from pvp_load_probe import board_event
from session_gateway_probe import Probe, ProbeFailure, main


class FundedMatchProbe(Probe):
    def __init__(self, game, console, config):
        super().__init__(game, console, config)
        self.epochs = {}
        self.tier = {"arena_kind": "gold", "bet_tier": "600"}

    def authenticate_console(self):
        status, login, _ = self.console.request("POST", "/v2/console/authenticate", {
            "username": self.console_config["username"], "password": self.console_config["password"]})
        self.assert_status(status, 200, "Disposable Console authentication")
        self.console_session = "Bearer " + login["token"]

    def game_rpc(self, player, name, **values):
        return self.rpc(player, name, {"session_epoch": self.epochs[player.uid], **values})

    def funded_guest(self, tournament=False):
        player = self.guest("capacity-paid-" + uuid4().hex)
        self.epochs[player.uid] = self.epoch(player)
        path = "/v2/console/storage/duel_match3_progress/profile/" + player.uid
        status, row, _ = self.console.request("GET", path, authorization=self.console_session)
        if status not in (200, 404):
            raise ProbeFailure(f"Could not read fixture wallet (HTTP {status})")
        profile = json.loads(row["value"]) if status == 200 else {}
        profile.update(gold=5000, matter=100)
        if tournament:
            profile["mine"] = {"unlocked": {"easy": 1, "medium": 0, "hard": 0},
                               "floor_states": {"easy:1": {"wins": 10}}}
        status, _, _ = self.console.request("PUT", path, {
            "value": json.dumps(profile), "permission_read": 0, "permission_write": 0,
            "version": row.get("version", "*"),
        }, self.console_session)
        self.assert_status(status, 200, "Prepare synthetic participant")
        return player


class PaidCapacityProbe(FundedMatchProbe):
    def __init__(self, game, console, config):
        super().__init__(game, console, config)
        if "ESCAPE_MATCH_CAPACITY=1" not in config["runtime"].get("env", []):
            raise ValueError("This probe requires ESCAPE_MATCH_CAPACITY=1")

    def wallet(self, player, resource):
        data = self.game_rpc(player, "duel_player_resources_get")
        if not data.get("ok"):
            raise ProbeFailure("Could not read fixture wallet")
        return data[resource]

    def play(self, mid, left, right, flag, sockets=None):
        # A tournament entrant may be idle through several other full rounds.
        # Each room reconnects with the same signed login and verifies its epoch.
        a, b = sockets or (self.connect(left, self.epochs[left.uid]), self.connect(right, self.epochs[right.uid]))
        for player, ws in ((left, a), (right, b)):
            self.join_match(ws, mid, self.epochs[player.uid])
        for ws in (a, b):
            initial = ws.event(mid, 10)
            self.check(bool(initial.get(flag)), "Both players receive the admitted " + flag + " board")
            ws.match_data(mid, 17)
        board_event(a, mid, lambda v: not v.get("turnPaused") and v.get("turnEndsAtUnixMs", 0) > 0)
        a.match_data(mid, 12)
        self.check(b.event(mid, 11).get("winnerUserId") == right.uid,
                   "The authoritative room completes and pays its actual winner")
        for ws in (a, b):
            ws.close()
            self.sockets.remove(ws)

    def human_race(self):
        self.stage = "Two human Race entries share one room"
        old, current, waiting = (self.funded_guest() for _ in range(3))
        request = str(uuid4())
        tickets = []
        for player in (old, current):
            extras = {}
            if player == current:
                seat = self.game_rpc(player, "duel_match_capacity_wait", mode="race", request_id=request)
                self.check(seat.get("ready"), "Second Race participant fills the other half of the room")
                extras["capacity_request_id"] = request
            entry = self.game_rpc(player, "duel_match3_race_enter", **extras)
            self.check(entry.get("ok") and entry.get("matter") == 100 and self.wallet(player, "matter") == 100,
                       "Race fee remains in each wallet before the human match exists")
            ws = self.connect(player, self.epochs[player.uid])
            ticket = ws.command("matchmaker_add", {"min_count": 2, "max_count": 2, "count_multiple": 1,
                "query": "+properties.mode:match3 +properties.rules:race",
                "string_properties": {"mode": "match3", "rules": "race", **extras}})
            self.check(bool(ticket.get("matchmaker_ticket")), "Real Race matchmaker accepts the player's ticket")
            tickets.append(ws)
        mids = [ws.await_message(lambda m: "matchmaker_matched" in m, timeout=35)["matchmaker_matched"]["match_id"]
                for ws in tickets]
        self.check(bool(mids[0]) and mids[0] == mids[1] and
                   [self.wallet(p, "matter") for p in (old, current)] == [98, 98],
                   "Exactly one real Race room debits both players once")
        queued_id = str(uuid4())
        blocked = self.game_rpc(waiting, "duel_match3_race_enter", capacity_request_id=queued_id)
        self.check(blocked.get("queued") and self.wallet(waiting, "matter") == 100,
                   "Third Race player queues without a fee while the room is occupied")
        self.check(self.game_rpc(waiting, "duel_match_capacity_cancel", mode="race", request_id=queued_id).get("ok"),
                   "Third player cancels their own waiting slot")
        self.play(mids[0], old, current, "pvpRace", sockets=tickets)
        self.check([self.wallet(p, "matter") for p in (old, current, waiting)] == [98, 102, 100],
                   "The Race pays the configured four matter once and leaves the waiting player whole")

    def arena(self):
        self.stage = "Eight real entrants wait for four quarterfinals"
        entrants = [self.funded_guest(tournament=True) for _ in range(8)]
        owners = {p.uid: p for p in entrants}
        for player in entrants:
            attempt = str(uuid4())
            deadline = time.monotonic() + 70
            while True:
                reply = self.game_rpc(player, "duel_arena_queue_join", capacity_request_id=attempt, **self.tier)
                if reply.get("ok"):
                    break
                if reply.get("err") != "capacity_queued" or time.monotonic() >= deadline:
                    raise ProbeFailure("Tournament entry failed: " + str(reply.get("err")))
                time.sleep(2)
        self.check(all(self.wallet(p, "gold") == 5000 for p in entrants),
                   "All eight wallets keep their fee after the bracket is assembled and before fights are admitted")
        played, rounds = set(), []
        watcher = entrants[0]
        until = time.monotonic() + 240
        while len(rounds) < 7:
            if time.monotonic() > until:
                raise ProbeFailure("Seven tournament rooms did not progress before the timeout")
            status = self.game_rpc(watcher, "duel_arena_queue_poll", **self.tier)
            bracket = status.get("tournament", {})
            if not status.get("ok") or not bracket.get("active"):
                raise ProbeFailure("Tournament disappeared before the final")
            playing = [p for k in ("qf", "sf", "final_pairs") for p in (bracket.get(k) or [])
                       if p.get("status") == "fighting" and p.get("match_id")]
            if not playing:
                time.sleep(2)
                continue
            self.check(len(playing) == 1, "Capacity one admits exactly one tournament pair at a time")
            pair = playing[0]
            left, right = owners[pair["uid_a"]], owners[pair["uid_b"]]
            mid = pair["match_id"]
            self.check(mid not in rounds, "Admission promotes a new pair after a completed room")
            played.update((left.uid, right.uid))
            gold = {p.uid: self.wallet(p, "gold") for p in entrants}
            self.check(all(gold[p.uid] == (4400 if p.uid in played else 5000) for p in entrants),
                       "Only players admitted to their first tournament fight have paid the 600 gold")
            replay = self.game_rpc(right, "duel_arena_queue_poll", **self.tier)["tournament"]
            self.check(replay.get("join_match_id") == mid and self.wallet(right, "gold") == gold[right.uid],
                       "Polling the admitted pair again keeps its room and cannot repeat its fee")
            self.play(mid, left, right, "arenaRound")
            watcher = right
            rounds.append(mid)
        self.check(len(played) == len(entrants) and len(set(rounds)) == 7,
                   "Four quarterfinals, two semifinals and one final completed with one entry fee per player")
        for player in entrants:
            self.game_rpc(player, "duel_arena_queue_poll", **self.tier)

    def run(self):
        self.authenticate_console()
        self.human_race()
        self.arena()


if __name__ == "__main__":
    raise SystemExit(main(PaidCapacityProbe))
