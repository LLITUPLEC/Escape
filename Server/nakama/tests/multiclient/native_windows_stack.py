"""Run an isolated command against the Windows builds of Escape's backend.

Pass the directory holding the extracted Nakama 3.37.0, PostgreSQL 16.15 and
Nginx 1.30.6 vendor packages as --vendor. The game API and Escape admin use
Nginx on 127.0.0.1:28350 and :28360. The fixture Console binds :28351 directly.
A command after -- can use {config}
for the generated private configuration. With no command, only check startup.
Use --serve to keep the local game running until Ctrl+C.
"""

from contextlib import ExitStack
import argparse
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import sys
from tempfile import TemporaryDirectory
from threading import Thread
import time
from urllib.request import ProxyHandler, build_opener


ROOT = Path(__file__).resolve().parents[4]
NAKAMA = ROOT / "Server/nakama"
QA_ROOT = ROOT / ".cache/qa/native-session-stack"
HOST = "127.0.0.1"
PG_PORT = 28432
API_PORT, ADMIN_PORT = 28350, 28360
NAKAMA_PORT, NAKAMA_CONSOLE_PORT, ADMIN_BRIDGE_PORT = 28353, 28351, 28355
OPERATOR_PORT = 28354
DB_USER = DB_NAME = "escape_test"
HTTP = build_opener(ProxyHandler({}))


def run_logged(args, logfile, **kwargs):
    with logfile.open("ab") as log:
        result = subprocess.run(args, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                                creationflags=subprocess.CREATE_NO_WINDOW, timeout=90, **kwargs)
    if result.returncode:
        raise RuntimeError(f"{Path(args[0]).name} exited {result.returncode}; see {logfile}")


def start(args, logfile, **kwargs):
    with logfile.open("ab") as log:
        return subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                                creationflags=subprocess.CREATE_NO_WINDOW, **kwargs)


def stop(process):
    if process.poll() is None:
        process.terminate()
        process.wait(timeout=10)


def check_ports():
    for port in (PG_PORT, API_PORT, ADMIN_PORT, NAKAMA_PORT, NAKAMA_PORT - 1,
                 NAKAMA_CONSOLE_PORT, NAKAMA_CONSOLE_PORT - 3, ADMIN_BRIDGE_PORT, OPERATOR_PORT):
        with socket.socket() as sock:
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            sock.bind((HOST, port))


def wait_ready(process, ready, description):
    # Prewarmed Lua shards can take ~50s under the fixture CPU quota.
    # This window is before the measured workload starts.
    deadline = time.monotonic() + (120 if description == "Nakama" else 60)
    while time.monotonic() < deadline and process.poll() is None:
        try:
            if ready():
                return
        except OSError:
            pass
        time.sleep(.3)
    raise RuntimeError(f"{description} is unavailable. Check local logs.")


def check_http(port, path):
    with HTTP.open(f"http://{HOST}:{port}{path}", timeout=1) as response:
        return response.status == 200


