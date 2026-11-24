"""Run Escape's persistent local Go server using the default local Docker engine."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[3]
NAKAMA = ROOT / "Server/nakama"
DEPLOY = NAKAMA / "deploy"
LOCAL = ROOT / ".cache/escape-go-local"
PROJECT = "escape-go-local"


def package_modules(docker, env):
    plugin = NAKAMA / "go-classic"
    recipe = NAKAMA / "tests/multiclient/Dockerfile.classic-plugin"
    lua = sorted((NAKAMA / "modules").glob("*.lua")) + [LOCAL / "runtime/zz_escape_seed.lua"]
    digest = hashlib.sha256()
    for path in [*lua, recipe, plugin / "go.mod", plugin / "go.sum", *sorted(plugin.rglob("*.go"))]:
        digest.update(path.relative_to(ROOT).as_posix().encode() + b"\0" + hashlib.sha256(path.read_bytes()).digest())
    runtime = LOCAL / ("modules-" + digest.hexdigest()[:20])
    if not (runtime / "escape_classic.so").is_file():
        with TemporaryDirectory(dir=LOCAL) as directory:
            bundle = Path(directory) / "modules"
            bundle.mkdir()
            for source in lua:
                shutil.copy2(source, bundle / source.name)
            # Export the checked Linux .so beside the Lua modules. The base
            # Compose bind would hide a plugin installed only in the image.
            subprocess.run(docker + ["build", "-f", str(recipe), "--output",
                                     f"type=local,dest={bundle}", str(plugin)], env=env, check=True)
            if not (bundle / "escape_classic.so").is_file():
                raise RuntimeError("Missing Linux plugin from the pinned build")
            bundle.rename(runtime)
    return runtime


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("up", "stop"))
    args = parser.parse_args()
    os.umask(0o077)
    docker = ["docker", "--context", "default"]
    # The standard context selects the local Docker socket; ignore ambient remote hosts.
    env = {k: v for k, v in os.environ.items() if k.upper() not in {
        "DOCKER_HOST", "DOCKER_CONTEXT", "POSTGRES_PASSWORD", "CADDY_PROXY_IP"}}
    compose = docker + ["compose", "-p", PROJECT, "--project-directory", str(LOCAL),
                        "--env-file", str(LOCAL / ".env"), "-f", str(DEPLOY / "compose.yml"),
                        "-f", str(DEPLOY / "compose.go-local.yml")]
    if args.action == "stop":
        subprocess.run(compose + ["stop"], env=env, check=True)
        return
    LOCAL.mkdir(parents=True, exist_ok=True)
    config = LOCAL / "secrets/server.yml"
    if config.exists() != (LOCAL / ".env").exists():
        raise SystemExit(f"Incomplete local credentials. Restore the matching .env and secrets/server.yml in {LOCAL}")
    if not config.exists():
        volumes = subprocess.check_output(docker + ["volume", "ls", "--format", "{{.Name}}"], env=env, text=True)
        if PROJECT + "_postgres-data" in volumes.splitlines():
            raise SystemExit(f"The local database already exists. Restore its credentials in {LOCAL}")
        key = LOCAL / "client-key"
        if not key.exists():
            key.write_text(secrets.token_hex(32), encoding="ascii")
        init = LOCAL / "init_config.py"
        shutil.copy2(DEPLOY / init.name, init)
        subprocess.run([sys.executable, "-B", str(init), "--client-key-file", str(key),
                        "--catalog-dir", str(NAKAMA / "data"), "--caddy-proxy-ip", "192.0.2.1"], check=True)
    settings = json.loads(config.read_text(encoding="utf8"))
    current = settings["runtime"].get("env", [])
    flags = [flag for flag in current if not flag.startswith("ESCAPE_DUEL_GO=")] + ["ESCAPE_DUEL_GO=1"]
    if current != flags:
        settings["runtime"]["env"] = flags
        with TemporaryDirectory(dir=config.parent) as directory:
            replacement = Path(directory) / "server.yml"
            replacement.write_text(json.dumps(settings, indent=2) + "\n", encoding="utf8")
            os.replace(replacement, config)
    env["ESCAPE_LOCAL_RUNTIME_DIR"] = str(package_modules(docker, env))
    for name in ("nginx.conf.template", "escape-admin-headers.conf"):
        shutil.copy2(DEPLOY / name, LOCAL / name)
    for name in ("admin", "maintenance"):
        (LOCAL / name).mkdir(exist_ok=True)
    # Health/load defaults and the persistent database come from the base stack.
    subprocess.run(compose + ["up", "-d", "--wait", "api-gateway"], env=env, check=True)
    subprocess.run([sys.executable, "-B", str(NAKAMA / "tools/storage_admin.py"), "--config", str(config),
                    "--url", "http://127.0.0.1:27351", "seed-defaults", "--catalog-dir", str(NAKAMA / "data")], check=True)
    print(f"Local game API http://127.0.0.1:27350. Client key is in {LOCAL / 'client-key'}")


if __name__ == "__main__":
    main()
