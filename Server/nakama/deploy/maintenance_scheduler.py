"""Persist timed Escape maintenance windows and apply them at the host gateway."""

from dataclasses import asdict, dataclass, replace
import json
import os
from pathlib import Path
import socket
import socketserver
import stat
import subprocess
from tempfile import NamedTemporaryFile
import threading
import time

from maintenance_mode import (ROOT, SCHEDULE_FILE, PUBLIC_SCHEDULE, PUBLIC_ACTIVE, OperationBusy,
                              activate_scheduled, clear_schedule, deactivate, lock, marker, sync_directory)


SCHEMA = 1
MINUTE_MS = 60_000
MAX_MINUTES = 1_440
BRIDGE_GID = 65_532
SOCKET_DIRECTORY = 'maintenance-control'
MAX_RECEIPT = 2048


@dataclass(frozen=True)
class Window:
    starts_at_unix_ms: int
    ends_at_unix_ms: int
    sockets_closed: bool = False

    @classmethod
    def parse(cls, value):
        if not isinstance(value, dict) or set(value) != {'starts_at_unix_ms', 'ends_at_unix_ms', 'sockets_closed'}:
            raise ValueError('Invalid saved maintenance state')
        start, end, closed = value['starts_at_unix_ms'], value['ends_at_unix_ms'], value['sockets_closed']
        if (type(start) is not int or type(end) is not int or type(closed) is not bool
                or not 0 < start < end <= 2**53 - 1 or not MINUTE_MS <= end - start <= MAX_MINUTES * MINUTE_MS):
            raise ValueError('Invalid saved maintenance window')
        return cls(start, end, closed)


class RequestError(Exception):
    def __init__(self, status, code):
        super().__init__(code)
        self.status = status


def atomic_json(path, value, mode):
    contents = (json.dumps(value, separators=(',', ':')) + '\n').encode()
    if path.is_file() and path.read_bytes() == contents:
        return
    with NamedTemporaryFile(dir=path.parent, prefix='.maintenance-', delete=False) as output:
        temp = Path(output.name)
        try:
            os.chmod(temp, mode)
            output.write(contents)
            output.flush()
            os.fsync(output.fileno())
            output.close()
            os.replace(temp, path)
            sync_directory(path.parent)
        finally:
            temp.unlink(missing_ok=True)


def unix_ms():
    return time.time_ns() // 1_000_000


class Controller:
    def __init__(self, root=ROOT, clock=unix_ms, operations_lock=lock, close=activate_scheduled, reopen=deactivate):
        self.root = root
        self.marker = marker(root)
        self.directory = self.marker.parent
        self.clock = clock
        self.operations_lock = operations_lock
        self.close = close
        self.reopen = reopen

    def load(self):
        try:
            with (self.directory / SCHEDULE_FILE).open('rb') as stream:
                encoded = stream.read(MAX_RECEIPT + 1)
        except FileNotFoundError:
            return None
        if len(encoded) > MAX_RECEIPT:
            raise ValueError('Oversized maintenance state')
        return Window.parse(json.loads(encoded))

    @staticmethod
    def receipt(window, active):
        return {'schema': SCHEMA, 'maintenance': active,
                'state': 'active' if active else 'scheduled' if window else 'off',
                'starts_at_unix_ms': window.starts_at_unix_ms if window else 0,
                'ends_at_unix_ms': window.ends_at_unix_ms if window else 0}

    def status(self):
        return {'ok': True, **self.receipt(self.load(), self.marker.exists()), 'server_time_unix_ms': self.clock()}

    def save(self, window):
        atomic_json(self.directory / SCHEDULE_FILE, asdict(window), 0o600)

    def publish(self, window, active):
        target = PUBLIC_ACTIVE if active else PUBLIC_SCHEDULE
        atomic_json(self.directory / target, self.receipt(window, active), 0o644)

    def schedule(self, delay, duration):
        if type(delay) is not int or not 0 <= delay <= MAX_MINUTES or type(duration) is not int or not 1 <= duration <= MAX_MINUTES:
            raise RequestError(400, 'invalid_maintenance')
        if self.marker.exists() or self.load():
            raise RequestError(409, 'maintenance_already_planned')
        start = self.clock() + delay * MINUTE_MS
        window = Window(start, start + duration * MINUTE_MS)
        self.save(window)
        self.publish(window, False)

    def cancel(self, expected_start):
        if type(expected_start) is not int or not 0 <= expected_start <= 2**53 - 1:
            raise RequestError(400, 'invalid_maintenance')
        window = self.load()
        if expected_start != (window.starts_at_unix_ms if window else 0):
            raise RequestError(409, 'maintenance_conflict')
        (self.directory / PUBLIC_SCHEDULE).unlink(missing_ok=True)
        if self.marker.exists():
            self.reopen(self.marker)
        clear_schedule(self.directory)

    def execute(self, data):
        if data == {'action': 'status'}:
            return self.status()
        if not isinstance(data, dict):
            raise RequestError(400, 'invalid_maintenance')
        with self.operations_lock(self.root):
            if data.get('action') == 'schedule' and set(data) == {'action', 'delay_minutes', 'duration_minutes'}:
                self.schedule(data['delay_minutes'], data['duration_minutes'])
            elif data.get('action') == 'cancel' and set(data) == {'action', 'starts_at_unix_ms'}:
                self.cancel(data['starts_at_unix_ms'])
            else:
                raise RequestError(400, 'invalid_maintenance')
            return self.status()

    def tick(self):
        # Avoid taking the deployment lock every second on servers with no timed work.
        if not (self.directory / SCHEDULE_FILE).exists():
            return
        with self.operations_lock(self.root):
            window = self.load()
            if window is None:
                return
            now, active = self.clock(), self.marker.exists()
            if now >= window.ends_at_unix_ms:
                self.cancel(window.starts_at_unix_ms)
            elif not active and now < window.starts_at_unix_ms:
                self.publish(window, False)
            else:
                self.publish(window, True)
                if not active or not window.sockets_closed:
                    # Retry after a crash because the marker only blocks new requests.
                    self.close(self.marker)
                    self.save(replace(window, sockets_closed=True))
                (self.directory / PUBLIC_SCHEDULE).unlink(missing_ok=True)

    def run(self):
        while True:
            retry = 1
            try:
                self.tick()
            except OperationBusy:
                pass
            except (OSError, ValueError, RuntimeError, subprocess.SubprocessError):
                print('Escape maintenance transition deferred. The controller will retry.', flush=True)
                retry = 5
            time.sleep(retry)


