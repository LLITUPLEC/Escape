"""Stage, verify and install Escape's private admin gateway on its VPS."""

import argparse
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import stat
import subprocess
import sys
import tarfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen


ROOT = Path("/opt/escape")
ORIGIN = "https://console.prokrust-play.ru"
COMPOSE = ("docker", "compose")
FILES = (
    "compose.yml", "nginx.conf.template", "escape-admin-headers.conf", "admin_bridge.py",
    "admin/index.html", "admin/admin.css", "admin/admin-client.js", "admin/admin-page.js",
    "admin/log/index.html", "admin/players/index.html", "admin/settings/index.html", "admin/settings-page.js",
    "admin/aura/index.html", "admin/aura/aura.css", "admin/aura/aura-model.js", "admin/aura/aura-page.js",
)
TEST = "test_admin_bridge.py"
SECRET = ROOT / "secrets/admin-bridge.json"
AUDIT = ROOT / "admin-audit"
PYTHON = "python:3.13-alpine@sha256:9ef1a599f863231c3d91e941389bfdc4a2d6070557243d54df1a4e57015b960e"


def run(*args):
    subprocess.run(args, cwd=ROOT, check=True)


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def baseline():
    return hashlib.sha256(json.dumps(
        {path: sha(ROOT / path) if (ROOT / path).is_file() else None for path in FILES}, sort_keys=True
    ).encode()).hexdigest()


def unpack(stage, digest):
    archive = stage / "candidate.tar.gz"
    if not digest or sha(archive) != digest:
        raise ValueError("Candidate hash mismatch")
    target = stage / "candidate"
    target.mkdir(mode=0o700, exist_ok=True)
    with tarfile.open(archive, "r:gz") as bundle:
        members = bundle.getmembers()
        if len(members) != len(FILES) + 1 or {m.name for m in members} != set((*FILES, TEST)):
            raise ValueError("Unexpected archive members")
        for entry in members:
            if not entry.isfile() or entry.size > 500000:
                raise ValueError("Unexpected archive member type or size")
            dest = target / entry.name
            dest.parent.mkdir(exist_ok=True, parents=True)
            if dest.is_symlink():
                raise ValueError("Refusing symlinks")
            with bundle.extractfile(entry) as src:
                dest.write_bytes(src.read())
    return target


def verify(candidate, stage):
    run(*COMPOSE, "--project-directory", str(ROOT), "-f", str(candidate / "compose.yml"), "config", "--quiet")
    run("docker", "run", "--rm", "--network", "none",
        "-v", f"{candidate}:/candidate:ro", "-w", "/candidate", PYTHON,
        "python", "-B", "-m", "unittest", "test_admin_bridge")
    proxy_ip = next(line.split("=", 1)[1] for line in (ROOT / ".env").read_text().splitlines()
                    if line.startswith("CADDY_PROXY_IP="))
    run("docker", "run", "--rm", "--network", "escape_default", "-e", f"CADDY_PROXY_IP={proxy_ip}",
        "-e", "NGINX_ENVSUBST_FILTER=^CADDY_PROXY_IP$",
        "-v", f"{candidate / 'nginx.conf.template'}:/etc/nginx/templates/default.conf.template:ro",
        "-v", f"{candidate / 'escape-admin-headers.conf'}:/etc/nginx/escape-admin-headers.conf:ro",
        "nginx:1.30.6-alpine", "nginx", "-t")
    print("PASS gateway candidate and " + stage.name, flush=True)


def replace(source, dest, mode=0o644):
    dest.parent.mkdir(exist_ok=True, parents=True)
    if dest.is_symlink():
        raise ValueError("Refusing symlinks")
    tmp = dest.with_name("." + dest.name + ".escape-admin-tmp")
    with tmp.open("xb") as handle:
        os.fchmod(handle.fileno(), mode)
        if dest == SECRET:
            os.fchown(handle.fileno(), 65532, 65532)
        handle.write(source.read_bytes())
    tmp.replace(dest)


def status(url):
    try:
        with urlopen(Request(url, headers={"Cache-Control": "no-cache"}), timeout=6) as response:
            return response.status
    except HTTPError as error:
        return error.code
    except (OSError, URLError):
        return 0


