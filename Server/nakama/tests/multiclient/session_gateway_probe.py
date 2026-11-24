"""Exercise two independent player logins through a disposable Nginx/Nakama stack."""

import argparse
import base64
from contextlib import closing
from dataclasses import dataclass
from http.client import HTTPConnection
import json
from pathlib import Path
import secrets
import time
from urllib.parse import urlencode, urlsplit
from uuid import UUID, uuid4

from run import SocketClient, WebSocketUpgradeError


class ProbeFailure(RuntimeError):
    pass


@dataclass(frozen=True, repr=False)
class Session:
    uid: str
    access: str
    refresh: str

    @property
    def bearer(self):
        return "Bearer " + self.access

    @classmethod
    def from_response(cls, body):
        access, refresh = body["token"], body["refresh_token"]
        encoded = access.split(".")[1]
        claims = json.loads(base64.urlsafe_b64decode(encoded + "=" * (-len(encoded) % 4)))
        return cls(str(UUID(claims["uid"])), access, refresh)


class LocalEndpoint:
    def __init__(self, url, expected_port):
        parsed = urlsplit(url)
        if (parsed.scheme, parsed.netloc, parsed.path, parsed.query, parsed.fragment) != (
            "http", f"127.0.0.1:{expected_port}", "", "", ""
        ):
            raise ValueError(f"Expected the isolated endpoint http://127.0.0.1:{expected_port}")
        self.url = url
        self.port = expected_port

    def request(self, method, path, body=None, authorization=None):
        # Connect directly to the loopback listener. Ignore proxy environment
        # variables and do not follow redirects carrying account credentials.
        headers = {"Content-Type": "application/json"}
        if authorization:
            headers["Authorization"] = authorization
        wire = None if body is None else json.dumps(body).encode()
        with closing(HTTPConnection("127.0.0.1", self.port, timeout=10)) as connection:
            connection.request(method, path, body=wire, headers=headers)
            response = connection.getresponse()
            raw = response.read(2 * 1024 * 1024 + 1)
            if len(raw) > 2 * 1024 * 1024:
                raise ProbeFailure("Local endpoint response exceeded the test limit")
            try:
                data = json.loads(raw) if raw else {}
            except (UnicodeDecodeError, ValueError):
                data = {}
            return response.status, data, response.getheader("Server", "")


