"""Bind the verified Escape bot to the private-owner webhook and menu."""

import argparse
from contextlib import closing
import http.client
import json
from pathlib import Path
import sys
from urllib.parse import urlsplit


CONFIG = Path("/opt/escape/secrets/admin-bridge.json")
HOOK = "https://prokrust-play.ru/escape-telegram/update"
OWNER = 668127354


def api(token, method, data=None):
    with closing(http.client.HTTPSConnection("api.telegram.org", timeout=12)) as connection:
        connection.request("POST", f"/bot{token}/{method}", json.dumps(data or {}).encode(),
                           {"Content-Type": "application/json"})
        response = connection.getresponse()
        body = json.loads(response.read(256 * 1024))
    if response.status != 200 or body.get("ok") is not True:
        raise RuntimeError(f"{method}: Telegram status {response.status}")
    return body["result"]


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--apply", action="store_true")
    args = cli.parse_args()
    config = json.loads(CONFIG.read_text())
    token = config["telegram_token"]
    if api(token, "getMe")["username"].lower() != "prokrust_game_bot":
        raise RuntimeError("Configured credential is not @Prokrust_game_bot")
    existing = api(token, "getWebhookInfo")
    if existing["url"] not in ("", HOOK):
        raise RuntimeError("Bot has an unexpected existing webhook; leaving it intact")
    owner_menu = api(token, "getChatMenuButton", {"chat_id": OWNER})
    print("Webhook:", "configured" if existing["url"] else "unset")
    print("Owner menu domain:", urlsplit(owner_menu.get("web_app", {}).get("url", "")).hostname or "unset")
    if not args.apply:
        return
    api(token, "setWebhook", {"url": HOOK, "secret_token": config["webhook_secret"],
                             "allowed_updates": ["message"], "max_connections": 2,
                             "drop_pending_updates": False})
    if api(token, "getWebhookInfo")["url"] != HOOK:
        raise RuntimeError("Telegram webhook verification failed")
    print("PASS Telegram webhook", flush=True)
    menu = {"type": "web_app", "text": "Escape", "web_app": {"url": "https://prokrust-play.ru/escape/"}}
    api(token, "setChatMenuButton", {"chat_id": OWNER, "menu_button": menu})
    if api(token, "getChatMenuButton", {"chat_id": OWNER}) != menu:
        raise RuntimeError("Telegram owner menu verification failed")
    print("PASS Telegram owner menu uses prokrust-play.ru", flush=True)


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, KeyError) as error:
        sys.exit(str(error))
    except (OSError, ValueError, http.client.HTTPException):
        sys.exit("Telegram settings could not be verified")
