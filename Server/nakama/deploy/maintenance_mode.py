"""Toggle the Escape game gateway on the host running its Compose stack."""
import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path
import subprocess
import time
from urllib.error import HTTPError, URLError
from urllib.request import ProxyHandler, Request, build_opener


ROOT = Path('/opt/escape')
PUBLIC_URL = 'https://prokrust-play.ru'
GATEWAY_URL = 'http://127.0.0.1:27350'
OPERATOR_URL = 'http://127.0.0.1:27354'
HTTP = build_opener(ProxyHandler({}))
SCHEDULE_FILE = '.schedule.json'
PUBLIC_SCHEDULE = 'public-scheduled.json'
PUBLIC_ACTIVE = 'public-active.json'


class OperationBusy(RuntimeError):
    pass


def marker(root=ROOT):
    directory = root / 'maintenance'
    path = directory / 'enabled'
    if directory.is_symlink() or not directory.is_dir() or path.is_symlink():
        raise RuntimeError('Expected the Escape maintenance bind directory and a regular marker')
    if path.exists() and not path.is_file():
        raise RuntimeError('Escape maintenance marker is not a regular file')
    return path


@contextmanager
def lock(root=ROOT):
    import fcntl  # This host-only lock is needed only on the Linux deployment host.

    directory = marker(root).parent
    fd = os.open(directory / '.operations.lock', os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
    try:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise OperationBusy('Another Escape maintenance or runtime operation is in progress') from None
        yield
    finally:
        os.close(fd)


def request(url):
    req = Request(url, headers={'Cache-Control': 'no-cache', 'User-Agent': 'Escape-Maintenance'})
    try:
        response = HTTP.open(req, timeout=4)
    except HTTPError as error:
        response = error
    with response:
        if response.geturl() != url:
            return 0, None, b''
        return response.status, response.headers, response.read(1024)


def verify_gate(enabled, require_ready=False, *, targets=(GATEWAY_URL, PUBLIC_URL)):
    for base in targets:
        status, headers, body = request(base + '/escape-status')
        receipt = json.loads(body) if status == 200 else None
        if (headers is None or headers.get('Cache-Control') != 'no-store' or not isinstance(receipt, dict)
                or receipt.get('schema') != 1 or receipt.get('maintenance') is not enabled):
            raise RuntimeError('Escape status does not report the expected maintenance state')
        if enabled:
            for route in ('/v2/rpc/duel_session_epoch_get', '/ws'):
                status, headers, body = request(base + route)
                if status != 503 or headers.get('Retry-After') != '30' or json.loads(body) != {
                        'code': 14, 'message': 'server_maintenance'}:
                    raise RuntimeError('Escape gateway is not returning the maintenance response')
        elif require_ready and request(base + '/healthcheck')[0] != 200:
            raise RuntimeError('Escape gateway is not ready to reopen')


def verify_operator():
    if request(OPERATOR_URL + '/healthcheck')[0] != 200:
        raise RuntimeError('The private Escape release listener is unavailable')


def wait_verified(enabled, require_ready=False, *, targets=(GATEWAY_URL, PUBLIC_URL)):
    deadline = time.monotonic() + 35
    while True:
        try:
            verify_gate(enabled, require_ready=require_ready, targets=targets)
            return
        except (RuntimeError, ValueError, URLError, OSError):
            if time.monotonic() >= deadline:
                raise RuntimeError('Escape maintenance verification timed out') from None
            time.sleep(1)


def write_marker(path):
    # An empty regular file is the switch. Exclusive creation is atomic.
    try:
        fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY | getattr(os, 'O_NOFOLLOW', 0), 0o644)
    except FileExistsError:
        return
    os.close(fd)
    sync_directory(path.parent)


def sync_directory(path):
    if not hasattr(os, 'O_DIRECTORY'):
        return
    fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def clear_schedule(directory):
    for name in (PUBLIC_SCHEDULE, PUBLIC_ACTIVE, SCHEDULE_FILE):
        (directory / name).unlink(missing_ok=True)
    sync_directory(directory)


def restart_gateway():
    subprocess.run(['docker', 'compose', '-p', 'escape', 'restart', '-t', '3', 'api-gateway'],
                   cwd=ROOT, check=True, timeout=30)


def activate(path):
    was_enabled = path.exists()
    verify_gate(was_enabled)
    write_marker(path)
    try:
        verify_gate(True)
    except BaseException:
        if not was_enabled:
            path.unlink()
            sync_directory(path.parent)
        raise
    # An HTTP gate cannot revoke an already upgraded WebSocket. Restart the
    # exact Escape gateway with the marker in place to drop those connections.
    restart_gateway()
    wait_verified(True)


def activate_scheduled(path):
    # The published deadline is authoritative even if public DNS is unavailable.
    write_marker(path)
    restart_gateway()
    wait_verified(True, targets=(GATEWAY_URL,))


def deactivate(path):
    verify_operator()
    verify_gate(path.exists())
    if not path.exists():
        return
    path.unlink()
    try:
        verify_gate(False, require_ready=True)
    except BaseException:
        write_marker(path)
        raise
    sync_directory(path.parent)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('status', 'on', 'off'))
    args = parser.parse_args()
    if Path.cwd().resolve() != ROOT or ROOT.is_symlink():
        parser.exit(1, 'Run from the real /opt/escape directory on the active backend host.\n')
    try:
        path = marker()
        if args.action == 'status':
            verify_gate(path.exists())
        else:
            with lock():
                if args.action == 'on':
                    if (path.parent / SCHEDULE_FILE).exists():
                        raise RuntimeError('Escape already has a maintenance schedule')
                    activate(path)
                else:
                    if path.exists():
                        deactivate(path)
                    clear_schedule(path.parent)
        print('Escape maintenance ' + ('enabled' if path.exists() else 'disabled'))
    except (RuntimeError, ValueError, URLError, OSError, subprocess.SubprocessError) as error:
        parser.exit(1, f'{error}\n')


if __name__ == '__main__':
    main()
