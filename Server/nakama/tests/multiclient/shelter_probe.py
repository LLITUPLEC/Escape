"""Compare the real Shelter RPCs and presence on an otherwise empty loopback fixture."""
import json
import time
from uuid import uuid4

from session_gateway_probe import Probe, main


class ShelterProbe(Probe):
    def run(self):
        status, _, server = self.game.request("GET", "/healthcheck")
        self.check(status == 200 and server.split("/", 1)[0].lower() == "nginx",
                   "Requests use the isolated Nginx game listener")
        status, login, _ = self.console.request("POST", "/v2/console/authenticate", {
            "username": self.console_config["username"], "password": self.console_config["password"],
        })
        self.assert_status(status, 200, "Disposable Console cleanup login")
        self.console_session = "Bearer " + login["token"]
        self.stage = "Two independent sessions and shared presence"
        a = self.guest("shelter-a-" + uuid4().hex)
        device_b = "shelter-b-" + uuid4().hex
        b = self.guest(device_b)
        ea, eb = self.epoch(a), self.epoch(b)

        def ids(expected):
            listing = self.rpc(a, "duel_online_list", {})
            return (listing.get("ok") and listing.get("real_total") == len(expected)
                    and set(listing.get("online_ids") or []) == expected)

        def heartbeat(ws, rpc_name="duel_online_ping_and_count"):
            reply = ws.command("rpc", {"id": rpc_name, "payload": "{}"})
            return json.loads(reply.get("rpc", {}).get("payload", "{}"))

        self.check(ids(set()), "Fresh fixture starts with no real players online")
        sa, sb = self.connect(a, ea), self.connect(b, eb)
        self.check(ids({a.uid, b.uid}), "Two independent sockets appear exactly once each")
        time.sleep(1.2)  # displayed counts have a one-second cache
        ca, cb = heartbeat(sa), heartbeat(sb)
        self.check(ca.get("real_count") == cb.get("real_count") == 2
                   and ca["count"] == 2 + ca["fake_pad"], "Both socket counts include the two real profiles")
        self.check(self.rpc(a, "duel_online_ping_and_count", {})["real_count"] == 2 and ids({a.uid, b.uid}),
                   "Repeated HTTP and socket heartbeats of the same profile do not increase population")
        self.check(self.rpc(b, "duel_online_leave", {}).get("ok") and ids({a.uid}),
                   "An explicit leave removes only its caller")
        compact_rpc = "duel_connection_heartbeat"
        compact = heartbeat(sb, compact_rpc)
        self.check(compact.get("ok") and compact.get("session_epoch") == eb
                   and "count" not in compact
                   and ids({a.uid, b.uid}), "Compact heartbeat authorizes its socket and updates Friends presence")
        self.check(self.rpc(b, "duel_online_leave", {}).get("ok") and ids({a.uid}),
                   "New and legacy presence clear together on leave")
        time.sleep(1.2)
        self.check(heartbeat(sa).get("real_count") == 1, "Guard count observes the other player's leave")
        self.stage = "Canonical profile data before and after gameplay mutations"

        def compare_snapshot():
            profile = self.rpc(a, "duel_character_get", {})
            resources = self.rpc(a, "duel_player_resources_get", {})
            nickname = self.rpc(a, "duel_nickname_status_get", {})
            stats = self.rpc(a, "duel_match3_stats_get", {})
            aura = self.rpc(a, "duel_match3_server_aura_get", {})
            data = self.rpc(a, "duel_shelter_get", {"user_id": b.uid})
            self.check(all(x.get("ok") for x in (profile, resources, nickname, stats, aura, data)),
                       "Canonical and compact profile reads all succeeded")
            self.check(data["resources"] == resources and data["username"] == nickname["username"]
                       and all(data[k] == stats[k] for k in ("played", "wins", "losses"))
                       and all(data[k] == profile["progression"][k] for k in ("level", "xp"))
                       and data["aura"] == aura, "Shelter matches the owner's authoritative fields and full wallet")
            ready = [end for item, end in zip(profile["workshop_output_def_ids"], profile["workshop_ends_at"]) if item]
            self.check(ready == (data.get("workshop_ready_at") or []), "Workshop deadlines match the full character")
            return data

        before = compare_snapshot()
        requested = "Shelter" + uuid4().hex[:9]
        changed = self.rpc(a, "duel_nickname_change", {
            "session_epoch": ea, "username": requested, "expected_nickname_changes": 0, "expected_gold_cost": 0,
        })
        self.check(changed.get("ok") and changed.get("username") == requested, "Normal free first rename succeeds")
        spend = self.rpc(a, "duel_player_resources_spend", {
            "session_epoch": ea, "resource": "energy", "amount": 7, "reason": "shelter_smoke",
        })
        self.check(spend.get("ok") and spend.get("spent") == 7, "Ordinary energy spend succeeds")
        after = compare_snapshot()
        self.check(after["username"] == requested and before["username"] != requested
                   and after["resources"]["energy"] == before["resources"]["energy"] - 7,
                   "Fresh snapshot shows the renamed player and the seven-energy debit")
        self.stage = "Presence timeout"
        self.check(heartbeat(sa).get("real_count") == 1, "Only the remaining socket renews its presence")
        time.sleep(10)
        self.check(ids({a.uid}), "Silent socket stays online during the presence grace period")
        time.sleep(11)
        self.check(ids(set()), "After 20 seconds without gameplay heartbeats the real online set is empty")

        self.stage = "A second login supersedes the first compact heartbeat socket"
        replacement = self.guest(device_b)
        new_epoch = self.epoch(replacement)
        self.check(replacement.uid == b.uid and replacement.access != b.access and new_epoch > eb,
                   "A new login keeps the profile and rotates its session")
        # A replaced socket may have been closed already, or the RPC may reach
        # the server before the close frame. Both outcomes must deny the old handle.
        try:
            old = sb.command("rpc", {"id": compact_rpc, "payload": "{}"})
        except (BrokenPipeError, ConnectionAbortedError, ConnectionResetError):
            old_denied = True
        except RuntimeError as error:
            if str(error) not in ("WebSocket closed before match completed", "WebSocket closed before game-over"):
                raise
            old_denied = True
        else:
            old_denied = ("rpc" not in old and
                          "session_reauthentication_required" in str(old.get("error", {}).get("message", "")))
        self.check(old_denied, "Replaced socket cannot complete a compact heartbeat")
        self.denied_socket(b)
        new = heartbeat(self.connect(replacement, new_epoch), compact_rpc)
        self.check(new.get("ok") and new.get("session_epoch") == new_epoch
                   and ids({b.uid}), "Replacement socket renews only this profile with its new epoch")


if __name__ == "__main__":
    raise SystemExit(main(ShelterProbe))