def smoke(settings=False):
    checks = {
        "http://127.0.0.1:27350/healthcheck": 200,
        "https://prokrust-play.ru/healthcheck": 200,
        ORIGIN + "/escape-admin/api/session": 401,
        ORIGIN + "/escape-admin/admin.css": 200,
    }
    if settings:
        checks[ORIGIN + "/escape-admin/settings/"] = 200
        checks[ORIGIN + "/escape-admin/settings-page.js"] = 200
        checks[ORIGIN + "/v2/console/status"] = 404
    for _ in range(12):
        if all(status(url) == code for url, code in checks.items()):
            return
        time.sleep(2)
    raise RuntimeError("Gateway failed to pass health checks")


def changed_files(candidate):
    return [name for name in FILES if not (ROOT / name).is_file() or sha(ROOT / name) != sha(candidate / name)]


def refresh_changes(candidate):
    changes = changed_files(candidate)
    if set(changes).intersection(("compose.yml", "escape-admin-headers.conf")):
        raise ValueError("An installed gateway refresh requires unchanged Compose and gateway headers")
    if not SECRET.is_file() or SECRET.is_symlink() or not AUDIT.is_dir() or AUDIT.is_symlink():
        raise ValueError("The installed admin gateway is missing its existing private state")
    return changes


def reload_gateway():
    proxy_ip = next(line.split("=", 1)[1] for line in (ROOT / ".env").read_text().splitlines()
                    if line.startswith("CADDY_PROXY_IP="))
    ipaddress.IPv4Address(proxy_ip)
    template = (ROOT / "nginx.conf.template").read_bytes()
    rendered = template.replace(b'${CADDY_PROXY_IP}', proxy_ip.encode("ascii"))
    # The in-use image binds the host template as an individual file. Stream
    # the new rendering into the live conf.d before a graceful reload.
    script = r"""
set -eu
target=/etc/nginx/conf.d/default.conf
candidate=$(mktemp /etc/nginx/conf.d/.escape-admin-new.XXXXXX)
backup=$(mktemp /etc/nginx/conf.d/.escape-admin-old.XXXXXX)
trap 'rm -f "$candidate" "$backup"' EXIT
cat >"$candidate"
cp "$target" "$backup"
mv "$candidate" "$target"
if ! nginx -t || ! nginx -s reload; then
    mv "$backup" "$target"
    nginx -t
    nginx -s reload
    exit 1
fi
"""
    subprocess.run((*COMPOSE, "exec", "-T", "api-gateway", "sh", "-c", script),
                   cwd=ROOT, input=rendered, check=True)