class ControlHandler(socketserver.StreamRequestHandler):
    timeout = 2

    def handle(self):
        try:
            data = self.rfile.readline(MAX_RECEIPT + 1)
            if not data.endswith(b'\n') or len(data) > MAX_RECEIPT:
                raise RequestError(400, 'invalid_maintenance')
            try:
                payload = json.loads(data)
            except (ValueError, RecursionError) as error:
                raise RequestError(400, 'invalid_maintenance') from error
            status, body = 200, self.server.controller.execute(payload)
        except RequestError as error:
            status, body = error.status, {'ok': False, 'message': str(error)}
        except OperationBusy:
            status, body = 409, {'ok': False, 'message': 'maintenance_busy'}
        except (OSError, ValueError, RuntimeError, subprocess.SubprocessError):
            status, body = 503, {'ok': False, 'message': 'maintenance_unavailable'}
        try:
            self.wfile.write(json.dumps({'status': status, 'body': body}, separators=(',', ':')).encode() + b'\n')
        except OSError:
            pass


def main():
    if Path.cwd().resolve() != ROOT or ROOT.is_symlink():
        raise SystemExit('Run from the real /opt/escape directory on the active backend host.')
    directory = ROOT / SOCKET_DIRECTORY
    properties = directory.lstat()
    if not stat.S_ISDIR(properties.st_mode) or properties.st_uid != 0 or properties.st_gid != BRIDGE_GID or properties.st_mode & 0o027:
        raise SystemExit('The maintenance control directory must be private to root and the Escape bridge.')
    endpoint = directory / 'control.sock'
    try:
        if not stat.S_ISSOCK(endpoint.lstat().st_mode):
            raise SystemExit('The maintenance control path already exists and is not a Unix socket.')
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as existing:
            existing.settimeout(1)
            try:
                existing.connect(str(endpoint))
            except ConnectionRefusedError:
                endpoint.unlink()
            else:
                raise SystemExit('The maintenance controller is already listening.')
    except FileNotFoundError:
        pass
    controller = Controller()
    with socketserver.ThreadingUnixStreamServer(str(endpoint), ControlHandler) as server:
        os.chown(endpoint, 0, BRIDGE_GID)
        os.chmod(endpoint, 0o660)
        server.controller = controller
        threading.Thread(target=controller.run, daemon=True).start()
        server.serve_forever()


if __name__ == '__main__':
    main()
