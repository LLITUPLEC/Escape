"""Verify the two retained Escape releases before removing one named public release."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil


ROOT = Path("/var/www/escape")
VERSION = r"[0-9]+\.[0-9]+\.[0-9]+"
DOWNLOAD = re.compile(rf"Escape-({VERSION})-([0-9a-f]{{12}})\.apk")
DIRECTORY = re.compile(rf"({VERSION})-([0-9a-f]{{12}})-[0-9]{{8}}T[0-9]{{12}}Z")


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def verify(downloads, releases, name, digest, size):
    match = DOWNLOAD.fullmatch(name)
    assert match and digest[:12] == match[2]
    published = downloads / name
    assert not published.is_symlink() and published.stat().st_size == size and sha(published) == digest
    available = [path for path in releases.glob(f"{match[1]}-{match[2]}-*") if DIRECTORY.fullmatch(path.name)]
    assert len(available) == 1
    release = available[0]
    assert release.is_dir() and release.resolve(strict=True) == release
    manifest = json.loads((release / "release.json").read_text(encoding="utf-8-sig"))
    assert manifest["version"] == match[1] and manifest["bytes"] == size and manifest["sha256"] == digest
    bundled = release / "downloads" / name
    assert bundled.resolve(strict=True) == bundled and bundled.stat().st_size == size and sha(bundled) == digest
    return published, release


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--published-plan", type=Path, required=True)
    cli.add_argument("--retire-directory", required=True)
    cli.add_argument("--apply", action="store_true")
    args = cli.parse_args()
    plan = json.loads(args.published_plan.read_text(encoding="utf-8"))
    downloads, releases = ROOT / "downloads", ROOT / "releases"
    assert all(path.resolve(strict=True) == path for path in (ROOT, downloads, releases))
    new_apk, new_dir = verify(downloads, releases, plan["apkFilename"], plan["apkSha256"], plan["apkBytes"])
    old_apk, old_dir = verify(downloads, releases, plan["previousApkFilename"], plan["previousApkSha256"], plan["previousApkBytes"])
    current = ROOT / "current"
    assert current.is_symlink() and current.resolve(strict=True) == new_dir
    assert new_apk != old_apk and new_dir != old_dir
    retired = DIRECTORY.fullmatch(args.retire_directory)
    assert retired and retired[1] not in (DOWNLOAD.fullmatch(new_apk.name)[1], DOWNLOAD.fullmatch(old_apk.name)[1])
    assert tuple(map(int, retired[1].split("."))) < tuple(map(int, DOWNLOAD.fullmatch(old_apk.name)[1].split(".")))
    unwanted = releases / args.retire_directory
    discarded_apk = downloads / f"Escape-{retired[1]}-{retired[2]}.apk"
    assert unwanted.is_dir() and unwanted.resolve(strict=True) == unwanted
    assert discarded_apk.is_file() and discarded_apk.resolve(strict=True) == discarded_apk
    assert all(not path.is_symlink() for path in unwanted.rglob("*"))
    if args.apply:
        shutil.rmtree(unwanted)
        discarded_apk.unlink()
    print(json.dumps({"retired" if args.apply else "candidate": [str(unwanted), str(discarded_apk)],
                      "verified_retained": [new_apk.name, old_apk.name]}))


if __name__ == "__main__":
    main()
