"""Replay complete rules and bot decisions against Lua with the same random stream."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys

from classic_go_parity import ROOT, LuaRuntime, convert
from lupa.lua51 import LuaError

FIXTURES = ROOT / "Server/nakama/tests/fixtures"
TOOLCHAIN = ROOT / ".cache/qa/classic-go-toolchain"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / ".cache/qa/board-mode-parity")
    args = parser.parse_args()
    args.output = args.output.resolve()
    args.output.mkdir(parents=True, exist_ok=True)
    os.chdir(ROOT)
    go = TOOLCHAIN / "go/bin/go.exe"
    binary = args.output / ("board-oracle.exe" if sys.platform == "win32" else "board-oracle")
    env = dict(os.environ, GOMAXPROCS="1", GOENV="off", GOPROXY="off", GOTOOLCHAIN="local",
               GOSUMDB="off", GOTELEMETRY="off", GOWORK="off", GOCACHE=str(TOOLCHAIN / "gocache"))
    subprocess.run([str(go) if go.exists() else shutil.which("go") or "go", "build", "-p", "1",
                    "-o", str(binary), str(FIXTURES / "board_mode_oracle.go")],
                   cwd=ROOT / "Server/nakama/go-classic", env=env, check=True)
    lua = LuaRuntime(unpack_returned_tuples=True)
    source = (FIXTURES / "board_mode_oracle.lua").read_text(encoding="utf-8")
    play = lua.execute(source)
    results = {}
    with subprocess.Popen([str(binary)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True,
                          encoding="utf8") as child:
        def worker(payload, seed):
            wire = json.dumps({"input": convert(payload), "seed": seed})
            child.stdin.write(wire + "\n")
            child.stdin.flush()
            reply = json.loads(child.stdout.readline())
            return lua.table_from(reply["Board"], recursive=True), reply["Seed"]

        try:
            for mode in ("pro", "descent", "tournament", "mine", "boss",
                         "bot-descent", "bot-tournament", "bot-mine", "bot-boss"):
                decisions = 18 if mode.startswith("bot-") else 48
                actions, cascades, ended = set(), 0, 0
                for case in range(1, decisions + 1):
                    try:
                        outcome = convert(play(mode, case, worker))
                    except Exception as exc:
                        raise AssertionError(f"{mode} case {case}: {exc}") from exc
                    actions.add(outcome["kind"])
                    cascades += outcome["frames"] > 2
                    ended += outcome["ended"]
                if not mode.startswith("bot-"):
                    assert actions == set(range(1, 5 if mode == "descent" else 7)) and cascades, mode
                results[mode] = {"decisions": decisions, "multiWave": cascades, "ended": ended}
                print(mode, results[mode], flush=True)
            lua = LuaRuntime(unpack_returned_tuples=True)
            mode_steps = lua.execute((FIXTURES / "mode_step_oracle.lua").read_text(encoding="utf8"))
            results["modeSteps"] = mode_steps(worker)
            detected = []
            for fault in ("mana", "cooldown"):
                lua = LuaRuntime(unpack_returned_tuples=True)
                try:
                    lua.execute(source)("pro", 2, worker, fault)
                except LuaError as error:
                    if "state." not in str(error):
                        raise
                    detected.append(fault)
                else:
                    raise AssertionError(f"Comparison missed injected defect {fault}")
            results["detectedFaults"] = detected
        finally:
            child.stdin.close()
    if child.returncode:
        raise SystemExit(child.returncode)
    (args.output / "report.json").write_text(json.dumps(results, indent=2), encoding="utf8")


if __name__ == "__main__":
    main()
