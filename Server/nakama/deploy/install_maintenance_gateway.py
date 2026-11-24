"""Install the Escape gateway maintenance routes without replacing other service configuration."""
import argparse
from datetime import datetime, timezone
from difflib import unified_diff
import hashlib
import os
from pathlib import Path
import stat
import subprocess
from tempfile import NamedTemporaryFile

from maintenance_mode import GATEWAY_URL, PUBLIC_URL, ROOT, lock, marker, request, verify_operator, wait_verified


COMPOSE = ('docker', 'compose', '-p', 'escape')


def insert(source, anchor, replacement):
    if source.count(anchor) != 1:
        raise RuntimeError('An expected Escape gateway anchor is missing or ambiguous: ' + anchor.strip())
    return source.replace(anchor, replacement, 1)


def candidates(config, template):
    if any(mark in config for mark in ('/escape-maintenance', '"127.0.0.1:27354:8082"')) or \
            any(mark in template for mark in ('escape_maintenance_marker', '/escape-status', 'listen 8082;')):
        raise RuntimeError('Escape gateway already has maintenance declarations. Review the installed configuration.')
    mount = '      - ./admin:/usr/share/nginx/html/escape-admin:ro\n'
    config = insert(config, mount, mount + '      - ./maintenance:/escape-maintenance:ro\n')
    admin_port = '      - "127.0.0.1:27352:8081"\n'
    config = insert(config, admin_port, admin_port + '      - "127.0.0.1:27354:8082"\n')

    anchor = '# Empty map keys are not counted.'
    template = insert(template, anchor, '''# Port 8082 is mapped only to host loopback for release health checks.
map $server_port $escape_maintenance_marker {
    8080 /escape-maintenance/enabled;
    default '';
}

''' + anchor)
    listener = '    listen 8080;\n'
    template = insert(template, listener, listener + '    listen 8082;\n')
    rate_limit = '    error_page 429 = @escape_rate_limited;\n'
    template = insert(template, rate_limit, rate_limit + '''    error_page 418 = @escape_maintenance;

    location = /escape-status {
        default_type application/json;
        add_header Cache-Control no-store always;
        if (-f /escape-maintenance/enabled) { return 200 '{"schema":1,"maintenance":true}'; }
        return 200 '{"schema":1,"maintenance":false}';
    }
''')
    for route in ('    location = /ws {\n', '    location / {\n        if ($http_upgrade'):
        header, contents = route.split('\n', 1)
        template = insert(template, route, header + '\n        if (-f $escape_maintenance_marker) { return 418; }\n' + contents)
    rejection = '    location @escape_rate_limited {\n'
    template = insert(template, rejection, '''    location @escape_maintenance {
        default_type application/json;
        add_header Cache-Control no-store always;
        add_header Retry-After 30 always;
        return 503 '{"code":14,"message":"server_maintenance"}';
    }
''' + rejection)
    return config, template


def atomic_write(path, contents):
    with NamedTemporaryFile(dir=path.parent, delete=False) as output:
        temporary = Path(output.name)
        try:
            previous = path.stat()
            os.fchown(output.fileno(), previous.st_uid, previous.st_gid)
            os.fchmod(output.fileno(), stat.S_IMODE(previous.st_mode))
            output.write(contents)
            output.flush()
            os.fsync(output.fileno())
            os.replace(temporary, path)
        finally:
            temporary.unlink(missing_ok=True)


def compose(*options):
    subprocess.run((*COMPOSE, *options), cwd=ROOT, check=True, timeout=120)


def install(paths, before, after):
    directory = ROOT / 'maintenance'
    if directory.is_symlink():
        raise RuntimeError('Escape maintenance directory is a symlink')
    if not directory.exists():
        directory.mkdir(mode=0o755)
        directory.chmod(0o755)
    with lock():
        if marker().exists():
            raise RuntimeError('Finish active Escape maintenance before installing gateway configuration')
        if any(path.is_symlink() or path.read_bytes() != original for path, original in zip(paths, before)):
            raise RuntimeError('Escape gateway configuration drifted before installation')
        backups = ROOT / 'backups'
        backups.mkdir(mode=0o700, exist_ok=True)
        if backups.is_symlink():
            raise RuntimeError('Escape backups directory is a symlink')
        stamp = datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%S%fZ')
        backup = backups / ('maintenance-gateway-before-' + stamp)
        backup.mkdir(mode=0o700)
        for path, original in zip(paths, before):
            (backup / path.name).write_bytes(original)
        written = []
        restarting = False
        try:
            for path, updated in zip(paths, after):
                atomic_write(path, updated)
                written.append(path)
            compose('config', '--quiet')
            compose('run', '--rm', '--no-deps', '-T', 'api-gateway', 'nginx', '-t')
            restarting = True
            compose('up', '-d', '--no-deps', '--force-recreate', 'api-gateway')
            wait_verified(False, require_ready=True)
            verify_operator()
        except BaseException:
            for path, original, updated in zip(paths, before, after):
                if path in written:
                    if path.is_symlink() or path.read_bytes() != updated:
                        raise RuntimeError('Escape gateway changed concurrently. Previous configuration: ' + str(backup))
                    atomic_write(path, original)
            if restarting:
                compose('up', '-d', '--no-deps', '--force-recreate', 'api-gateway')
                if any(request(base + '/healthcheck')[0] != 200 for base in (GATEWAY_URL, PUBLIC_URL)):
                    raise RuntimeError('Previous Escape gateway restored, but its health is unverified: ' + str(backup))
            print('Previous Escape gateway files restored from ' + str(backup), flush=True)
            raise
        print('Escape maintenance installed disabled. Previous gateway files: ' + str(backup), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--apply', action='store_true')
    parser.add_argument('--expected-compose-sha256')
    parser.add_argument('--expected-nginx-sha256')
    args = parser.parse_args()
    if Path.cwd().resolve() != ROOT or ROOT.is_symlink():
        parser.exit(1, 'Run from the real /opt/escape directory on the active backend host.\n')
    paths = (ROOT / 'compose.yml', ROOT / 'nginx.conf.template')
    if any(path.is_symlink() or not path.is_file() for path in paths):
        parser.exit(1, 'The current Escape Compose and Nginx template are required.\n')
    before = tuple(path.read_bytes() for path in paths)
    digests = tuple(hashlib.sha256(contents).hexdigest() for contents in before)
    requested = args.expected_compose_sha256, args.expected_nginx_sha256
    if args.apply and requested != digests:
        parser.exit(1, 'Both SHA-256 pins from the current preflight must match before applying.\n')
    after = tuple(contents.encode('utf-8') for contents in candidates(*(b.decode('utf-8') for b in before)))
    for path, original, updated, digest in zip(paths, before, after, digests):
        print(path.name + '_sha256=' + digest, flush=True)
        diff = unified_diff(original.decode().splitlines(keepends=True), updated.decode().splitlines(keepends=True),
                            fromfile=path.name, tofile=path.name + '.maintenance')
        print(''.join(diff), end='', flush=True)
    if args.apply:
        install(paths, before, after)


if __name__ == '__main__':
    main()
