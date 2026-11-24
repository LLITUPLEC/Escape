"""Read-only production verification for the private Escape admin."""

from getpass import getpass
from http.cookiejar import CookieJar
import json
from pathlib import Path
import secrets
import sqlite3
from urllib.error import HTTPError
from urllib.request import build_opener, HTTPCookieProcessor, Request


ORIGIN = "https://console.prokrust-play.ru"
HOST = ORIGIN + "/escape-admin/"
GAME = "https://prokrust-play.ru"


def main():
    browser = build_opener(HTTPCookieProcessor(CookieJar()))

    def call(url, data=None, origin=None, extra_headers=None):
        headers = {"Cache-Control": "no-cache", "User-Agent": "EscapeAdminReadOnlyQA"}
        if data is not None:
            headers["Content-Type"] = "application/json"
        if origin is not None:
            headers["Origin"] = origin
        headers.update(extra_headers or {})
        request = Request(url, data=json.dumps(data).encode() if data is not None else None, headers=headers)
        try:
            with browser.open(request, timeout=12) as response:
                return response.status, response.headers, response.read()
        except HTTPError as error:
            return error.code, error.headers, error.read()

    for page in ("", "aura/", "log/", "players/", "settings/"):
        status, headers, raw = call(HOST + page)
        assert status == 200 and raw and headers.get("X-Robots-Tag") == "noindex, nofollow", page
    assert call(HOST + "api/data", {"action": "players"}, ORIGIN)[0] == 401
    assert call(GAME + "/v2/rpc/duel_escape_admin")[0] == 404
    assert call(ORIGIN + "/v2/console/status")[0] == 404
    assert call(GAME + "/escape-telegram/update", {})[0] == 404
    bridge = json.loads(Path("/opt/escape/secrets/admin-bridge.json").read_text())
    update_id = secrets.randbits(60)
    denied = {"update_id": update_id, "message": {"from": {"id": 11111, "is_bot": False},
              "chat": {"id": 11111, "type": "private"}, "text": "/start"}}
    assert call(GAME + "/escape-telegram/update", denied, extra_headers={
        "X-Telegram-Bot-Api-Secret-Token": bridge["webhook_secret"],
    })[0] == 200
    with sqlite3.connect("file:/opt/escape/admin-audit/telegram-outbox.sqlite3?mode=ro", uri=True) as audit:
        assert audit.execute("SELECT id FROM bot_updates WHERE id = ?", (update_id,)).fetchone() is None
    assert call(HOST + "api/login", {"username": "smoke-denied", "password": "synthetic"}, ORIGIN)[0] == 401
    config = json.loads(Path("/opt/escape/secrets/server.yml").read_text())["console"]
    mfa = getpass("Escape admin one-time or recovery code: ").strip()
    status, headers, raw = call(HOST + "api/login", {"username": config["username"],
                                "password": config["password"], "mfa": mfa}, ORIGIN)
    assert status == 200, f"admin login status {status}"
    assert json.loads(raw).get("ok") is True and "HttpOnly" in headers.get("Set-Cookie", "")
    try:
        assert call(HOST + "api/session")[0] == 200
        assert call(HOST + "api/data", {"action": "players"}, "https://other.example")[0] == 403
        assert call(HOST + "api/aura")[0] in (200, 404)
        for action, parameter in (("logs", "entries"), ("players", "players"), ("catalog", "items"), ("settings_get", "sections")):
            status, _, raw = call(HOST + "api/data", {"action": action, "page": 1}, ORIGIN)
            assert status == 200, f"{action} status {status}"
            payload = json.loads(raw)
            assert payload.get("ok") is True and isinstance(payload.get(parameter) or [], list), action
            assert parameter in payload, action
            if action == "settings_get":
                fields = {field["key"] for section in payload["sections"] for field in section["fields"]}
                assert {"arena.ore.500.entry", "bots.ore.sf", "bots.ore.final", "boss.gold"} <= fields
                assert isinstance(payload["version"], str) and payload["version"]
                print(f"PASS read-only settings from private production RPC ({len(fields)} fields)")
        print("PASS all admin pages, private data access, wrong-origin rejection, Aura read and non-owner Telegram /start ignored")
    finally:
        call(HOST + "api/logout", {}, ORIGIN)
    assert call(HOST + "api/session")[0] == 401


if __name__ == "__main__":
    main()