class Probe:
    def __init__(self, game, console, config):
        console_config = config["console"]
        databases = config["database"]["address"]
        if (console_config.get("username") != "test-admin" or not databases or
                any(address.rsplit("/", 1)[-1].split("?", 1)[0] != "escape_test" for address in databases)):
            raise ValueError("Use the disposable escape_test database and test-admin Console")
        self.game, self.console = game, console
        self.console_config = console_config
        self.server_key = "Basic " + base64.b64encode((config["socket"]["server_key"] + ":").encode()).decode()
        self.console_session = None
        self.accounts = set()
        self.sockets = []
        self.checks = []
        self.stage = "Readiness"

    def check(self, condition, description):
        self.checks.append({"passed": bool(condition), "check": description})
        print(("PASS " if condition else "FAIL ") + description, flush=True)
        if not condition:
            raise ProbeFailure(description)

    def assert_status(self, actual, expected, operation):
        self.check(actual == expected, f"{operation} returns HTTP {expected} (received {actual})")

    def player_request(self, session, method, path, body=None):
        status, response, _ = self.game.request(method, path, body, session.bearer)
        return status, response

    def guest(self, device):
        status, response, _ = self.game.request("POST", "/v2/account/authenticate/device?create=true",
                                                  {"id": device}, self.server_key)
        self.assert_status(status, 200, "Disposable device registration")
        session = Session.from_response(response)
        self.accounts.add(session.uid)
        return session

    def sign_in(self, email, password):
        status, response, _ = self.game.request("POST", "/v2/account/authenticate/email?create=false",
                                                  {"email": email, "password": password}, self.server_key)
        self.assert_status(status, 200, "Registered account password login")
        return Session.from_response(response)

    def refresh(self, session, expected):
        status, response, _ = self.game.request("POST", "/v2/account/session/refresh",
                                                  {"token": session.refresh}, self.server_key)
        self.assert_status(status, expected, "Current refresh" if expected == 200 else "Revoked refresh")
        if status == 200:
            return Session.from_response(response)

    def rpc(self, session, name, payload=None, expected=200):
        method = "GET" if payload is None else "POST"
        wire = None if payload is None else json.dumps(payload)
        status, response = self.player_request(session, method, f"/v2/rpc/{name}", wire)
        if status != expected:
            self.assert_status(status, expected, name)
        if status != 200:
            return {}
        return json.loads(response["payload"])

    def epoch(self, session):
        value = self.rpc(session, "duel_session_epoch_get")
        if not value.get("ok") or not isinstance(value.get("session_epoch"), int) or value["session_epoch"] <= 0:
            raise ProbeFailure("The game did not return a valid session epoch")
        return value["session_epoch"]

    def connect(self, session, epoch):
        ws = SocketClient(self.game.url, session.access)
        self.sockets.append(ws)
        response = ws.command("rpc", {"id": "duel_online_ping_and_count", "payload": "{}"})
        value = json.loads(response.get("rpc", {}).get("payload", "{}"))
        self.check(value.get("ok") is True and value.get("session_epoch") == epoch,
                   "Current socket upgrade and game heartbeat agree with the HTTP session epoch")
        return ws

    def denied_socket(self, previous):
        try:
            ws = SocketClient(self.game.url, previous.access)
        except WebSocketUpgradeError as error:
            self.assert_status(error.status, 401, "Revoked WebSocket upgrade")
            return
        ws.close()
        self.check(False, "Revoked WebSocket upgrade is refused before opening a socket")

    @staticmethod
    def invite_frame(message, invite_id):
        for notice in message.get("notifications", {}).get("notifications", []):
            if notice.get("code") != 10020 or notice.get("subject") != "friends_race_invite":
                continue
            content = json.loads(notice.get("content", "{}"))
            if content.get("invite_id") == invite_id:
                return notice, content
        return None

    def receive_invite(self, ws, invite_id, sender):
        message = ws.await_message(lambda frame: self.invite_frame(frame, invite_id) is not None, timeout=8)
        notice, content = self.invite_frame(message, invite_id)
        self.check(bool(notice.get("id")) and content.get("from_user_id") == sender.uid
                   and content.get("kind") == "duel", "Current socket receives the private invitation from the test friend")
        return notice["id"]

    def closed_without_invite(self, ws, invite_id):
        ws.deadline = time.monotonic() + 8
        self.check(not any(self.invite_frame(pending, invite_id) for pending in ws.pending),
                   "Retired socket has no buffered private invitation")
        while True:
            try:
                message = ws.read_json()
            except (ConnectionResetError, ConnectionAbortedError, BrokenPipeError):
                break
            except RuntimeError as error:
                if str(error) not in ("WebSocket closed before match completed", "WebSocket closed before game-over"):
                    raise
                break
            if self.invite_frame(message, invite_id):
                self.check(False, "Retired socket cannot receive a new private invitation")
        self.check(True, "Retired WebSocket closes without receiving the new private invitation")

    def invite(self, sender, sender_epoch, target):
        proposal = self.rpc(sender, "duel_friends_race_invite", {
            "target_user_id": target.uid, "kind": "duel", "session_epoch": sender_epoch,
        })
        if not proposal.get("ok") or not proposal.get("invite_id"):
            raise ProbeFailure("The disposable friend could not create a private invitation")
        return proposal["invite_id"]

    def respond(self, player, epoch, invite_id, accept):
        response = self.rpc(player, "duel_friends_race_respond", {
            "invite_id": invite_id, "accept": accept, "session_epoch": epoch,
        })
        if not response.get("ok"):
            raise ProbeFailure("The invited player could not answer the private invitation")
        return response

    def join_match(self, ws, match_id, epoch):
        result = ws.command("match_join", {"match_id": match_id, "metadata": {"session_epoch": str(epoch)}})
        if "match" not in result:
            raise ProbeFailure("The current socket cannot join its accepted friendly duel")

    def recover(self, player, epoch, match_id):
        result = self.rpc(player, "duel_match3_recover", {"match_id": match_id, "session_epoch": epoch})
        self.check(result.get("active") and result.get("friendly_match") and result.get("match_id") == match_id,
                   "The current session recovers the same active friendly duel")

    def verify_revoked(self, previous):
        status, _ = self.player_request(previous, "GET", "/v2/rpc/duel_session_epoch_get")
        self.assert_status(status, 401, "Revoked game RPC")
        status, _ = self.player_request(previous, "GET", "/v2/notification?limit=10")
        self.assert_status(status, 401, "Revoked native notification read")
        self.refresh(previous, 401)
        self.denied_socket(previous)

    def run(self):
        status, _, server = self.game.request("GET", "/healthcheck")
        self.check(status == 200 and server.split("/", 1)[0].lower() == "nginx",
                   "Test traffic enters a healthy real Nginx game listener")
        status, _, _ = self.game.request("GET", "/_escape_ws_authorize")
        self.assert_status(status, 404, "External access to the internal WebSocket authority route")
        status, login, _ = self.console.request("POST", "/v2/console/authenticate", {
            "username": self.console_config["username"], "password": self.console_config["password"],
        })
        self.assert_status(status, 200, "Disposable Console cleanup authentication")
        self.console_session = "Bearer " + login["token"]

        self.stage = "Guest registration and two independent email logins"
        seed = uuid4().hex
        owner_device = "gateway-study-" + seed
        guest = self.guest(owner_device)
        sender = self.guest("gateway-friend-" + seed)
        email, password = f"gateway-{seed}@example.test", secrets.token_urlsafe(24)
        status, _ = self.player_request(guest, "POST", "/v2/account/link/email", {
            "email": email, "password": password,
        })
        self.assert_status(status, 200, "Initial email link")
        a = self.sign_in(email, password)
        epoch_a, sender_epoch = self.epoch(a), self.epoch(sender)
        self.check(a.uid == guest.uid and a.uid != sender.uid, "Password sign-in keeps the registered player and their separate test friend")
        for player, peer in ((a, sender), (sender, a)):
            path = "/v2/friend?" + urlencode({"ids": peer.uid})
            status, _ = self.player_request(player, "POST", path, {})
            self.assert_status(status, 200, "Disposable mutual friendship request")

        self.stage = "Live friendly duel and current-token reconnect"
        socket_a, peer_socket = self.connect(a, epoch_a), self.connect(sender, sender_epoch)
        duel = self.invite(sender, sender_epoch, a)
        self.receive_invite(socket_a, duel, sender)
        match_id = self.respond(a, epoch_a, duel, True)["match_id"]
        self.join_match(socket_a, match_id, epoch_a)
        self.join_match(peer_socket, match_id, sender_epoch)
        first_board = socket_a.event(match_id, 10)
        self.check(first_board.get("friendlyMatch") and first_board.get("roundNumber") == 1,
                   "The real sockets receive the first authoritative board of the private duel")
        socket_a.close()
        self.recover(a, epoch_a, match_id)
        restored_a = self.refresh(a, 200)
        self.check(restored_a.uid == a.uid and self.epoch(restored_a) == epoch_a,
                   "Refresh preserves the genuine player and the existing session epoch")
        socket_a = self.connect(restored_a, epoch_a)
        self.join_match(socket_a, match_id, epoch_a)
        restored_board = socket_a.event(match_id, 10)
        self.check(restored_board.get("board") == first_board.get("board") and bool(restored_board.get("board")),
                   "An ordinary network reconnect restores the live board")

        self.stage = "Second client replaces the first and rejoins the live duel"
        b = self.sign_in(email, password)
        epoch_b = self.epoch(b)
        self.check(b.uid == a.uid and b.access != restored_a.access and epoch_b > epoch_a,
                   "Independent client B gets new credentials and supersedes client A on the same account")
        self.recover(b, epoch_b, match_id)
        socket_b = self.connect(b, epoch_b)
        self.join_match(socket_b, match_id, epoch_b)
        self.check(socket_b.event(match_id, 10).get("board") == first_board.get("board"),
                   "The second login can resume the same authoritative board")
        socket_b.match_data(match_id, 17)
        peer_socket.match_data(match_id, 17)
        started = False
        deadline = time.monotonic() + 4
        while not started and time.monotonic() < deadline:
            started = self.rpc(b, "duel_match3_recover", {"match_id": match_id, "session_epoch": epoch_b}).get("battle_started")
            if not started:
                time.sleep(.25)
        self.check(started, "The restored duel admits current match input")
        socket_b.match_data(match_id, 12)
        finished = peer_socket.event(match_id, 11)
        self.check(finished.get("friendlyMatch") and finished.get("winnerUserId") == sender.uid,
                   "The current client completes a genuine friendly match")

        self.stage = "Replacement closes the old socket and protects new private notifications"
        private_b = self.invite(sender, sender_epoch, b)
        notification_b = self.receive_invite(socket_b, private_b, sender)
        self.closed_without_invite(socket_a, private_b)
        self.verify_revoked(restored_a)
        for create, expected in (("false", 404), ("true", 401)):
            status, response, _ = self.game.request("POST", f"/v2/account/authenticate/device?create={create}",
                                                     {"id": owner_device}, self.server_key)
            self.check(status == expected and not response.get("token") and not response.get("refresh_token"),
                       f"Registered device sign-in (create={create}) requests password sign-in without issuing tokens")
        self.respond(b, epoch_b, private_b, False)

        self.stage = "Explicit logout revokes the current access, refresh and private socket"
        status, _ = self.player_request(b, "POST", "/v2/session/logout", {"token": b.access, "refresh_token": b.refresh})
        self.assert_status(status, 200, "Current session logout")
        self.verify_revoked(b)
        status, _ = self.player_request(b, "DELETE", "/v2/notification?" + urlencode({"ids": notification_b}))
        self.assert_status(status, 401, "Revoked native notification deletion")
        offline_invite = self.invite(sender, sender_epoch, b)
        self.closed_without_invite(socket_b, offline_invite)

        self.stage = "Fresh login after logout receives private notifications again"
        latest = self.sign_in(email, password)
        epoch_latest = self.epoch(latest)
        self.check(latest.uid == b.uid and epoch_latest > epoch_b, "Fresh sign-in after logout explicitly authorizes the same account again")
        socket_latest = self.connect(latest, epoch_latest)
        status, notices = self.player_request(latest, "GET", "/v2/notification?limit=20")
        self.assert_status(status, 200, "Current native notification read after signing back in")
        persisted = self.invite_frame({"notifications": notices}, offline_invite)
        self.check(persisted is not None, "A new login can read the invitation persisted while the player was signed out")
        self.respond(latest, epoch_latest, offline_invite, False)
        private_latest = self.invite(sender, sender_epoch, latest)
        self.receive_invite(socket_latest, private_latest, sender)
        self.respond(latest, epoch_latest, private_latest, False)

    def cleanup(self):
        errors = []
        for ws in reversed(self.sockets):
            ws.close()
        for uid in sorted(self.accounts):
            try:
                status, _, _ = self.console.request("DELETE", f"/v2/console/account/{uid}?record_deletion=false",
                                                      authorization=self.console_session)
                if status not in (200, 404):
                    errors.append(f"Disposable account cleanup received HTTP {status}")
            except (OSError, RuntimeError) as error:
                errors.append(f"Disposable account cleanup failed: {type(error).__name__}")
        if not errors and self.accounts:
            print("PASS disposable accounts removed", flush=True)
        return errors


