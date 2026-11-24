"""Check the public Escape UI and confirm the native Console stays private."""
from urllib.error import HTTPError
from urllib.request import urlopen

public = "https://console.prokrust-play.ru"
with urlopen(public + "/", timeout=15) as response:
    assert response.status == 200 and response.url == public + "/escape-admin/"
    assert b"<html" in response.read().lower(), "Escape admin UI missing"

for path, expected in ("/v2/console/status", 404), ("/escape-admin/api/session", 401):
    try:
        with urlopen(public + path, timeout=15) as response:
            status = response.status
    except HTTPError as error:
        status = error.code
        error.close()
    assert status == expected, f"{path} returned HTTP {status} instead of {expected}"

with urlopen("http://127.0.0.1:27351/", timeout=15) as response:
    assert response.status == 200 and b"<html" in response.read().lower(), "Private Nakama Console missing"
print("PASS Escape admin HTTPS, private Console and unauthenticated session")
