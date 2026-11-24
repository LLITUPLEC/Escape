"""Exercise the public 6 Hz Go rooms through game RPCs, sockets and Nakama's registry."""
import json
import time
from urllib.parse import quote
from uuid import uuid4

from pvp_selection_probe import SelectionProbe
from pvp_load_probe import board_event, start_turn
from run import valid_swap
from session_gateway_probe import main


class GoRooms(SelectionProbe):
    def __init__(self, game, console, config):
        super().__init__(game, console, config)
        if not {"ESCAPE_DUEL_GO=1", "ESCAPE_LOCAL_DUEL_GO=1"}.intersection(config["runtime"]["env"]):
            raise ValueError("Requires the disposable all-mode Go profile")
        self.registered_at = []

    def guest(self, device):
        # Many scenarios share a single client IP. Stay within the normal
        # gateway login budget while registering successive disposable seats.
        if len(self.registered_at) >= 12:
            time.sleep(max(0, self.registered_at[-12] + 61 - time.monotonic()))
        self.registered_at.append(time.monotonic())
        return super().guest(device)

    def registry(self, mid, mode):
        status, body, _ = self.console.request("GET", "/v2/console/match?match_id=" + quote(mid, safe=""),
                                                authorization=self.console_session)
        self.assert_status(status, 200, "Exact Nakama match lookup")
        matches = [row.get("api_match", {}) for row in body.get("matches", [])]
        self.check(len(matches) == 1 and matches[0].get("match_id") == mid
                   and matches[0].get("authoritative") and matches[0].get("tick_rate") == 6
                   and matches[0].get("handler_name") == "escape_duel_room_go",
                   mode + " uses the authoritative escape_duel_room_go handler at 6 Hz")

    def verify_room(self, mode, mid, sockets, players):
        self.registry(mid, mode)
        super().verify_room(mode, mid, sockets, players)

    def solo(self, label, entry, player):
        self.check(entry.get("ok") and bool(entry.get("match_id")), label + " real admission succeeds")
        mid = entry["match_id"]
        self.registry(mid, label)
        if label == "boss practice":
            other = self.funded_guest()
            visitor = self.connect(other, self.epochs[other.uid])
            denied = visitor.command("match_join", {"match_id": mid})
            self.check("match" not in denied and "error" in denied, "practice rejects another authenticated account")
        ws = self.connect(player, self.epochs[player.uid])
        # The Unity practice entry joins directly. Sending recovery metadata to
        # a deliberately non-resumable training session requests a different operation.
        joined = ws.command("match_join", {"match_id": mid})
        self.check("match" in joined, label + " accepts the authenticated owner")
        snapshot = ws.event(mid, 10)
        self.check(len(snapshot["board"]) == 36, label + " joins a live board")
        if label == "boss practice":
            self.check(snapshot.get("globalBossPractice") is True, "owner joins the protected practice room")
        if snapshot.get("globalBoss"):
            prior = snapshot["bossActionSequence"]
            for _ in range(8):
                if snapshot["activeUserId"] != player.uid:
                    break
                board = start_turn(ws, mid, snapshot) if snapshot.get("turnPaused") else snapshot
                ws.match_data(mid, 13, valid_swap(board["board"]))
                snapshot = board_event(ws, mid, lambda b: b.get("actionType") == 1
                                       and b.get("actionActorUserId") == player.uid)
                self.check(snapshot["bossActionSequence"] == prior + 1 and bool(snapshot["animSteps"]),
                           label + " commits the player's move before sending the cascade")
                prior = snapshot["bossActionSequence"]
            self.check(snapshot["activeUserId"] != player.uid, label + " transfers control to the boss")
            start_turn(ws, mid, snapshot)
            adapted = board_event(ws, mid, lambda b: b.get("bossAdaptationTriggered"))
            screamed = board_event(ws, mid, lambda b: b.get("bossScreamTriggered"))
            self.check(adapted["bossActionSequence"] == prior + 1
                       and screamed["bossActionSequence"] == prior + 2 and screamed["bossScreamDamage"] > 0,
                       label + " commits adaptation and scream exactly once on the first boss turn")
        ws.close()
        self.sockets.remove(ws)

    def run(self):
        self.authenticate_console()
        self.stage = "boss practice"
        player = self.funded_guest()
        self.solo(self.stage, self.game_rpc(player, "duel_global_boss_practice"), player)
        self.stage = "weekly boss"
        player = self.funded_guest()
        self.game_rpc(player, "duel_character_get")
        path = "/v2/console/storage/duel_match3_character/sheet/" + player.uid
        status, row, _ = self.console.request("GET", path, authorization=self.console_session)
        self.check(status in (200,404), "Read synthetic boss participant")
        sheet = json.loads(row["value"]) if status == 200 else {}
        sheet.update(inventory=["global_boss_teleport"], inventory_counts=[1])
        status, _, _ = self.console.request("PUT", path, {"version": row.get("version", "*"), "value": json.dumps(sheet),
                                                          "permission_read": 1, "permission_write": 0}, self.console_session)
        self.assert_status(status, 200, "Fund one synthetic boss admission")
        event = self.game_rpc(player, "duel_global_boss_get")
        self.solo(self.stage, self.game_rpc(player, "duel_global_boss_enter", event_id=event["event_id"],
                                           request_id=str(uuid4())), player)
        self.stage = "legacy realtime mine"
        player = self.funded_guest()
        self.solo(self.stage, self.game_rpc(player, "duel_match3_pve_create", floor=1, bot_id="mine_1",
                                          difficulty="easy", request_id=str(uuid4())), player)
        for mode in ("classic", "pro", "race"):
            self.stage = mode
            self.matchmaker_pair(mode)
        self.stage = "friendly"
        a, b = self.funded_guest(), self.funded_guest()
        for player, friend in ((a,b), (b,a)):
            status, _ = self.player_request(player, "POST", "/v2/friend?ids=" + friend.uid, {})
            self.assert_status(status, 200, "Set up synthetic friendship")
        sockets = {p.uid: self.connect(p, self.epochs[p.uid]) for p in (a,b)}
        invite = self.game_rpc(a, "duel_friends_race_invite", target_user_id=b.uid, kind="race")
        ready = self.game_rpc(b, "duel_friends_race_respond", invite_id=invite["invite_id"], accept=True)
        self.check(ready.get("ok"), "friendly invitation accepted")
        mid = ready["match_id"]
        self.registry(mid, self.stage)
        for uid, ws in sockets.items():
            self.join_match(ws, mid, self.epochs[uid])
        for ws in sockets.values():
            board = ws.event(mid,10)
            self.check(board.get("friendlyMatch") and board.get("pvpRace"), "friendly Descent has the free race rules")
        self.stage = "gold tournament"
        self.tournament_pair()


if __name__ == "__main__":
    raise SystemExit(main(GoRooms))
