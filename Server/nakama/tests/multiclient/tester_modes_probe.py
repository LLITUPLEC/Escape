"""Verify per-recipient tester assistance on a disposable loopback backend."""

import argparse
import base64
import json
from pathlib import Path
from types import SimpleNamespace
import uuid

from run import Suite, WebSocketUpgradeError, http


REGISTRY = "/storage/duel_match3_cheat_whitelist/verified_v2/00000000-0000-0000-0000-000000000000"


def read_registry(suite):
    status, row = suite.console("GET", REGISTRY)
    if status == 404:
        return None, None
    if status != 200 or not row.get("version") or row.get("permission_read", 0) != 0 or row.get("permission_write", 0) != 0:
        raise RuntimeError("Expected an absent or protected disposable tester registry")
    return json.loads(row["value"]), row["version"]


def write_registry(suite, value, version):
    status, _ = suite.console("PUT", REGISTRY, {
        "value": json.dumps(value), "version": version or "*", "permission_read": 0, "permission_write": 0,
    })
    if status != 200:
        raise RuntimeError("Disposable tester registry write failed with HTTP " + str(status))


def replace_registry(suite, expected, updated):
    current, version = read_registry(suite)
    if current != expected:
        raise RuntimeError("Tester registry changed during the probe")
    write_registry(suite, updated, version)


def cleanup_registry(suite, saved, fixtures):
    current, version = read_registry(suite)
    if current == saved:
        return
    if current not in fixtures:
        raise RuntimeError("Tester registry changed during the probe")
    if saved is None:
        status, _ = suite.console("DELETE", REGISTRY)
        if status != 200:
            raise RuntimeError("Disposable tester registry removal failed with HTTP " + str(status))
    else:
        write_registry(suite, saved, version)
    suite.check(read_registry(suite)[0] == saved, "disposable registry returned to its original content")


def email_sign_in(suite, player, address, password):
    status, session = http(suite.args.url, "POST", "/v2/account/authenticate/email?create=false",
                           {"email": address, "password": password}, suite.basic)
    if status != 200 or not session.get("token"):
        raise RuntimeError("Synthetic email sign-in failed with HTTP " + str(status))
    token = session["token"]
    identity = json.loads(base64.urlsafe_b64decode(token.split(".")[1] + "=="))
    if identity.get("uid") != player["uid"]:
        raise RuntimeError("Synthetic email sign-in returned a different account")
    player["token"] = token
    epoch = suite.rpc(player, "duel_session_epoch_get").get("session_epoch")
    if type(epoch) is not int or epoch <= player["epoch"]:
        raise RuntimeError("Synthetic email sign-in did not establish a new active session")
    player["epoch"] = epoch


def link_email(suite, player, label):
    address = label + "-" + suite.run_id + "@example.test"
    password = uuid.uuid4().hex
    status, _ = http(suite.args.url, "POST", "/v2/account/link/email",
                     {"email": address, "password": password}, "Bearer " + player["token"])
    if status != 200:
        raise RuntimeError("Synthetic email linking failed with HTTP " + str(status))
    email_sign_in(suite, player, address, password)
    return address, password


def has_public_board(board):
    return bool(board.get("board")) and not board.get("cheatRows") and not board.get("canUseTestBoost")


def revoked_probe(suite, mid, tester_ws):
    tester_ws.match_data(mid, 13, {"actionType": "test_boost"})
    rejected = tester_ws.event(mid, 14)
    suite.check(rejected.get("reason") == "test_boost_forbidden", "revoked tester cannot boost in the same Classic match")
    # The rejection follows any private frames queued before revocation on this socket.
    tester_ws.pending[:] = [m for m in tester_ws.pending if not (
        m.get("match_data", {}).get("match_id") == mid and str(m["match_data"].get("op_code")) == "10")]
    tester_ws.match_data(mid, 16)
    suite.check(has_public_board(tester_ws.event(mid, 10)), "revoked tester receives only public rows on a fresh snapshot")