def refresh(stage, candidate, changes, probe):
    previous = stage / "rollback"
    previous.mkdir(mode=0o700)
    new_directories = []
    bridge_changed = "admin_bridge.py" in changes
    gateway_changed = "nginx.conf.template" in changes
    for name in changes:
        src = ROOT / name
        if src.is_symlink() or any(parent.is_symlink() for parent in src.parents if parent != ROOT):
            raise ValueError("Refusing symlinks")
        if src.is_file():
            backup = previous / name
            backup.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, backup)
    try:
        for name in changes:
            dest = ROOT / name
            if not dest.parent.is_dir():
                dest.parent.mkdir(mode=0o755)
                dest.parent.chmod(0o755)
                new_directories.append(dest.parent)
            replace(candidate / name, dest)
        if bridge_changed:
            run(*COMPOSE, "up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "50", "admin-bridge")
        if gateway_changed:
            reload_gateway()
        smoke(settings=True)
        if probe:
            run(sys.executable, str(probe))
        if changed_files(candidate):
            raise RuntimeError("Installed admin assets differ from the verified package")
    except Exception:
        for name in changes:
            dest = ROOT / name
            backup = previous / name
            if backup.is_file():
                replace(backup, dest, mode=stat.S_IMODE(backup.stat().st_mode))
            elif dest.is_file():
                dest.unlink()
        for directory in reversed(new_directories):
            directory.rmdir()
        if bridge_changed:
            run(*COMPOSE, "up", "-d", "--no-deps", "--force-recreate", "--wait", "--wait-timeout", "50", "admin-bridge")
        if gateway_changed:
            reload_gateway()
        smoke()
        print("PASS previous admin gateway restored", flush=True)
        raise
    print("PASS admin gateway refresh", flush=True)


def install(stage, candidate):
    before = stage / "rollback"
    before.mkdir(mode=0o700)
    public_dirs = tuple(ROOT / name for name in ("admin", "admin/aura", "admin/log", "admin/players", "admin/settings"))
    old_modes = {path: stat.S_IMODE(path.stat().st_mode) for path in public_dirs if path.is_dir()}
    for name in (*FILES, "secrets/admin-bridge.json"):
        source = ROOT / name
        if source.exists():
            destination = before / name
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, destination)
    source = stage / "telegram.secret"
    token = source.read_text(encoding="utf-8-sig").strip()
    if not re.fullmatch(r"\d{5,}:[A-Za-z0-9_-]{25,}", token):
        raise ValueError("Telegram credential format mismatch")
    full = json.loads((ROOT / "secrets/server.yml").read_text())
    previous = json.loads(SECRET.read_text()) if SECRET.exists() else {}
    prepared = stage / ".admin-prepared.json"
    prepared.write_text(json.dumps({
        "console_username": full["console"]["username"], "runtime_http_key": full["runtime"]["http_key"],
        "telegram_token": token, "webhook_secret": previous.get("webhook_secret", secrets.token_urlsafe(43)),
    }))
    AUDIT.mkdir(mode=0o700, exist_ok=True)
    os.chown(AUDIT, 65532, 65532)
    try:
        for path in public_dirs:
            path.mkdir(mode=0o755, exist_ok=True)
            path.chmod(0o755)
        for name in FILES:
            replace(candidate / name, ROOT / name)
        replace(prepared, SECRET, mode=0o400)
        run(*COMPOSE, "up", "-d", "--no-deps", "--wait", "--wait-timeout", "50", "admin-bridge")
        run(*COMPOSE, "up", "-d", "--no-deps", "--force-recreate", "api-gateway")
        smoke()
    except Exception:
        subprocess.run((*COMPOSE, "rm", "-s", "-f", "admin-bridge"), cwd=ROOT, check=False)
        for name in (*FILES, "secrets/admin-bridge.json"):
            dest = ROOT / name
            if (before / name).is_file():
                replace(before / name, dest, mode=0o400 if dest == SECRET else 0o644)
            elif dest.is_file():
                dest.unlink()
        for path, mode in old_modes.items():
            path.chmod(mode)
        run(*COMPOSE, "up", "-d", "--no-deps", "--force-recreate", "api-gateway")
        raise
    finally:
        prepared.unlink(missing_ok=True)
        source.unlink(missing_ok=True)
    print("PASS admin bridge and public API deployed", flush=True)


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("stage", type=Path)
    cli.add_argument("--sha256", required=True)
    cli.add_argument("--apply", action="store_true")
    cli.add_argument("--expected-baseline")
    cli.add_argument("--refresh-installed", action="store_true")
    cli.add_argument("--probe-sha256", help="Pin the read-only HTTPS smoke script in the staging directory")
    args = cli.parse_args()
    os.umask(0o077)
    stage = args.stage.resolve(strict=True)
    if stage.parent != ROOT or not re.fullmatch(r"release[0-9]+-admin-stage(?:-[a-z0-9]+-[0-9a-f]{8})?", stage.name):
        raise ValueError("Stage must be an Escape release stage")
    current = baseline()
    if args.apply and args.expected_baseline != current:
        raise ValueError("Production baseline changed; run the read-only preflight again")
    candidate = unpack(stage, args.sha256)
    verify(candidate, stage)
    changes = refresh_changes(candidate) if args.refresh_installed else ()
    probe = None
    if args.probe_sha256:
        probe = stage / "admin_bridge_smoke.py"
        if not args.refresh_installed or probe.is_symlink() or sha(probe) != args.probe_sha256:
            raise ValueError("HTTPS smoke script hash mismatch")
    if args.refresh_installed:
        print("changes=" + json.dumps(changes), flush=True)
    print("baseline=" + current, flush=True)
    if args.apply:
        if args.refresh_installed:
            refresh(stage, candidate, changes, probe)
        else:
            install(stage, candidate)


if __name__ == "__main__":
    main()
