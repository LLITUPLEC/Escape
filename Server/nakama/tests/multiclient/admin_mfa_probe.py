"""Check the public Escape admin and private native MFA in the Windows fixture."""
import argparse
import base64
import hashlib
import hmac
from http.client import HTTPConnection
import json
from pathlib import Path
import re
import struct
import time

from session_gateway_probe import LocalEndpoint


def totp(setup_token):
    payload = setup_token.split(".")[1]
    claims = json.loads(base64.urlsafe_b64decode(payload + "=" * (-len(payload) % 4)))
    secrets = [value for value in claims.values() if isinstance(value, str)
               and re.fullmatch(r"[A-Z2-7]{16,128}", value, flags=re.IGNORECASE)]
    assert len(secrets) == 1, f"Expected one TOTP seed in fixture setup fields {sorted(claims)}"
    secret = secrets[0]
    key = base64.b32decode(secret + "=" * (-len(secret) % 8), casefold=True)
    digest = hmac.new(key, struct.pack(">Q", int(time.time()) // 30), hashlib.sha1).digest()
    offset = digest[-1] & 15
    value = struct.unpack_from(">I", digest, offset)[0] & 0x7fffffff
    return f"{value % 1_000_000:06d}"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", type=Path, required=True)
    args = parser.parse_args()
    config = json.loads(args.config.read_text())
    assert config["console"]["username"] == "test-admin"
    assert config["mfa"]["admin_account_enabled"] is True
    assert all("/escape_test?" in address for address in config["database"]["address"])

    origin = "http://127.0.0.1:28360"
    console = LocalEndpoint("http://127.0.0.1:28351", 28351)
    public = LocalEndpoint(origin, 28360)
    login = "/v2/console/authenticate"
    bridge_login = "/escape-admin/api/login"
    credentials = {key: config["console"][key] for key in ("username", "password")}
    assert public.request("GET", "/escape-admin/players/")[0] == 200
    assert public.request("GET", "/v2/console/status")[0] == 404
    assert public.request("GET", "/")[0] == 308
    print("PASS public admin page works and native Console stays private")

    def bridge(method, path, body=None, cookie=None):
        headers = {"Origin": origin, "Content-Type": "application/json"}
        if cookie:
            headers["Cookie"] = cookie
        conn = HTTPConnection("127.0.0.1", 28360, timeout=10)
        try:
            conn.request(method, path, json.dumps(body) if body is not None else None, headers)
            response = conn.getresponse()
            response.read()
            return response.status, response.getheader("Set-Cookie")
        finally:
            conn.close()

    assert bridge("POST", bridge_login, credentials) == (403, None)
    assert bridge("POST", bridge_login, {**credentials, "mfa": "123456"}) == (403, None)
    status, native, _ = console.request("POST", login, credentials)
    assert status == 200 and native.get("mfa_code") and not native.get("token"), (
        f"Private MFA enrollment returned HTTP {status}, fields {sorted(native)}"
    )
    setup = native["mfa_code"]
    assert console.request("POST", login + "/mfa", {"mfa": setup, "code": totp(setup)})[0] == 200
    print("PASS the private Console enrolls the factor before the bridge accepts login")

    assert bridge("POST", bridge_login, credentials) == (403, None)
    actual = totp(setup)
    status, cookie = bridge("POST", bridge_login, {**credentials, "mfa": actual})
    assert status == 200 and cookie and "HttpOnly" in cookie, f"Enrolled bridge login returned HTTP {status}"
    cookie = cookie.split(";", 1)[0]
    assert bridge("GET", "/escape-admin/api/session", cookie=cookie)[0] == 200
    assert bridge("POST", "/escape-admin/api/logout", {}, cookie=cookie)[0] == 200
    assert bridge("GET", "/escape-admin/api/session", cookie=cookie)[0] == 401
    print("PASS enrolled Native MFA opens and closes a normal Escape admin session")


if __name__ == "__main__":
    main()