def boost_probe(suite, mid, tester, tester_ws, tester_board, mode, peer_ws=None, peer_board=None):
    uid = tester["uid"]
    recovery = suite.rpc(tester, "duel_match3_recover", {"match_id": mid})
    if recovery.get("a_user_id") == uid:
        side, other = "a", "b"
    elif recovery.get("b_user_id") == uid:
        side, other = "b", "a"
    else:
        raise RuntimeError("Active match did not return the tester seat")
    damage, crit = side + "BaseDamage", side + "BaseCrit"
    suite.check(tester_board.get("canUseTestBoost") is True and len(tester_board.get("cheatRows") or []) == 12,
                mode + ": registered synthetic tester receives preview and boost availability")
    if peer_ws is not None:
        suite.check(tester_board["board"] == peer_board["board"] and not peer_board.get("cheatRows")
                    and not peer_board.get("canUseTestBoost"), mode + ": opponent starts with only the public board")

    tester_ws.match_data(mid, 13, {"actionType": "test_boost"})
    boost = tester_ws.event(mid, 19)
    suite.check(boost.get("userId") == uid and boost.get("baseDamage") == tester_board[damage] + 100
                and abs(boost.get("baseCrit", -1) - tester_board[crit] - .20) < 1e-6,
                mode + ": ordinary boost command changes only the registered actor by the server amounts")
    if peer_ws is not None:
        published = peer_ws.event(mid, 19)
        suite.check(published == boost and set(published) == {"userId", "baseDamage", "baseCrit"},
                    mode + ": peer receives the public stat change without privilege fields")
        peer_ws.match_data(mid, 16)
        restored = peer_ws.event(mid, 10)
        suite.check(restored.get(damage) == boost.get("baseDamage") and abs(restored.get(crit, -1) - boost.get("baseCrit", 0)) < 1e-6
                    and restored.get(other + "BaseDamage") == peer_board.get(other + "BaseDamage")
                    and restored.get(other + "BaseCrit") == peer_board.get(other + "BaseCrit")
                    and not restored.get("cheatRows") and not restored.get("canUseTestBoost"),
                    mode + ": peer snapshot preserves own stats and shows the public boosted values without preview or role")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", type=Path, required=True)
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    suite = Suite(SimpleNamespace(config=args.config, url="http://127.0.0.1:28350", console_url="http://127.0.0.1:28351"))
    saved, fixtures = None, []
    try:
        saved, version = read_registry(suite)
        if saved is not None and (not isinstance(saved, dict) or set(saved) != {"schema", "accounts"}
                                  or saved["schema"] != 2 or saved["accounts"] not in ([], {})):
            raise RuntimeError("Refusing to replace a non-empty disposable tester registry")

        tester, peer = suite.player(), suite.player()
        address, _ = link_email(suite, tester, "tester-modes")
        peer_address, peer_password = link_email(suite, peer, "tester-peer")
        temporary = {"schema": 2, "accounts": [{"email": address, "user_id": tester["uid"]}]}
        swapped = {"schema": 2, "accounts": [{"email": peer_address, "user_id": peer["uid"]}]}
        fixtures = [temporary, swapped]
        write_registry(suite, temporary, version)
        suite.check(read_registry(suite)[0] == temporary, "registered only the synthetic tester in protected disposable storage")

        mid, tester_ws, peer_ws, initial = suite.pair(tester, peer, "classic")
        started = suite.begin_played_match(mid, [(tester, tester_ws), (peer, peer_ws)])
        peer_board = started.get(peer["uid"])
        if peer_board is None:
            peer_ws.match_data(mid, 16)
            peer_board = peer_ws.event(mid, 10)
        boost_probe(suite, mid, tester, tester_ws, started.get(tester["uid"], initial), "public Classic", peer_ws, peer_board)
        replace_registry(suite, temporary, swapped)
        revoked_probe(suite, mid, tester_ws)

        peer_ws.close()
        email_sign_in(suite, peer, peer_address, peer_password)
        recovered = suite.rpc(peer, "duel_match3_recover", {"match_id": mid})
        if not recovered.get("active") or recovered.get("match_id") != mid:
            raise RuntimeError("Authenticated peer failed to recover the same Classic match")
        peer_ws = suite.connect(peer)
        joined = peer_ws.command("match_join", {"match_id": mid, "metadata": {"session_epoch": str(peer["epoch"])}})
        if "match" not in joined:
            raise RuntimeError("Authenticated peer could not rejoin the live Classic match")
        private = peer_ws.event(mid, 10)
        suite.check(private.get("canUseTestBoost") is True and len(private.get("cheatRows") or []) == 12,
                    "the newly registered peer sees the twelve tiles of both hidden rows after authenticated reconnect")
        revoked_probe(suite, mid, tester_ws)
        tester_ws.match_data(mid, 12)
        peer_ws.event(mid, 11)
        tester_ws.close()
        peer_ws.close()

        replace_registry(suite, swapped, temporary)
        suite.seed_money(tester, energy=100)
        entry = suite.rpc(tester, "duel_match3_pve_create", {
            "bot_id": "mine_1", "floor": 1, "difficulty": "easy", "request_id": "tester-modes-" + suite.run_id,
        })
        if not entry.get("ok") or not entry.get("match_id"):
            raise RuntimeError("Normal mine admission failed in the disposable probe")
        mid = entry["match_id"]
        tester_ws = suite.connect(tester)
        if "match" not in tester_ws.command("match_join", {"match_id": mid, "metadata": {
                "session_epoch": str(tester["epoch"]),
        }}):
            raise RuntimeError("Normal mine join failed in the disposable probe")
        initial = tester_ws.event(mid, 10)
        started = suite.begin_played_match(mid, [(tester, tester_ws)])
        boost_probe(suite, mid, tester, tester_ws, started.get(tester["uid"], initial), "normal mine")
        tester_ws.match_data(mid, 12)
        tester_ws.event(mid, 11)
    except WebSocketUpgradeError as error:
        suite.check(False, "Authenticated WebSocket upgrade rejected with HTTP " + str(error.status))
    except Exception as error:
        suite.check(False, str(error) if type(error) is RuntimeError else type(error).__name__)
    finally:
        if fixtures:
            try:
                cleanup_registry(suite, saved, fixtures)
            except Exception:
                suite.check(False, "disposable registry cleanup completed")
        suite.cleanup()
    if args.report:
        args.report.write_text(json.dumps({"passed": not suite.failures, "checks": suite.checks}, indent=2), encoding="utf-8")
    return 1 if suite.failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
