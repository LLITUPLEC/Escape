"""Install the scheduled controller without replacing unrelated Escape services."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import stat
import subprocess
from tempfile import NamedTemporaryFile
import time

from admin_bridge import maintenance_request
from install_escape_admin import reload_gateway, status
from maintenance_mode import GATEWAY_URL, PUBLIC_URL, ROOT, SCHEDULE_FILE, lock, marker, request, verify_operator, wait_verified
from maintenance_scheduler import BRIDGE_GID, SOCKET_DIRECTORY


UNIT = Path('/etc/systemd/system/escape-maintenance.service')
BRIDGE = 'admin-bridge'
COMPOSE = ('docker', 'compose', '-p', 'escape')
UNIT_NAME = UNIT.name
ASSETS = ('admin/index.html', 'admin/admin-client.js', 'admin/admin.css',
          'admin/settings/index.html', 'admin/settings-page.js')
MODULES = ('admin_bridge.py', 'maintenance_mode.py', 'maintenance_scheduler.py')
LIVE = ('compose.yml', 'nginx.conf.template', *MODULES, *ASSETS)
INPUTS = (*LIVE[1:], UNIT_NAME, 'install_escape_admin.py')
MOUNT = b'      - ./maintenance-control:/app/maintenance-control:ro\n'
OLD_STATUS = b'''    location = /escape-status {
        default_type application/json;
        add_header Cache-Control no-store always;
        if (-f /escape-maintenance/enabled) { return 200 '{"schema":1,"maintenance":true}'; }
        return 200 '{"schema":1,"maintenance":false}';
    }
'''
STATUS_START = b'    location = /escape-status {\n'
STATUS_END = b'    location = /escape-telegram/update {\n'


def one(source, needle, value):
    if source.count(needle) != 1:
        raise ValueError('The installed Escape gateway does not match its previous configuration')
    return source.replace(needle, value, 1)


def amend_bridge(live, candidate):
    # Preserve the deployed Console login and every unrelated bridge action.
    required = b'import secrets\n'
    live = one(live, required, required + b'import socket\n')
    session = b'SESSION_SECONDS = 3600\n'
    start = candidate.index(b'MAINTENANCE_SOCKET = ')
    end = candidate.index(b'\n\ndef request(', start)
    live = one(live, session, session + candidate[start:end])
    route = b'        if path not in (API + "session", API + "aura", API + "data", API + "logout"):\n'
    live = one(live, route, route.replace(b'"logout")', b'"logout", API + "maintenance")'))
    methods = b'                   API + "data": {"POST"}, API + "logout": {"POST"}}\n'
    live = one(live, methods, methods.replace(b'{"POST"}}', b'{"POST"}, API + "maintenance": {"GET", "POST"}}'))
    start = candidate.index(b'        if path == API + "maintenance":\n')
    end = candidate.index(b'        raw, data = self.body()\n', start)
    anchor = b'            return self.response(200, {"ok": True, "username": username})\n'
    return one(live, anchor, anchor + candidate[start:end])


def plan(stage, before):
    compose = before['compose.yml']
    nginx = before['nginx.conf.template']
    if b'/escape-maintenance:ro' not in compose or b'127.0.0.1:27354:8082' not in compose or MOUNT in compose:
        raise ValueError('Install the original Escape maintenance gateway first')
    mount_anchor = b'      - ./admin-audit:/app/audit\n'
    compose = one(compose, mount_anchor, mount_anchor + MOUNT)
    candidate_template = (stage / 'nginx.conf.template').read_bytes()
    start, end = candidate_template.index(STATUS_START), candidate_template.index(STATUS_END)
    if start >= end:
        raise ValueError('The scheduled status handler is missing')
    nginx = one(nginx, OLD_STATUS, candidate_template[start:end])
    bridge = amend_bridge(before['admin_bridge.py'], (stage / 'admin_bridge.py').read_bytes())
    return {'compose.yml': compose, 'nginx.conf.template': nginx,
            'admin_bridge.py': bridge, **{name: (stage / name).read_bytes() for name in (*MODULES[1:], *ASSETS)},
            UNIT_NAME: (stage / UNIT_NAME).read_bytes()}


def digest(contents):
    return hashlib.sha256(json.dumps(
        {name: hashlib.sha256(data).hexdigest() if data is not None else None for name, data in contents.items()},
        sort_keys=True).encode()).hexdigest()


def live_path(name):
    return UNIT if name == UNIT_NAME else ROOT / name


def check_regular(path, required=True):
    if path.parent.resolve(strict=True) != path.parent or path.is_symlink() or (required and not path.is_file()):
        raise ValueError('Expected regular Escape inputs: ' + str(path))


def baselines():
    result = {}
    for name in (*LIVE, UNIT_NAME):
        path = live_path(name)
        check_regular(path, required=name not in ('maintenance_scheduler.py', UNIT_NAME))
        result[name] = path.read_bytes() if path.exists() else None
    if result[UNIT_NAME] is not None or result['maintenance_scheduler.py'] is not None:
        raise ValueError('The timed maintenance controller is already installed')
    return result


def validate(stage, after):
    for name in MODULES:
        compile(after[name], name, 'exec')
    candidate = stage / 'verified-compose.yml'
    if candidate.is_symlink():
        raise ValueError('Refusing a symlink in the Escape staging directory')
    candidate.write_bytes(after['compose.yml'])
    subprocess.run((*COMPOSE, '--project-directory', str(ROOT), '-f', str(candidate), 'config', '--quiet'),
                   cwd=ROOT, check=True, timeout=30)


def write(path, value):
    if value is None:
        path.unlink(missing_ok=True)
        return
    mode = stat.S_IMODE(path.stat().st_mode) if path.exists() else 0o644
    with NamedTemporaryFile(dir=path.parent, prefix='.escape-maintenance-', delete=False) as output:
        temporary = Path(output.name)
        try:
            os.fchmod(output.fileno(), mode)
            output.write(value)
            output.flush()
            os.fsync(output.fileno())
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)


def system(*arguments):
    subprocess.run(('systemctl', *arguments), cwd=ROOT, check=True, timeout=60)


def recreate_admin():
    subprocess.run((*COMPOSE, 'up', '-d', '--no-deps', '--force-recreate', '--wait', '--wait-timeout', '50', BRIDGE),
                   cwd=ROOT, check=True, timeout=75)


def smoke():
    wait_verified(False, require_ready=True)
    verify_operator()
    endpoint = 'https://console.prokrust-play.ru/escape-admin/api/maintenance'
    off = {'schema': 1, 'maintenance': False, 'state': 'off', 'starts_at_unix_ms': 0, 'ends_at_unix_ms': 0}
    for _ in range(12):
        public = [request(base + '/escape-status') for base in (GATEWAY_URL, PUBLIC_URL)]
        channel = ROOT / SOCKET_DIRECTORY / 'control.sock'
        control_code, control = maintenance_request({'action': 'status'}, str(channel))
        if (all(code == 200 and headers.get('X-Escape-Server-Time') and json.loads(body) == off
                for code, headers, body in public)
                and control_code == 200 and control.get('ok') is True
                and all(control.get(key) == value for key, value in off.items())
                and status(endpoint) == 401):
            return
        time.sleep(2)
    raise RuntimeError('Escape scheduled maintenance and admin authentication did not become available')


def apply(stage, before, after):
    state = ROOT / SOCKET_DIRECTORY
    with lock(ROOT):
        gate = marker(ROOT)
        if gate.exists() or (gate.parent / SCHEDULE_FILE).exists() or baselines() != before or state.exists():
            raise RuntimeError('Escape maintenance state or installer baseline changed')
        backup = stage / 'before-scheduled-maintenance'
        backup.mkdir(mode=0o700)
        for name, value in before.items():
            if value is not None:
                path = backup / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(value)
        state.mkdir(mode=0o750)
        os.chown(state, 0, BRIDGE_GID)
        os.chmod(state, 0o750)
        bridge_changed = gateway_changed = started = False
        try:
            for name, value in after.items():
                write(live_path(name), value)
            system('daemon-reload')
            started = True
            system('enable', '--now', UNIT_NAME)
            bridge_changed = True
            recreate_admin()
            gateway_changed = True
            reload_gateway()
            smoke()
        except BaseException as error:
            failures = []

            def restore(action, *args):
                try:
                    action(*args)
                except Exception as rollback_error:
                    failures.append(type(rollback_error).__name__)

            if started:
                restore(system, 'disable', '--now', UNIT_NAME)
            for name, value in before.items():
                restore(write, live_path(name), value)
            restore(system, 'daemon-reload')
            if bridge_changed:
                restore(recreate_admin)
            if gateway_changed:
                restore(reload_gateway)
            restore(write, state / 'control.sock', None)
            restore(state.rmdir)
            if failures:
                raise RuntimeError('Escape rollback needs review. Previous files: ' + str(backup)) from error
            raise
        print('Installed Escape scheduled maintenance. Existing game connections were not restarted.', flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--expected-baseline-sha256')
    parser.add_argument('--expected-candidate-sha256')
    parser.add_argument('--apply', action='store_true')
    args = parser.parse_args()
    stage = Path(__file__).resolve(strict=True).parent
    if Path.cwd().resolve() != ROOT or stage.parent != ROOT or stage.stat().st_mode & 0o077:
        parser.exit(1, 'Run from /opt/escape with the installer and candidate files in a private stage.\n')
    for name in INPUTS:
        check_regular(stage / name)
    before = baselines()
    after = plan(stage, before)
    expected = args.expected_baseline_sha256, args.expected_candidate_sha256
    actual = digest(before), digest(after)
    print(json.dumps({'baselineSha256': actual[0], 'candidateSha256': actual[1], 'files': list(after)}), flush=True)
    if args.apply and expected != actual:
        parser.exit(1, 'Recheck both Escape hashes from the dry run before applying.\n')
    validate(stage, after)
    if args.apply:
        apply(stage, before, after)


if __name__ == '__main__':
    main()
