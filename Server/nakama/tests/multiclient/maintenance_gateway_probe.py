"""Exercise the Escape maintenance gate on the disposable Windows gateway."""
import argparse
import base64
from contextlib import nullcontext
import json
from pathlib import Path
import re
import sys
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener


FIXTURES = Path(__file__).resolve().parents[4] / '.cache/qa/native-session-stack'
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'deploy'))
from maintenance_mode import write_marker
from maintenance_scheduler import Controller

PUBLIC = 'http://127.0.0.1:28350'
OPERATOR = 'http://127.0.0.1:28354'
ADMIN = 'http://127.0.0.1:28360'
HTTP = build_opener(ProxyHandler({}))


def get(origin, path, headers=None):
    try:
        response = HTTP.open(Request(origin + path, headers=headers or {}), timeout=5)
    except HTTPError as error:
        response = error
    with response:
        return response.status, response.headers, response.read()


def status_is(state, start=0, end=0):
    for origin in (PUBLIC, OPERATOR):
        status, headers, body = get(origin, '/escape-status')
        assert status == 200 and headers['Cache-Control'] == 'no-store'
        assert re.fullmatch(r'\d+\.\d{3}', headers['X-Escape-Server-Time'])
        actual = json.loads(body)
        assert actual == {'schema': 1, 'maintenance': state == 'active', 'state': state,
                          'starts_at_unix_ms': start, 'ends_at_unix_ms': end}, actual


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('config', type=Path)
    config = parser.parse_args().config.resolve(strict=True)
    root = config.parent.parent
    if (root.parent != FIXTURES.resolve() or not root.name.startswith('fixture-')
            or json.loads(config.read_text(encoding='utf-8')).get('name') != 'escape-test'):
        parser.error('The disposable loopback fixture is required')
    marker = root / 'maintenance/enabled'
    status_is('off')
    assert get(PUBLIC, '/healthcheck')[0] == 200
    upgrade = {'Connection': 'Upgrade', 'Upgrade': 'websocket', 'Sec-WebSocket-Version': '13',
               'Sec-WebSocket-Key': base64.b64encode(bytes(16)).decode()}
    assert get(PUBLIC, '/ws', upgrade)[0] == 401
    with marker.open('xb'):
        pass
    try:
        status_is('active')
        for route, headers in (('/healthcheck', {}), ('/v2/rpc/duel_session_epoch_get', {}),
                               ('/ws?token=x.y.z', upgrade), ('/healthcheck', {'Host': '127.0.0.1:28354'})):
            status, actual_headers, body = get(PUBLIC, route, headers)
            assert status == 503 and actual_headers['Retry-After'] == '30', (route, status)
            assert actual_headers['Cache-Control'] == 'no-store'
            assert json.loads(body) == {'code': 14, 'message': 'server_maintenance'}
        assert get(OPERATOR, '/healthcheck')[0] == 200
        assert get(OPERATOR, '/v2/rpc/duel_session_epoch_get')[0] == 401
        assert get(ADMIN, '/escape-admin/players/')[0] == 200
    finally:
        marker.unlink()
    status_is('off')
    assert get(PUBLIC, '/healthcheck')[0] == 200
    assert get(PUBLIC, '/ws', upgrade)[0] == 401

    now = 1_790_000_000_000
    controller = Controller(root, lambda: now, lambda _: nullcontext(), write_marker, lambda file: file.unlink())
    planned = controller.execute({'action': 'schedule', 'delay_minutes': 15, 'duration_minutes': 30})
    start, end = planned['starts_at_unix_ms'], planned['ends_at_unix_ms']
    status_is('scheduled', start, end)
    assert get(PUBLIC, '/healthcheck')[0] == 200
    assert get(PUBLIC, '/ws', upgrade)[0] == 401
    now = start
    controller.tick()
    status_is('active', start, end)
    assert get(PUBLIC, '/ws?token=x.y.z', upgrade)[0] == 503
    assert get(PUBLIC, '/healthcheck')[0] == 503 and get(OPERATOR, '/healthcheck')[0] == 200
    now = end
    controller.tick()
    status_is('off')
    assert get(PUBLIC, '/healthcheck')[0] == 200
    print('PASS scheduled countdown, timed HTTP/WebSocket gate, operator access and automatic reopening')


if __name__ == '__main__':
    main()