def main(probe_type=Probe):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:28350")
    parser.add_argument("--console-url", default="http://127.0.0.1:28351")
    parser.add_argument("--config", type=Path, required=True, help="JSON-compatible server.yml of the disposable stack")
    parser.add_argument("--report", type=Path, help="Optional JSON result path under .cache/qa")
    args = parser.parse_args()
    try:
        game, console = LocalEndpoint(args.url, 28350), LocalEndpoint(args.console_url, 28351)
        probe = probe_type(game, console, json.loads(args.config.read_text(encoding="utf-8-sig")))
    except (OSError, KeyError, TypeError, ValueError) as error:
        parser.error(f"Invalid disposable endpoint/configuration: {type(error).__name__}")
    errors = []
    try:
        probe.run()
    except ProbeFailure as error:
        errors.append(f"{probe.stage}: {error}")
    except Exception as error:
        status = f" (HTTP {error.status})" if isinstance(error, WebSocketUpgradeError) else ""
        errors.append(f"{probe.stage}: {type(error).__name__}{status}")
    finally:
        errors.extend(probe.cleanup())
    for error in errors:
        print("ERROR " + error, flush=True)
    if args.report:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps({"passed": not errors, "checks": probe.checks, "errors": errors},
                                          ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return 1 if errors else 0


if __name__ == "__main__":
    raise SystemExit(main())
