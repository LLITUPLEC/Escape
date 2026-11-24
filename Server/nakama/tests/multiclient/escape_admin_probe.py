"""Exercise Escape admin against the disposable local backend."""
import argparse
import base64
import json
from pathlib import Path
from types import SimpleNamespace
from urllib.parse import urlencode
import uuid

if Path(__file__).with_name("multiclient_review.py").is_file():
    from multiclient_review import Suite, http
else:
    from run import Suite, http

CHECKS = []


def verify(condition, description):
    CHECKS.append({"passed": bool(condition), "check": description})
    if not condition:
        raise AssertionError(description)
    print("PASS " + description, flush=True)


def verify_settings(suite, admin, race_player):
    def fields(response):
        return {field["key"]: field for section in response["sections"] for field in section["fields"]}

    original = admin("settings_get")
    specs = fields(original)
    verify(original["ok"] and len(specs) > 150 and "combat.cross_ability_cost" in specs,
        "expanded admin settings registry exposes bot, combat and economy controls")
    switches = ["bots.enabled", "bots.arena.ore.enabled", "bots.arena.gold.enabled",
        "bots.arena.smith.enabled", "bots.race.enabled", "bots.fake_online.enabled"]
    saved = admin("settings_save", version=original["version"], changes={key: False for key in switches})
    verify(saved["ok"] and all(fields(saved)[key]["value"] is False for key in switches),
        "private save and readback preserve every boolean false value")
    verify(admin("settings_save", version=original["version"], changes={"bots.enabled": True}).get("err") == "settings_conflict",
        "stale admin CAS cannot overwrite newer settings")
    verify(admin("settings_save", version=saved["version"], changes={"bots.enabled": "false"}).get("err") == "bad_settings",
        "typed boolean validation rejects a string false without changing settings")
    verify(admin("settings_save", version=saved["version"], changes={"combat.cross_ability_cost": -1}).get("err") == "bad_settings",
        "out-of-range combat settings are rejected")
    readonly = next(key for key, spec in specs.items() if spec.get("readonly"))
    verify(admin("settings_save", version=saved["version"], changes={readonly: "changed"}).get("err") == "bad_settings",
        "structural read-only setting cannot be changed through the admin RPC")
    unchanged = admin("settings_get")
    verify(unchanged["version"] == saved["version"], "invalid admin changes leave the protected settings version unchanged")

    suite.seed_money(race_player, matter=50)
    info = suite.rpc(race_player, "duel_match3_race_info")
    verify(info["ok"] and info["bot_available"] is False and info["bot_wait_seconds"] > 0,
        "actual Race info advertises disabled fallback and a versioned positive wait time")
    online = suite.rpc(race_player, "duel_online_ping_and_count")
    verify(online["ok"] and online["fake_pad"] == 0 and online["count"] == online["real_count"],
        "disabled optional bots remove synthetic online counts through the live RPC")
    entered = suite.rpc(race_player, "duel_match3_race_enter")
    verify(entered["ok"] and entered["matter"] < 50,
        "human Race admission remains available while optional bots are disabled")
    pending = suite.rpc(race_player, "duel_match3_recover")
    request_id = pending["request_id"]
    denied = suite.rpc(race_player, "duel_match3_race_create", {"request_id": request_id, "keep_entry_for_human": True})
    after = suite.rpc(race_player, "duel_match3_recover")
    verify(not denied["ok"] and denied["bots_disabled"] and not denied["entry_refunded"]
        and after["pending_admission"] and after["request_id"] == request_id,
        "new client retains the exact paid receipt and can continue searching for a human")
    denied_old = suite.rpc(race_player, "duel_match3_race_create", {"request_id": request_id})
    resources = suite.rpc(race_player, "duel_player_resources_get")
    verify(not denied_old["ok"] and denied_old["bots_disabled"] and denied_old["entry_refunded"] and resources["matter"] == 50,
        "earlier client receives a readable denial and an exact canonical fee refund")

    edited = admin("settings_save", version=unchanged["version"], changes={
        **{key: True for key in switches}, "bots.race.wait_seconds": 35,
        "combat.cross_ability_cost": 0, "combat.cross_ability_cooldown": 4,
        "combat.turn_seconds": 45, "combat.gem_mana_red": 6})
    verify(edited["ok"], "nondefault combat rules and optional bots save through the actual private RPC")
    bot_player = suite.player()
    suite.seed_money(bot_player, matter=50)
    info = suite.rpc(bot_player, "duel_match3_race_info")
    verify(info["bot_available"] and info["bot_wait_seconds"] == 35,
        "re-enabled Race fallback and configured wait are published by the real server")
    verify(suite.rpc(bot_player, "duel_match3_race_enter")["ok"], "enabled Race creates a paid admission")
    pending = suite.rpc(bot_player, "duel_match3_recover")
    created = suite.rpc(bot_player, "duel_match3_race_create", {"request_id": pending["request_id"]})
    verify(created["ok"] and bool(created.get("match_id")), "enabled optional fallback creates a real authoritative bot match")
    cancelled = suite.rpc(bot_player, "duel_match3_cancel", {"match_id": created["match_id"]})
    verify(cancelled["ok"] and cancelled["terminal"] and suite.rpc(bot_player, "duel_player_resources_get")["matter"] == 50,
        "real unstarted bot match cancellation refunds its fee once")

    left, right = suite.player(), suite.player()
    mid = None
    try:
        mid, wa, wb, initial = suite.pair(left, right)
        rules = initial["combatRules"]
        verify(rules["CROSS_ABILITY_COST"] == 0 and rules["CROSS_ABILITY_COOLDOWN"] == 4
            and rules["GEM_MANA"][0] == 6 and initial["turnDurationSeconds"] == 45,
            "actual WSS BoardSync publishes nondefault combat settings for a new human match")
        current = admin("settings_get")
        verify(admin("settings_save", version=current["version"], changes={
            "combat.cross_ability_cost": 23, "combat.cross_ability_cooldown": 7, "combat.turn_seconds": 60})["ok"],
            "admin changes combat settings while an admitted human match exists")
        suite.begin_played_match(mid, [(left, wa), (right, wb)])
        actor = left if initial["activeUserId"] == left["uid"] else right
        actor_ws = wa if actor is left else wb
        actor_ws.match_data(mid, 13, {"actionType": 2, "cx": 2, "cy": 2})
        action = actor_ws.accepted_action(mid, actor["uid"], 2)
        prefix = "a" if actor["uid"] == min(left["uid"], right["uid"]) else "b"
        verify(action["actionType"] == 2 and action[prefix + "CrossCd"] == 4
            and action["combatRules"]["CROSS_ABILITY_COST"] == 0 and action["turnDurationSeconds"] == 45,
            "existing match accepts its original free ability and keeps its captured cooldown and clock after an admin save")
    finally:
        if mid:
            suite.forfeit_with_lost_ack_retry(left, mid)
    second_mid = None
    try:
        second_mid, _, _, newer = suite.pair(left, right)
        verify(newer["combatRules"]["CROSS_ABILITY_COST"] == 23 and newer["combatRules"]["CROSS_ABILITY_COOLDOWN"] == 7
            and newer["turnDurationSeconds"] == 60,
            "the next actual human match receives the newer saved combat settings")
    finally:
        if second_mid:
            suite.rpc(left, "duel_match3_cancel", {"match_id": second_mid})


