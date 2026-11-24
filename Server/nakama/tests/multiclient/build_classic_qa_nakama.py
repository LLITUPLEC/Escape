"""Build Nakama 3.37.0 with the Classic plugin initializer linked into a local Windows test binary.

Windows cannot open Go .so plugins. This build calls the same initializer with the
real Nakama context, DB, module and registrar. Use the SAME executable in both
arms. Only registration is wired at build time. Match callbacks use upstream
Nakama. Download the pinned upstream archives with --download on the first run.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
from urllib.request import urlopen
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[4]
QA = ROOT / ".cache/qa"
TOOLS = QA / "classic-go-toolchain"
OUTPUT = QA / "classic-go-nakama"
MODULE = ROOT / "Server/nakama/go-classic"
MODULE_PATH = "escape.local/nakama-classic"
NAKAMA_VERSION = "3.37.0"
GO_VERSION = "1.25.5"
UPSTREAM = TOOLS / ("nakama-" + NAKAMA_VERSION)
GO = TOOLS / "go/bin/go.exe"
GO_ARCHIVE = ("go1.25.5.windows-amd64.zip", "https://dl.google.com/go/go1.25.5.windows-amd64.zip",
              "ae756cce1cb80c819b4fe01b0353807178f532211b47f72d7fa77949de054ebb")
SOURCE_ARCHIVE = ("nakama-v3.37.0-source.zip", "https://codeload.github.com/heroiclabs/nakama/zip/refs/tags/v3.37.0",
                  "4c0082709198dc5156c2cb9fdd24e9cba6b74c7e70e8108ee4f428f7eb116de1")


def checksum(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def prepare_archive(spec, download):
    name, url, expected = spec
    path = QA / name
    if not path.is_file() and download:
        from shutil import copyfileobj
        with urlopen(url, timeout=120) as source, path.with_suffix(".part").open("wb") as destination:
            copyfileobj(source, destination)
        if checksum(path.with_suffix(".part")) != expected:
            raise ValueError(f"Unexpected checksum for {name}")
        path.with_suffix(".part").replace(path)
    if not path.is_file() or checksum(path) != expected:
        raise ValueError(f"Put the pinned {name} in {QA} or pass --download")
    # Recreate inputs from the checked archives once. The build adds its own
    # content-addressed packages alongside upstream, never into existing packages.
    marker = TOOLS / (expected + ".extracted")
    if not marker.exists():
        with ZipFile(path) as archive:
            archive.extractall(TOOLS)
        marker.touch()


def source_hashes():
    files = sorted([MODULE / "go.mod", *MODULE.rglob("*.go")])
    return {p.relative_to(MODULE).as_posix(): checksum(p) for p in files
            if "vendor" not in p.relative_to(MODULE).parts}


def verified_binary(path):
    path = path.resolve(strict=True)
    if path.name != "nakama.exe" or not path.is_relative_to(OUTPUT.resolve()):
        raise ValueError(f"Expected a locally generated nakama.exe inside {OUTPUT}")
    manifest = json.loads((path.parent / "build.json").read_text(encoding="utf8"))
    if (manifest["nakamaVersion"] != NAKAMA_VERSION or manifest["goVersion"] != GO_VERSION
            or manifest["upstreamArchiveSHA256"] != SOURCE_ARCHIVE[2]
            or manifest["builderSHA256"] != checksum(Path(__file__))
            or manifest["moduleFilesSHA256"] != source_hashes()
            or manifest["binarySHA256"] != checksum(path)):
        raise ValueError("QA server or inputs changed. Rebuild the local comparison binary.")
    return path


def build(download):
    if sys.platform != "win32":
        raise ValueError("This static-link fixture is for Windows")
    TOOLS.mkdir(parents=True, exist_ok=True)
    for archive in (GO_ARCHIVE, SOURCE_ARCHIVE):
        prepare_archive(archive, download)
    if not (MODULE / "registration").is_dir():
        raise ValueError("Classic registration sources are missing")
    hashes = source_hashes()
    build_hash = hashlib.sha256(json.dumps([hashes, checksum(Path(__file__))], sort_keys=True).encode()).hexdigest()
    out = OUTPUT / build_hash[:20]
    out.mkdir(parents=True, exist_ok=True)
    exe = out / "nakama.exe"
    if (out / "build.json").is_file():
        return verified_binary(exe)

    # Place the packages inside the pinned source module so Go can use its
    # checked-in, offline vendor tree. Only module-qualified imports change.
    local = "classicqa" + build_hash[:20]
    import_path = "github.com/heroiclabs/nakama/v3/" + local
    for name in hashes:
        if not name.endswith(".go"):
            continue
        source = (MODULE / name).read_text(encoding="utf8")
        target = UPSTREAM / local / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(source.replace('"' + MODULE_PATH + '/', '"' + import_path + '/'), encoding="utf8")

    # Inject the initializer immediately before the standard .so initializer
    # loop. Propagate startup errors through Nakama's usual fatal logger.
    original = UPSTREAM / "server/runtime_go.go"
    source = original.read_text(encoding="utf8")
    anchor = '\tmodulePaths := make([]string, 0)'
    if source.count(anchor) != 1 or source.count('import (') != 1:
        raise ValueError("The pinned upstream runtime does not match the integration point")
    source = source.replace("import (", f'import (\n\tclassicqa "{import_path}/registration"')
    source = source.replace(anchor, '''
    if err := classicqa.InitModule(ctx, runtimeLogger, db, nk, initializer); err != nil {
        startupLogger.Fatal("Local Classic module initialization failed", zap.Error(err))
    }
''' + anchor)
    patched = out / "runtime_go.go"
    patched.write_text(source, encoding="utf8")
    overlay = out / "overlay.json"
    overlay.write_text(json.dumps({"Replace": {str(original): str(patched)}}), encoding="utf8")
    env = {**os.environ, "GOENV": "off", "GOTOOLCHAIN": "local", "GOPROXY": "off",
           "GOTELEMETRY": "off", "GOSUMDB": "off", "CGO_ENABLED": "0", "GOFLAGS": "",
           "GOCACHE": str(TOOLS / "gocache"), "GOPATH": str(TOOLS / "gopath"), "GOWORK": "off"}
    subprocess.run([GO, "test", "-p", "3", "-mod=vendor", "./" + local + "/..."],
                   cwd=UPSTREAM, env=env, check=True)
    subprocess.run([GO, "build", "-p", "3", "-mod=vendor", "-trimpath", "-overlay", overlay,
                    "-ldflags", "-s -w -X main.version=3.37.0 -X main.commitID=classic-local",
                    "-o", exe, "."], cwd=UPSTREAM, env=env, check=True)
    manifest = {"nakamaVersion": NAKAMA_VERSION, "goVersion": GO_VERSION,
                "upstreamArchiveSHA256": SOURCE_ARCHIVE[2], "builderSHA256": checksum(Path(__file__)),
                "moduleFilesSHA256": hashes, "binarySHA256": checksum(exe)}
    (out / "build.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf8")
    return verified_binary(exe)


if __name__ == "__main__":
    options = argparse.ArgumentParser(description=__doc__)
    options.add_argument("--download", action="store_true", help="Fetch missing pinned archives from upstream")
    print(build(options.parse_args().download), flush=True)
