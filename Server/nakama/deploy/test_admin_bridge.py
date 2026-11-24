import base64
from http.client import HTTPConnection
import json
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Thread
import time
import unittest
from unittest.mock import patch

from admin_bridge import ADMIN, API, AURA, CONSOLE_LOGIN, OWNER_CHAT, TELEGRAM, Audit, Handler, State, ThreadingHTTPServer


class BridgeTest(unittest.TestCase):
    def setUp(self):
        self.directory = TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        root = Path(self.directory.name)
        (root / "index.html").write_text("admin")
        (root / "settings").mkdir()
        (root / "settings" / "index.html").write_text("settings")
        self.audit = Audit(root / "outbox", "not-a-real-key")
        self.calls = []
        self.admin_origin = "https://console.example.test"
        self.password = "synthetic-password"
        self.revoked = False
        self.mfa_enabled = True
        claims = {"usn": "owner", "exp": int(time.time()) + 600}
        self.native_token = "header." + base64.urlsafe_b64encode(json.dumps(claims).encode()).decode() + ".signature"
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.server.state = State(self.admin_origin, root, {
            "console_username": "owner", "runtime_http_key": "internal-key", "webhook_secret": "secret-test",
        }, self.audit, self.upstream)
        self.thread = Thread(target=self.server.serve_forever, daemon=True)
        self.thread.start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)

    def upstream(self, host, port, method, path, body, headers):
        self.calls.append((port, method, path, body, headers))
        if path == CONSOLE_LOGIN:
            payload = json.loads(body)
            if payload["password"] != self.password:
                return 401, b"{}"
            if self.mfa_enabled and "mfa" not in payload:
                return 403, b'{"message":"A MFA code is required."}'
            if self.mfa_enabled and payload["mfa"] != "123456":
                return 401, b"{}"
            return 200, json.dumps({"token": self.native_token}).encode()
        if path == CONSOLE_LOGIN + "/logout":
            return 200, b"{}"
        if port == 7351 and self.revoked:
            return 401, b"{}"
        if port == 7350:
            return 200, b'{"ok":true,"entries":[]}'
        if method == "PUT":
            return 400, b'{"message":"Storage write rejected - version check failed."}'
        return 404, b"{}"

    def call(self, method, path, data=None, origin=None, cookie=None, more=None):
        headers = {"X-Real-IP": "198.51.100.9"}
        if data is not None:
            headers["Content-Type"] = "application/json"
        if origin is not None:
            headers["Origin"] = origin
        if cookie:
            headers["Cookie"] = cookie
        headers.update(more or {})
        connection = HTTPConnection(*self.server.server_address, timeout=3)
        try:
            connection.request(method, path, json.dumps(data) if data is not None else None, headers)
            response = connection.getresponse()
            return response.status, response.getheader("Set-Cookie"), response.read()
        finally:
            connection.close()

    def login(self, password=None, code="123456"):
        return self.call("POST", API + "login", {"username": "owner", "password": password or self.password, "mfa": code},
                         self.admin_origin)

    def test_login_requires_native_console_to_enforce_mfa(self):
        self.assertEqual(self.login(code="")[0:2], (403, None))
        self.assertFalse(self.calls)
        self.mfa_enabled = False
        self.assertEqual(self.login(code="123456")[0:2], (403, None))
        self.assertEqual(self.calls[-1][2], CONSOLE_LOGIN + "/logout")
        self.mfa_enabled = True
        self.assertEqual(self.login(code="654321")[0:2], (401, None))
        self.assertEqual(self.login()[0], 200)

    def test_session_csrf_and_fixed_aura_storage(self):
        self.assertEqual(self.call("POST", API + "data", {"action": "delete"}, self.admin_origin)[0], 401)
        self.assertFalse(self.calls)
        self.assertEqual(self.call("POST", API + "login", {"username": "owner"}, "https://other.test")[0], 403)
        self.assertEqual(self.login("incorrect")[0], 401)
        status, set_cookie, body = self.login()
        self.assertEqual(status, 200)
        self.assertNotIn(self.native_token.encode(), body)
        self.assertNotIn(self.native_token, set_cookie)
        self.assertIn("Secure; HttpOnly; SameSite=Strict", set_cookie)
        cookie = set_cookie.split(";")[0]
        self.assertEqual(self.call("POST", API + "data", {"action": "logs"}, "https://other.test", cookie)[0], 403)
        self.assertEqual(self.call("GET", API + "session", cookie=cookie)[0], 200)
        self.assertEqual(self.call("POST", API + "data", {"action": "logs"}, self.admin_origin, cookie)[0], 200)
        self.assertEqual(self.calls[-1][0], 7350)
        attempted = {"collection": "other", "user_id": "other", "value": "{}", "version": "stale", "permission_read": 2}
        status, _, body = self.call("PUT", API + "aura", attempted, self.admin_origin, cookie)
        self.assertEqual(status, 400)
        self.assertIn(b"version check failed", body)
        self.assertEqual(self.calls[-1][2], AURA)
        write = json.loads(self.calls[-1][3])
        self.assertEqual((write["collection"], write["permission_read"]), ("duel_match3_server_aura", 0))
        self.revoked = True
        self.assertEqual(self.call("POST", API + "data", {"action": "logs"}, self.admin_origin, cookie)[0], 401)
        self.assertEqual(self.calls[-1][0], 7351)

    def test_maintenance_requires_current_console_session_and_same_origin(self):
        endpoint = API + 'maintenance'
        scheduled = {'action': 'schedule', 'delay_minutes': 15, 'duration_minutes': 30}
        with patch('admin_bridge.maintenance_request', return_value=(200, {'ok': True})) as control:
            self.assertEqual(self.call('GET', endpoint)[0], 401)
            self.assertEqual(self.call('POST', endpoint, scheduled, self.admin_origin)[0], 401)
            cookie = self.login()[1].split(';')[0]
            self.assertEqual(self.call('POST', endpoint, scheduled, 'https://other.test', cookie)[0], 403)
            self.assertEqual(self.call('POST', endpoint, {'action': 'status'}, self.admin_origin, cookie)[0], 400)
            control.assert_not_called()
            self.assertEqual(self.call('GET', endpoint, cookie=cookie)[0], 200)
            control.assert_called_once_with({'action': 'status'})
            self.assertEqual(self.call('POST', endpoint, scheduled, self.admin_origin, cookie)[0], 200)
            self.assertEqual(control.call_args.args, (scheduled,))
            self.revoked = True
            self.assertEqual(self.call('POST', endpoint, scheduled, self.admin_origin, cookie)[0], 401)
            self.assertEqual(control.call_count, 2)

    def test_audit_delivery_and_telegram_identity(self):
        self.assertEqual(self.call("GET", ADMIN + "/?no_secret_in_audit=yes")[0], 200)
        self.assertEqual(self.login("incorrect")[0], 401)
        self.assertEqual(self.login()[0], 200)
        command = {"update_id": 7, "message": {"from": {"id": OWNER_CHAT, "is_bot": False},
                   "chat": {"id": OWNER_CHAT, "type": "private"}, "text": "/start"}}
        self.assertEqual(self.call("POST", TELEGRAM, command)[0], 404)
        headers = {"X-Telegram-Bot-Api-Secret-Token": "secret-test"}
        command["message"]["from"]["id"] = 10
        self.assertEqual(self.call("POST", TELEGRAM, command, more=headers)[0], 200)
        command["message"]["from"]["id"] = OWNER_CHAT
        command["message"]["chat"]["type"] = "group"
        self.assertEqual(self.call("POST", TELEGRAM, command, more=headers)[0], 200)
        self.assertEqual(len(self.audit.pending()), 4)
        command["message"]["chat"]["type"] = "private"
        self.assertEqual(self.call("POST", TELEGRAM, command, more=headers)[0], 200)
        self.assertEqual(self.call("POST", TELEGRAM, command, more=headers)[0], 200)
        self.assertEqual(len(self.audit.pending()), 5)
        with patch("admin_bridge.request", return_value=(429, b'{"parameters":{"retry_after":5}}')):
            self.assertEqual(self.audit.flush(), 5)
            self.assertEqual(len(self.audit.pending()), 5)
        with patch("admin_bridge.request", return_value=(200, b'{"ok":true}')) as telegram:
            self.assertEqual(self.audit.flush(), 1)
        payload = json.loads(telegram.call_args.args[4])
        self.assertEqual(payload["chat_id"], OWNER_CHAT)
        self.assertIn("Успешный вход", payload["text"])
        self.assertIn("Открытие страницы", payload["text"])
        self.assertNotIn("no_secret_in_audit", payload["text"])
        self.assertNotIn(self.password, payload["text"])
        self.assertFalse(self.audit.pending())

    def test_settings_navigation_and_authenticated_mutation(self):
        path = ADMIN + "/settings/"
        self.assertEqual(self.call("GET", path)[::2], (200, b"settings"))
        self.assertIn(path, self.audit.pending()[0][1])
        update = {"action": "settings_save", "version": "*", "changes": {"bots.ore.final": 2}}
        self.assertEqual(self.call("POST", API + "data", update, self.admin_origin)[0], 401)
        self.assertFalse(self.calls)
        status, set_cookie, _ = self.login()
        self.assertEqual(status, 200)
        cookie = set_cookie.split(";")[0]
        self.assertEqual(self.call("POST", API + "data", update, "https://other.test", cookie)[0], 403)
        self.assertEqual(self.call("POST", API + "data", update, self.admin_origin, cookie)[0], 200)
        self.assertEqual(self.calls[-1][0], 7350)
        self.assertEqual(json.loads(self.calls[-1][3]), update)


if __name__ == "__main__":
    unittest.main()