def require_version(path, argument, expected):
    result = subprocess.run([path, argument], capture_output=True, text=True, check=True, timeout=10,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    if expected not in result.stdout + result.stderr:
        raise RuntimeError(f"{path.name} must be {expected}")


def write_nakama_config(root, log, environment, console_mfa=False):
    deploy = NAKAMA / "deploy"
    shutil.copy2(deploy / "init_config.py", root)
    shutil.copytree(NAKAMA / "modules", root / "runtime", ignore=shutil.ignore_patterns("*.md"))
    key_file = root / "fixture-key"
    key_file.write_text(secrets.token_hex(32), encoding="ascii")
    init = [sys.executable, "-B", root / "init_config.py", "--client-key-file", key_file,
            "--catalog-dir", NAKAMA / "data", "--caddy-proxy-ip", "192.0.2.1"]
    if console_mfa:
        init.append("--require-console-mfa")
    run_logged(init, log, env=environment)
    path = root / "secrets/server.yml"
    config = json.loads(path.read_text(encoding="utf-8"))
    password = secrets.token_hex(32)
    config.update(name="escape-test", data_dir=(root / "runtime-data").as_posix(), logger={"level": "WARN"})
    config["database"]["address"] = [f"{DB_USER}:{password}@{HOST}:{PG_PORT}/{DB_NAME}?sslmode=disable"]
    config["socket"].update(address=HOST, port=NAKAMA_PORT)
    config["console"].update(address=HOST, port=NAKAMA_CONSOLE_PORT, username="test-admin")
    config["runtime"].update(path=(root / "runtime").as_posix(), lua_min_count=4, lua_max_count=16)
    (root / "runtime-data").mkdir()
    path.write_text(json.dumps(config), encoding="utf-8")
    return path, config, password


def write_nginx_config(root):
    prefix = root / "nginx"
    (prefix / "conf").mkdir(parents=True)
    (prefix / "logs").mkdir()
    (prefix / "temp").mkdir()
    deploy = NAKAMA / "deploy"
    maintenance = root / "maintenance"
    maintenance.mkdir()
    shutil.copy2(deploy / "escape-admin-headers.conf", prefix / "conf")
    shutil.copytree(NAKAMA / "admin", prefix / "html/escape-admin")
    template = (deploy / "nginx.conf.template").read_text(encoding="utf-8")
    paths = {
        "${CADDY_PROXY_IP}": "192.0.2.1",
        "resolver 127.0.0.11 valid=10s ipv6=off;\n": "",
        "nakama:7350 resolve": f"{HOST}:{NAKAMA_PORT}",
        "admin-bridge:8090 resolve": f"{HOST}:{ADMIN_BRIDGE_PORT}",
        "listen 8080;": f"listen {HOST}:{API_PORT};",
        "listen 8081;": f"listen {HOST}:{ADMIN_PORT};",
        "listen 8082;": f"listen {HOST}:{OPERATOR_PORT};",
        "    8080 /escape-maintenance/enabled;": f"    {API_PORT} /escape-maintenance/enabled;",
        "/var/log/nginx/access.log": "logs/access.log",
        "/dev/stderr": "logs/error.log",
        "include /etc/nginx/escape-admin-headers.conf": "include escape-admin-headers.conf",
        "root /usr/share/nginx/html;": "root html;",
    }
    for before, after in paths.items():
        if before not in template:
            raise RuntimeError(f"Nginx fixture substitution is out of date for {before!r}")
        template = template.replace(before, after)
    template = template.replace("/escape-maintenance/enabled", f'"{(maintenance / "enabled").as_posix()}"')
    template = template.replace("root /escape-maintenance;", f'root "{maintenance.as_posix()}";')
    for binding in (f"listen {HOST}:{API_PORT};", f"listen {HOST}:{ADMIN_PORT};", f"listen {HOST}:{OPERATOR_PORT};"):
        if template.count(binding) != 1:
            raise RuntimeError("Nginx fixture must bind the expected loopback listeners")
    if template.count("listen ") != 3:
        raise RuntimeError("Unexpected extra listener in Nginx fixture")
    (prefix / "conf/escape.conf").write_text(template, encoding="utf-8")
    (prefix / "conf/nginx.conf").write_text(
        "daemon off;\nmaster_process off;\nworker_processes 1;\npid logs/nginx.pid;\n"
        "error_log logs/bootstrap.log error;\nevents { worker_connections 256; }\n"
        "http {\n  client_body_temp_path temp/client;\n  proxy_temp_path temp/proxy;\n"
        "  fastcgi_temp_path temp/fastcgi;\n  uwsgi_temp_path temp/uwsgi;\n  scgi_temp_path temp/scgi;\n"
        "  include escape.conf;\n}\n", encoding="ascii")
    return prefix


def start_bridge(stack, root, config):
    sys.path.insert(0, str(NAKAMA / "deploy"))
    from admin_bridge import Audit, Handler, State, ThreadingHTTPServer, request

    def upstream(host, port, method, path, body, headers):
        if host != "nakama":
            raise RuntimeError("Unexpected fixture upstream")
        mapped_port = {7350: NAKAMA_PORT, 7351: NAKAMA_CONSOLE_PORT}[port]
        return request(HOST, mapped_port, method, path, body, headers)

    server = stack.enter_context(ThreadingHTTPServer((HOST, ADMIN_BRIDGE_PORT), Handler))
    # Audit remains available locally. Its outbound Telegram delivery worker
    # is intentionally absent from this disposable fixture.
    audit = Audit(root / "admin-audit.sqlite3", "isolated-not-configured")
    server.state = State(f"http://{HOST}:{ADMIN_PORT}", NAKAMA / "admin", {
        "console_username": config["console"]["username"],
        "runtime_http_key": config["runtime"]["http_key"],
        "webhook_secret": secrets.token_hex(32),
    }, audit, upstream)
    thread = Thread(target=server.serve_forever, daemon=True)
    thread.start()
    stack.callback(server.shutdown)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--vendor", type=Path, default=QA_ROOT / "vendor")
    parser.add_argument("--qa-nakama", type=Path,
                        help="Run a verified local Escape Nakama with Go rooms at 6 Hz by default")
    parser.add_argument("--serve", action="store_true", help="Serve the local game until Ctrl+C")
    parser.add_argument("--console-mfa", action="store_true")
    parser.add_argument("--arena-restart", action="store_true",
                        help="Restart only this fixture's Nakama during a real tournament match")
    parser.add_argument("--mine-turn-restart", action="store_true",
                        help="Restart only this fixture's Nakama after an acknowledged mine move")
    parser.add_argument("--match-capacity", type=int, choices=range(1,251),
                        help="Set the room admission budget only in this disposable runtime")
    parser.add_argument("--classic-tick-rate", type=int, choices=(3, 6), default=6,
                        help="Scheduler frequency for human Classic PvP on escape-test")
    parser.add_argument("--profile-classic", action="store_true",
                        help="Instrument the fixture's private Lua copy for per-turn measurements")
    engine = parser.add_mutually_exclusive_group()
    engine.add_argument("--classic-go", action="store_true",
                        help="Exercise the Go Classic resolver registered by the local QA server")
    engine.add_argument("--duel-go", action="store_true",
                        help="Route real-time duels to the local Go room at 6 Hz")
    engine.add_argument("--lua", action="store_true",
                        help="Select the Lua backend explicitly for reference comparisons")
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    legacy_duel_profile = args.duel_go
    if args.serve and (args.command or args.arena_restart or args.mine_turn_restart):
        parser.error("--serve runs a foreground server; choose a separate invocation for commands or restart probes")
    if args.qa_nakama and not args.classic_go and not args.lua:
        args.duel_go = True
    if (args.classic_go or args.duel_go) and not args.qa_nakama:
        parser.error("Go modes require --qa-nakama with the trusted Go initializer")
    if args.duel_go and args.classic_tick_rate != 6:
        parser.error("Go duels require 6 Hz; use --lua or --classic-go for a historical 3 Hz comparison")
    if os.name != "nt":
        parser.error("Use the native Windows tools for this runner")
    vendor = args.vendor.resolve(strict=True)
    if args.qa_nakama:
        from build_classic_qa_nakama import verified_binary
        nakama = verified_binary(args.qa_nakama)
    else:
        nakama, = vendor.glob("nakama/**/nakama.exe")
    nginx = vendor / "nginx-1.30.6/nginx.exe"
    pg = vendor / "pgsql/bin"
    require_version(nakama, "--version", "3.37.0+")
    require_version(nginx, "-v", "nginx/1.30.6")
    require_version(pg / "postgres.exe", "--version", "(PostgreSQL) 16.15")
    check_ports()
    QA_ROOT.mkdir(parents=True, exist_ok=True)
    log = QA_ROOT / f"native-{time.time_ns()}.log"
    windows_environment = {"SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "PATH", "PATHEXT", "COMSPEC",
                           "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "TEMP", "TMP"}
    environment = {key: value for key, value in os.environ.items() if key.upper() in windows_environment}
    environment.update(NAKAMA_TELEMETRY="0", PYTHONDONTWRITEBYTECODE="1")
    with TemporaryDirectory(prefix="fixture-", dir=QA_ROOT, ignore_cleanup_errors=True) as directory, ExitStack() as stack:
        root = Path(directory)
        config, settings, password = write_nakama_config(root, log, environment, args.console_mfa)
        settings["runtime"].setdefault("env", []).append(f"ESCAPE_CLASSIC_TICK_RATE={args.classic_tick_rate}")
        if args.classic_go:
            settings["runtime"]["env"].append("ESCAPE_LOCAL_CLASSIC_GO=1")
        if args.duel_go:
            settings["runtime"]["env"].append("ESCAPE_LOCAL_DUEL_GO=1" if legacy_duel_profile else "ESCAPE_DUEL_GO=1")
            if args.mine_turn_restart:
                from mine_turn_restart_native import instrument_native_mine
                instrument_native_mine(root / "runtime")
        if args.profile_classic:
            from classic_turn_probe import instrument_lua
            profile_sources = instrument_lua(root / "runtime")
            log.with_suffix(".turn-probe.json").write_text(json.dumps(profile_sources), encoding="ascii")
            settings["runtime"]["env"].append("ESCAPE_LOCAL_TURN_PROFILE=1")
        if args.match_capacity is not None:
            prefix = "ESCAPE_MATCH_CAPACITY="
            env = [v for v in settings["runtime"].get("env", []) if not v.startswith(prefix)]
            settings["runtime"]["env"] = env + [prefix + str(args.match_capacity)]
            if args.match_capacity > 64:
                settings["runtime"]["env"].append("ESCAPE_LOCAL_CAPACITY_BENCH=1")
        config.write_text(json.dumps(settings), encoding="utf-8")
        pgdata, pwfile = root / "postgres-data", root / "postgres-password"
        pwfile.write_text(password + "\n", encoding="ascii")
        run_logged([pg / "initdb.exe", "-D", pgdata, "-U", DB_USER, "--auth=scram-sha-256",
                    "--pwfile", pwfile, "--no-locale", "--encoding=UTF8", "--no-sync"], log, env=environment)
        pwfile.unlink()
        def stop_postgres():
            lock = pgdata / "postmaster.pid"
            if lock.is_file():
                lines = lock.read_text(encoding="ascii").splitlines()
                if len(lines) < 2 or Path(lines[1]).resolve() != pgdata:
                    raise RuntimeError("Refusing to stop a PostgreSQL instance outside the fixture")
                run_logged([pg / "pg_ctl.exe", "stop", "-D", pgdata, "-m", "fast", "-w", "-t", "12"],
                           log, env=environment)
        stack.callback(stop_postgres)
        postgres_log = log.with_suffix(".postgres.log")
        run_logged([pg / "pg_ctl.exe", "start", "-D", pgdata, "-l", postgres_log, "-w", "-t", "25", "-o",
                    f"-h {HOST} -p {PG_PORT} -c shared_buffers=32MB"], log, env=environment)
        run_logged([pg / "createdb.exe", "-h", HOST, "-p", str(PG_PORT), "-U", DB_USER, DB_NAME], log,
                   env={**environment, "PGPASSWORD": password})
        run_logged([nakama, "check", "--runtime.path", root / "runtime"], log, cwd=root, env=environment)
        run_logged([nakama, "migrate", "up", "--config", config], log, cwd=root, env=environment)
        nakama_process = start([nakama, "--config", config], log, cwd=root, env=environment)
        stack.callback(stop, nakama_process)
        wait_ready(nakama_process, lambda: check_http(NAKAMA_PORT, "/healthcheck"), "Nakama")
        if not args.console_mfa:
            run_logged([sys.executable, "-B", NAKAMA / "tools/storage_admin.py", "--url",
                        f"http://{HOST}:{NAKAMA_CONSOLE_PORT}", "--config", config, "seed-defaults",
                        "--catalog-dir", NAKAMA / "data"], log, cwd=root, env=environment)
        start_bridge(stack, root, settings)
        prefix = write_nginx_config(root)
        nginx_args = [nginx, "-p", prefix.as_posix() + "/", "-c", "conf/nginx.conf"]
        run_logged(nginx_args + ["-t"], log, cwd=prefix, env=environment)
        gateway = start(nginx_args, log, cwd=prefix, env=environment)
        stack.callback(stop, gateway)
        wait_ready(gateway, lambda: check_http(API_PORT, "/healthcheck"), "Nginx API gateway")
        wait_ready(gateway, lambda: check_http(ADMIN_PORT, "/escape-admin/players/"), "Nginx admin gateway")
        print(f"Disposable PostgreSQL 16.15, Nakama 3.37.0 and Nginx 1.30.6 ready on {HOST}:{API_PORT}/{ADMIN_PORT}", flush=True)
        if args.serve:
            print(f"Private local config: {config}. Press Ctrl+C to stop the disposable stack.", flush=True)
            try:
                while nakama_process.poll() is None and gateway.poll() is None:
                    time.sleep(1)
            except KeyboardInterrupt:
                return 0
            raise RuntimeError("The local Nakama or Nginx process exited")
        if args.arena_restart or args.mine_turn_restart:
            check_mine_engine = args.duel_go and args.mine_turn_restart
            restart_offset = 0
            def restart_nakama():
                nonlocal restart_offset
                stop(nakama_process)
                if check_mine_engine:
                    verify_native_moves(log, 0)
                    restart_offset = log.stat().st_size
                replacement = start([nakama, "--config", config], log, cwd=root, env=environment)
                stack.callback(stop, replacement)
                wait_ready(replacement, lambda: check_http(API_PORT, "/healthcheck"), "Restarted isolated Nakama")

            if args.mine_turn_restart:
                from mine_turn_restart_native import verify_native_moves, verify_replay
            else:
                from arena_restart_native import verify_replay
            verify_replay(config, restart_nakama)
            if check_mine_engine:
                verify_native_moves(log, restart_offset, require_bot=True)
                print("PASS Go processed mine turns across the Nakama restart and chose the bot's moves", flush=True)
            return 0
        command = args.command[1:] if args.command[:1] == ["--"] else args.command
        if not command:
            return 0
        command = [str(config) if part == "{config}" else part for part in command]
        return subprocess.run(command, env=environment, cwd=ROOT).returncode


if __name__ == "__main__":
    raise SystemExit(main())