def verify_empty_queue_deletion(suite, admin):
    suite.isolated_only("Account erasure with empty Lua queue fixtures")
    departing, survivor = suite.player(), suite.player()
    tier = {"arena_kind": "gold", "bet_tier": "600"}
    for player in (departing, survivor):
        suite.seed_tournament_access(player, gold=5000)
        verify(suite.rpc(player, "duel_arena_queue_join", tier)["ok"],
            "disposable account enters the real tournament queue before erasure")
    path = "/storage/arena_queue/state/00000000-0000-0000-0000-000000000000"
    code, row = suite.console("GET", path)
    verify(code == 200, "real queued accounts have a durable shared registry")
    state = json.loads(row["value"])
    state["queues"]["erasure-empty-array"] = {"entries": []}
    state["queues"]["erasure-empty-lua-table"] = {"entries": {}}
    code, _ = suite.console("PUT", path, {"value": json.dumps(state), "version": row["version"],
        "permission_read": 0, "permission_write": 0})
    verify(code == 200, "isolated CAS adds both legal empty Lua sequence encodings")
    verify(admin("delete", user_id=departing["uid"])["ok"],
        "native account erasure succeeds with both [] and Lua{} empty queues")
    code, updated = suite.console("GET", path)
    after = json.loads(updated["value"])
    entries = [entry for queue in after["queues"].values() for entry in queue.get("entries", [])]
    verify(code == 200 and updated["version"] != row["version"]
        and departing["uid"] not in after["users"] and survivor["uid"] in after["users"]
        and any(entry.get("uid") == survivor["uid"] for entry in entries)
        and not any(entry.get("uid") == departing["uid"] for entry in entries)
        and after["queues"]["erasure-empty-array"]["entries"] == []
        and after["queues"]["erasure-empty-lua-table"]["entries"] == [],
        "erasure updates shared CAS, removes only its owner and preserves the other queued human")
    verify(admin("delete", user_id=survivor["uid"])["ok"],
        "the remaining queued account also erases through the installed trigger")


