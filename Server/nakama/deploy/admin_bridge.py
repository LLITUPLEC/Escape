"""Private same-origin adapter for Escape's Nakama Console and Telegram audit."""

import base64
from collections import deque
from contextlib import closing
from datetime import datetime, timedelta, timezone
import http.client
from http.cookies import SimpleCookie
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import socket
import sqlite3
import threading
import time
from urllib.parse import urlencode, urlsplit


ADMIN = "/escape-admin"
PAGES = {
    ADMIN + "/": "index.html",
    ADMIN + "/aura/": "aura/index.html",
    ADMIN + "/log/": "log/index.html",
    ADMIN + "/players/": "players/index.html",
    ADMIN + "/settings/": "settings/index.html",
}
API = ADMIN + "/api/"
TELEGRAM = "/escape-telegram/update"
AURA = "/v2/console/storage/duel_match3_server_aura/active/00000000-0000-0000-0000-000000000000"
CONSOLE_LOGIN = "/v2/console/authenticate"
COOKIE = "__Secure-escape-admin"
OWNER_CHAT = 668127354
MSK = timezone(timedelta(hours=3))
MAX_INPUT = 64 * 1024
MAX_OUTPUT = 2 * 1024 * 1024
SESSION_SECONDS = 3600
MAINTENANCE_SOCKET = '/app/maintenance-control/control.sock'
MAX_MAINTENANCE_RECEIPT = 2048


def maintenance_request(body, endpoint=MAINTENANCE_SOCKET):
    try:
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as channel:
            channel.settimeout(27)
            channel.connect(endpoint)
            channel.sendall(json.dumps(body, separators=(',', ':')).encode() + b'\n')
            with channel.makefile('rb') as reply:
                encoded = reply.readline(MAX_MAINTENANCE_RECEIPT + 1)
        if not encoded.endswith(b'\n') or len(encoded) > MAX_MAINTENANCE_RECEIPT:
            raise ValueError('invalid_maintenance_response')
        result = json.loads(encoded)
        if result['status'] not in (200, 400, 409, 503) or not isinstance(result['body'], dict):
            raise ValueError('invalid_maintenance_response')
        return result['status'], result['body']
    except (OSError, ValueError, KeyError, TypeError):
        return 503, {'ok': False, 'message': 'maintenance_unavailable'}


def request(host, port, method, path, body=None, headers=None, *, tls=False):
    conn = (http.client.HTTPSConnection if tls else http.client.HTTPConnection)(host, port, timeout=10)
    with closing(conn):
        conn.request(method, path, body=body, headers=headers or {})
        response = conn.getresponse()
        payload = response.read(MAX_OUTPUT + 1)
        if len(payload) > MAX_OUTPUT:
            raise ValueError("response_limit")
        return response.status, payload


class Audit:
    def __init__(self, path, token):
        self.path = path
        self.token = token
        self.signal = threading.Event()
        with closing(sqlite3.connect(path)) as db, db:
            db.execute("PRAGMA journal_mode=WAL")
            db.execute("CREATE TABLE IF NOT EXISTS outbox (id INTEGER PRIMARY KEY AUTOINCREMENT, message TEXT NOT NULL)")
            db.execute("CREATE TABLE IF NOT EXISTS bot_updates (id INTEGER PRIMARY KEY)")

    def owner_start(self, update_id):
        with closing(sqlite3.connect(self.path)) as db, db:
            if db.execute("INSERT OR IGNORE INTO bot_updates(id) VALUES (?)", (update_id,)).rowcount:
                welcome = "Уведомления Escape включены. Админка: https://console.prokrust-play.ru/escape-admin/"
                db.execute("INSERT INTO outbox(message) VALUES (?)", (welcome,))
                db.execute("DELETE FROM bot_updates WHERE id IN (SELECT id FROM bot_updates ORDER BY id DESC LIMIT -1 OFFSET 512)")
        self.signal.set()

    def record(self, label, path, ip, username=""):
        timestamp = datetime.now(MSK).strftime("%d.%m.%Y %H:%M:%S МСК")
        identity = f" | {username}" if username else ""
        with closing(sqlite3.connect(self.path)) as db, db:
            db.execute("INSERT INTO outbox(message) VALUES (?)", (f"{timestamp} | {label} | {path} | {ip}{identity}",))
        self.signal.set()

    def pending(self):
        with closing(sqlite3.connect(self.path)) as db:
            return db.execute("SELECT id, message FROM outbox ORDER BY id LIMIT 12").fetchall()

    def flush(self):
        rows = self.pending()
        if not rows:
            return 0
        # Fixed private recipient; no commands, webhook, or user-supplied destination.
        payload = json.dumps({"chat_id": OWNER_CHAT, "text": "Escape · админка\n" + "\n".join(row[1] for row in rows)}).encode()
        status, raw = request("api.telegram.org", 443, "POST", f"/bot{self.token}/sendMessage",
                              payload, {"Content-Type": "application/json"}, tls=True)
        result = json.loads(raw)
        if status == 429:
            return max(2, min(600, int(result.get("parameters", {}).get("retry_after", 60))))
        if status != 200 or result.get("ok") is not True:
            print(f"Telegram delivery deferred ({status})", flush=True)
            return 60
        with closing(sqlite3.connect(self.path)) as db, db:
            db.execute("DELETE FROM outbox WHERE id <= ?", (rows[-1][0],))
        return 1

    def run(self):
        while True:
            self.signal.wait(2)
            self.signal.clear()
            try:
                delay = self.flush()
            except (OSError, ValueError, TypeError, sqlite3.Error, http.client.HTTPException):
                print("Telegram delivery deferred (temporary error)", flush=True)
                delay = 30
            if delay:
                time.sleep(delay)