def run(config_path):
    url = "http://127.0.0.1:28350"
    console_url = "http://127.0.0.1:28351"
    args = SimpleNamespace(config=config_path, url=url, console_url=console_url)
    suite = Suite(args)
    config = suite.config
    assert config["database"]["address"][0].startswith("escape_test:")
    assert config["console"]["username"] == "test-admin"
    admin_url = "http://127.0.0.1:28353" if config["socket"].get("port") == 28353 else url
    path = "/v2/rpc/duel_escape_admin"
    admin_path = path + "?" + urlencode({"http_key": config["runtime"]["http_key"], "unwrap": ""})

    def admin(action, **body):
        code, result = http(admin_url, "POST", admin_path, {"action": action, **body})
        if code != 200:
            raise AssertionError(f"Admin {action} failed with HTTP {code}")
        return result

    def entry(ws, entry_id):
        response = ws.command("rpc", {"id": "duel_online_ping_and_count", "payload": json.dumps({"entry_id": entry_id})})
        if "rpc" not in response:
            raise AssertionError("WebSocket game entry did not receive an RPC response")
        return json.loads(response["rpc"]["payload"])

    initial = admin("logs")
    verify(initial["ok"] and initial["new_accounts_total"] == initial["game_entries_day"] == 0, "migration and empty admin stats")
    guest = suite.player()
    email = "admin-probe-" + uuid.uuid4().hex + "@example.test"
    password = "probe-" + uuid.uuid4().hex
    code, login = http(url, "POST", "/v2/account/authenticate/email?create=true&username=ProbeNickname",
        {"email": email, "password": password}, suite.basic)
    verify(code == 200 and bool(login.get("token")), "disposable email account created")
    token = login["token"]
    claims = json.loads(base64.urlsafe_b64decode(token.split(".")[1] + "=="))
    account = {"token": token, "uid": claims["uid"], "epoch": 1}
    account["epoch"] = suite.rpc(account, "duel_session_epoch_get")["session_epoch"]
    jwt = "Bearer " + token
    unauthorized, _ = http(admin_url, "POST", path + "?unwrap", {"action": "players"}, jwt)
    anonymous, _ = http(admin_url, "POST", path + "?unwrap", {"action": "players"})
    verify(unauthorized == anonymous == 401, "private RPC rejects game-token and anonymous callers")
    if admin_url != url:
        gateway_status, _ = http(url, "POST", path + "?unwrap", {"action": "players"}, jwt)
        verify(gateway_status == 404, "game gateway does not route the private admin RPC")

    player_ws, guest_ws = suite.connect(account), suite.connect(guest)
    try:
        first, second = str(uuid.uuid4()), str(uuid.uuid4())
        verify(entry(player_ws, first)["entry_id"] == first and entry(guest_ws, second)["entry_id"] == second,
            "game WebSocket records email and guest entries")
        verify(entry(player_ws, first)["entry_id"] == first and "entry_id" not in entry(player_ws, str(uuid.uuid4())),
            "heartbeat repetition is idempotent and socket cannot add another entry")
        log = admin("logs", date=initial["date"])
        verify(log["new_accounts_day"] == log["new_accounts_total"] == 1 and log["game_entries_day"] == 2 and log["total_entries"] == 1
            and log["entries"][0]["email"] == email and log["entries"][0]["nickname"] == "ProbeNickname",
            "registered accounts exclude guests and the entry counter includes both")
        online = admin("players", status="online", query="probenick")
        verify(online["total"] == 1 and online["players"][0]["id"] == account["uid"] and online["players"][0]["online"],
            "filter online players by nickname")

        catalog = admin("catalog")
        verify(catalog["ok"] and any(item["id"] == "global_boss_teleport" for item in catalog["items"]), "server item catalog")
        grant = {"user_id": account["uid"], "request_id": str(uuid.uuid4()), "attachments": [
            {"type": "resource", "id": "gold", "amount": 7},
            {"type": "item", "id": "global_boss_teleport", "amount": 1},
        ]}
        verify(admin("grant", **grant)["ok"] and admin("grant", **grant)["ok"], "durable prize delivery and replay")
        conflicting = {**grant, "attachments": [{"type": "resource", "id": "ore", "amount": 1}]}
        verify(admin("grant", **conflicting).get("err") == "request_id_reused", "changed retry cannot replace prize")
        inbox = suite.rpc(account, "duel_mail_get")
        messages = [message for message in inbox["messages"] if message["kind"] == "admin_prize"]
        verify(len(messages) == 1 and len(messages[0]["attachments"]) == 2, "exactly one in-game prize letter")
        claim = suite.rpc(account, "duel_mail_claim", {"message_id": messages[0]["id"]})
        verify(claim["ok"] and claim["resources"]["gold"] == 7
            and claim["delivered_items"][0]["def_id"] == "global_boss_teleport", "existing inbox claim grants resources and item")

        verify(admin("ban", user_id=account["uid"])["ok"], "ban succeeds through native Nakama")
        banned = admin("players", status="offline", query=email)
        verify(banned["total"] == 1 and banned["players"][0]["banned"] and not banned["players"][0]["online"],
            "ban marks the account offline")
        code, _ = http(url, "GET", "/v2/account", auth=jwt)
        verify(code == 401, "ban revokes the old session")
        code, response = http(url, "POST", "/v2/account/authenticate/email?create=false",
            {"email": email, "password": password}, suite.basic)
        verify(code in (401, 403) and not response.get("token"), "ban rejects a new email login")
        verify(admin("delete", user_id=account["uid"])["ok"] and admin("players", query=email)["total"] == 0,
            "admin deletion removes the account")
        log = admin("logs", date=initial["date"])
        verify(log["total_entries"] == log["new_accounts_total"] == 0
            and log["new_accounts_day"] == 1 and log["game_entries_day"] == 2,
            "account deletion updates the current count and preserves anonymous daily totals")
        unlinked = suite.player()
        linked_email = "admin-link-" + uuid.uuid4().hex + "@example.test"
        code, _ = http(url, "POST", "/v2/account/link/email", {"email": linked_email, "password": password},
            "Bearer " + unlinked["token"])
        verify(code == 200, "existing device profile links an email")
        linked = admin("logs", date=initial["date"])
        verify(linked["new_accounts_total"] == 1 and linked["new_accounts_day"] == 2 and linked["game_entries_day"] == 2,
            "linking the guest increments registrations without creating another game entry")
        verify_settings(suite, admin, guest)
        verify_empty_queue_deletion(suite, admin)
    finally:
        player_ws.close()
        guest_ws.close()
        suite.cleanup()
        CHECKS.extend(suite.checks)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", required=True, type=Path)
    parser.add_argument("--report", type=Path)
    args = parser.parse_args()
    errors = []
    try:
        run(args.config)
    except Exception as error:
        errors.append(type(error).__name__ + ": " + str(error))
    passed = not errors and all(check["passed"] for check in CHECKS)
    if args.report:
        args.report.write_text(json.dumps({"passed": passed, "checks": CHECKS, "errors": errors,
            "scope": "Disposable local Nakama only"}, ensure_ascii=False, indent=2), encoding="utf-8")
    if not passed:
        raise SystemExit("Isolated admin validation failed: " + "; ".join(errors))