class State:
    def __init__(self, origin, pages, credentials, audit, upstream=request):
        self.origin = origin
        self.pages = pages
        self.credentials = credentials
        self.audit = audit
        self.upstream = upstream
        self.sessions = {}
        self.attempts = {}
        self.lock = threading.Lock()

    def permit_login(self, ip):
        now = time.monotonic()
        with self.lock:
            self.attempts = {key: entries for key, entries in self.attempts.items() if entries[-1] > now - 60}
            if ip not in self.attempts and len(self.attempts) >= 4096:
                return False
            entries = self.attempts.setdefault(ip, deque())
            while entries and entries[0] <= now - 60:
                entries.popleft()
            if len(entries) >= 6:
                return False
            entries.append(now)
            return True

    def start_session(self, token):
        # This token came directly from Nakama Authenticate on the private network.
        # Use its lifetime and canonical owner name. The browser only gets an opaque ID.
        segment = token.split(".")[1]
        claims = json.loads(base64.urlsafe_b64decode(segment + "=" * (-len(segment) % 4)))
        owner = self.credentials["console_username"]
        expires = min(int(time.time()) + SESSION_SECONDS, int(claims["exp"]))
        if claims.get("usn") != owner or expires <= time.time():
            return None
        sid = secrets.token_urlsafe(32)
        with self.lock:
            self.sessions = {key: entry for key, entry in self.sessions.items() if entry[2] > time.time()}
            if len(self.sessions) >= 128:
                self.sessions.pop(next(iter(self.sessions)))
            self.sessions[sid] = (token, owner, expires)
        return sid, expires

    def session(self, sid):
        with self.lock:
            entry = self.sessions.get(sid)
            return entry if entry and entry[2] > time.time() else None

    def forget(self, sid):
        with self.lock:
            self.sessions.pop(sid, None)

    def console(self, method, path, body=None, token=None, ip=None):
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = "Bearer " + token
        if ip:
            headers.update({"X-Forwarded-For": ip, "X-Real-IP": ip})
        return self.upstream("nakama", 7351, method, path, body, headers)

    def data(self, body):
        query = urlencode({"http_key": self.credentials["runtime_http_key"], "unwrap": "true"})
        return self.upstream("nakama", 7350, "POST", "/v2/rpc/duel_escape_admin?" + query,
                             body, {"Content-Type": "application/json"})


class Handler(BaseHTTPRequestHandler):
    server_version = "Escape"
    sys_version = ""

    @property
    def state(self):
        return self.server.state

    def setup(self):
        self.request.settimeout(15)
        super().setup()

    def log_message(self, *_args):
        # Never log authorization headers, credentials, or request targets.
        pass

    def ip(self):
        try:
            return str(ipaddress.ip_address(self.headers.get("X-Real-IP", "0.0.0.0")))
        except ValueError:
            return "0.0.0.0"

    def sid(self):
        cookie = SimpleCookie()
        cookie.load(self.headers.get("Cookie", ""))
        return cookie[COOKIE].value if COOKIE in cookie else ""

    def response(self, status, payload, kind="application/json", cookie=None):
        if not isinstance(payload, bytes):
            payload = json.dumps(payload, ensure_ascii=False).encode()
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(payload)))
        if cookie is not None:
            sid, expires = cookie
            ttl = max(0, expires - int(time.time()))
            self.send_header("Set-Cookie", f"{COOKIE}={sid}; Path={ADMIN}/; Max-Age={ttl}; Secure; HttpOnly; SameSite=Strict")
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(payload)

    def error(self, status, message):
        self.response(status, {"ok": False, "message": message})

    def body(self):
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if self.headers.get_content_type() != "application/json" or not 0 < length <= MAX_INPUT:
                raise ValueError()
            raw = self.rfile.read(length)
            value = json.loads(raw)
            if not isinstance(value, dict):
                raise ValueError()
            return raw, value
        except (ValueError, UnicodeError, RecursionError):
            return None, None

    def login(self):
        path = API + "login"
        ip = self.ip()
        self.state.audit.record("Попытка входа", path, ip)
        if self.headers.get("Origin") != self.state.origin:
            return self.error(403, "wrong_origin")
        _raw, value = self.body()
        if value is None:
            return self.error(400, "invalid_json")
        if not self.state.permit_login(ip):
            return self.error(429, "rate_limited")
        username, password, mfa = (value.get(key, "") for key in ("username", "password", "mfa"))
        if any(not isinstance(field, str) for field in (username, password, mfa)) or not (
            0 < len(username) <= 128 and 0 < len(password) <= 256 and len(mfa) <= 256
        ):
            return self.error(400, "invalid_credentials")
        if username != self.state.credentials["console_username"]:
            return self.error(401, "invalid_credentials")
        mfa = mfa.strip()
        if not re.fullmatch(r"[0-9]{6,10}", mfa):
            return self.error(403, "mfa_required")
        credentials = {"username": username, "password": password}
        # Before submitting the code, verify that Nakama requests one for this
        # account. Before enrollment Nakama can ignore a supplied code.
        challenge_status, challenge_body = self.state.console(
            "POST", CONSOLE_LOGIN, json.dumps(credentials).encode(), ip=ip)
        challenge = json.loads(challenge_body)
        if challenge_status == 200:
            token = challenge.get("token")
            if isinstance(token, str) and token:
                self.state.console("POST", CONSOLE_LOGIN + "/logout", json.dumps({"token": token}).encode(), token, ip)
            return self.error(403, "mfa_setup_required")
        if challenge_status != 403 or challenge.get("message") != "A MFA code is required.":
            return self.error(challenge_status if challenge_status in (400, 401, 403, 429) else 502, "login_denied")
        payload = json.dumps({**credentials, "mfa": mfa}).encode()
        status, result = self.state.console("POST", CONSOLE_LOGIN, payload, ip=ip)
        if status != 200:
            return self.error(status if status in (400, 401, 403, 429) else 502, "login_denied")
        native = json.loads(result)
        if native.get("mfa_code"):
            # When MFA enrollment is required, keep the console's setup flow intact.
            return self.error(403, "mfa_setup_required")
        token = native.get("token")
        if not isinstance(token, str):
            return self.error(401, "login_denied")
        entry = self.state.start_session(token)
        if not entry:
            return self.error(401, "login_denied")
        self.state.forget(self.sid())
        self.state.audit.record("Успешный вход", path, ip, username)
        self.response(200, {"ok": True, "username": username}, cookie=entry)

    def handle_route(self):
        path = urlsplit(self.path).path
        if path == TELEGRAM and self.command == "POST":
            supplied = self.headers.get("X-Telegram-Bot-Api-Secret-Token", "")
            if (not supplied.isascii() or
                    not secrets.compare_digest(supplied, self.state.credentials["webhook_secret"])):
                return self.error(404, "not_found")
            _raw, update = self.body()
            if update is None:
                return self.error(400, "invalid_json")
            message = update.get("message")
            if isinstance(message, dict):
                actor, chat = message.get("from"), message.get("chat")
                text, update_id = message.get("text"), update.get("update_id")
                if (isinstance(actor, dict) and actor.get("id") == OWNER_CHAT and actor.get("is_bot") is False
                        and isinstance(chat, dict) and chat.get("id") == OWNER_CHAT and chat.get("type") == "private"
                        and isinstance(text, str) and text.split() and text.split()[0].lower() in
                        ("/start", "/start@prokrust_game_bot")
                        and type(update_id) is int and 0 <= update_id < 2 ** 63):
                    self.state.audit.owner_start(update_id)
            return self.response(200, {"ok": True})
        if path == "/healthz" and self.command == "GET":
            self.state.audit.pending()
            return self.response(200, {"ok": True})
        if path in PAGES and self.command in ("GET", "HEAD"):
            if self.command == "GET":
                active = self.state.session(self.sid())
                self.state.audit.record("Открытие страницы", path, self.ip(), active[1] if active else "")
            return self.response(200, (self.state.pages / PAGES[path]).read_bytes(), "text/html; charset=utf-8")
        if path == API + "login" and self.command == "POST":
            return self.login()
        if path not in (API + "session", API + "aura", API + "data", API + "logout", API + "maintenance"):
            return self.error(404, "not_found")
        method = self.command
        allowed = {API + "session": {"GET"}, API + "aura": {"GET", "PUT"},
                   API + "data": {"POST"}, API + "logout": {"POST"}, API + "maintenance": {"GET", "POST"}}
        if method not in allowed[path]:
            return self.error(405, "method_not_allowed")
        if method != "GET" and self.headers.get("Origin") != self.state.origin:
            return self.error(403, "wrong_origin")
        sid = self.sid()
        active = self.state.session(sid)
        if not active:
            return self.error(401, "unauthorized")
        token, username, _expires = active
        if path == API + "logout":
            self.state.forget(sid)
            try:
                self.state.console("POST", "/v2/console/authenticate/logout",
                                   json.dumps({"token": token}).encode(), token, self.ip())
            except (OSError, http.client.HTTPException):
                pass
            return self.response(200, {"ok": True}, cookie=("", 0))
        if path == API + "aura":
            if method == "GET":
                status, response = self.state.console(method, AURA, token=token, ip=self.ip())
            else:
                _raw, value = self.body()
                if value is None or not isinstance(value.get("value"), str) or not isinstance(value.get("version"), str):
                    return self.error(400, "invalid_json")
                write = {"collection": "duel_match3_server_aura", "key": "active",
                         "user_id": "00000000-0000-0000-0000-000000000000",
                         "value": value["value"], "version": value["version"],
                         "permission_read": 0, "permission_write": 0}
                status, response = self.state.console(method, AURA, json.dumps(write).encode(), token, self.ip())
            if status in (401, 403):
                self.state.forget(sid)
            return self.response(status, response)
        # Authenticate against Nakama, including Console session revocations, before using the HTTP key.
        status, _response = self.state.console("GET", AURA, token=token, ip=self.ip())
        if status not in (200, 404):
            if status in (401, 403):
                self.state.forget(sid)
                return self.error(401, "unauthorized")
            return self.error(502, "console_unavailable")
        if path == API + "session":
            return self.response(200, {"ok": True, "username": username})
        if path == API + "maintenance":
            if method == "GET":
                body = {'action': 'status'}
            else:
                _raw, body = self.body()
                if body is None or body.get('action') not in ('schedule', 'cancel'):
                    return self.error(400, 'invalid_maintenance')
            status, response = maintenance_request(body)
            return self.response(status, response)
        raw, data = self.body()
        if data is None or data.get("action") not in ("logs", "players", "catalog", "grant", "ban", "delete",
                                                       "settings_get", "settings_save"):
            return self.error(400, "invalid_action")
        status, response = self.state.data(raw)
        self.response(status, response)

    def do_GET(self):
        try:
            self.handle_route()
        except (BrokenPipeError, ConnectionResetError):
            pass
        except (OSError, ValueError, TypeError, KeyError, IndexError, sqlite3.Error, http.client.HTTPException):
            print("Admin bridge request failed", flush=True)
            self.error(502, "service_unavailable")

    do_HEAD = do_GET
    do_POST = do_GET
    do_PUT = do_GET


def main():
    config = json.loads(Path("/app/credentials.json").read_text(encoding="utf-8"))
    if (not re.fullmatch(r"\d{5,}:[A-Za-z0-9_-]{25,}", config["telegram_token"]) or
            not re.fullmatch(r"[A-Za-z0-9_-]{32,256}", config["webhook_secret"])):
        raise SystemExit("Invalid Telegram credential configuration")
    audit = Audit("/app/audit/telegram-outbox.sqlite3", config["telegram_token"])
    threading.Thread(target=audit.run, daemon=True).start()
    with ThreadingHTTPServer(("0.0.0.0", 8090), Handler) as server:
        server.state = State(os.environ["ESCAPE_ADMIN_ORIGIN"], Path("/app/pages"), config, audit)
        server.serve_forever()


if __name__ == "__main__":
    main()
