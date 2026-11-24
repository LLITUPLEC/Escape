"""One isolated additional Lua6/100 run measuring removal of redundant tester-list reads."""
import argparse
from contextlib import chdir
import json
from pathlib import Path
import shutil
import sys
from tempfile import TemporaryDirectory

from build_classic_qa_nakama import QA, ROOT, OUTPUT, checksum, verified_binary
from classic_matrix import input_digest

HERE = Path(__file__).resolve().parent
FLAG = "ESCAPE_LOCAL_TESTER_PREFILTER=1"


def uses_builtin_filter(runtime):
    source = (runtime / "duel_match3.lua").read_text(encoding="utf8")
    return "Runtime.TestAccounts.remember_unlisted(state, presences)" in source


def overlay(runtime):
    runtime = Path(runtime).resolve(strict=True)
    if runtime.name != "runtime" or not runtime.is_relative_to(QA):
        raise ValueError("Tester-list experiment requires a private runtime copy under .cache/qa")
    if uses_builtin_filter(runtime):
        raise ValueError("Historical comparison requires the reference sources from before the built-in tester filter")
    changed = {}

    def edit(name, changes):
        path = (runtime / name).resolve(strict=True)
        if path.parent != runtime:
            raise ValueError("Unexpected private module location")
        before = checksum(path)
        source = path.read_text(encoding="utf8")
        for anchor, replacement in changes:
            if source.count(anchor) != 1:
                raise ValueError(f"{name}: experiment anchor changed: {anchor[:80]}")
            source = source.replace(anchor, replacement)
        path.write_text(source, encoding="utf8", newline="\n")
        changed[name] = {"before": before, "after": checksum(path)}

    edit("duel_test_accounts.lua", [("return M\n", (HERE / "classic_tester_prefilter.lua").read_text(encoding="utf8") + "\nreturn M\n")])
    init = "  local match_settings = Runtime.snapshot_combat(state)"
    join = "  Runtime.Presence.join(state, presences, dispatcher)"
    boost = '    send_reject(dispatcher, sender, "test_boost_forbidden")\n    return\n  end'
    edit("duel_match3.lua", [
        (init, """  if context and context.node=="escape-test" and context.env and context.env.ESCAPE_LOCAL_TESTER_PREFILTER=="1"
      and state.mode=="pvp" and not state.pvp_pro and not state.pvp_race and not state.friendly_match
      and not state.arena_mirror and not state.global_boss then state._qa_tester_negatives={} end
""" + init),
        (join, join + "\n  Runtime.TestAccounts.remember_unlisted(state,presences)"),
        ("local testers = Runtime.TestAccounts.allowed_users(presences)", "local testers = Runtime.TestAccounts.sync_users(state,presences)"),
        (boost, boost + "\n  if state._qa_tester_negatives then state._qa_tester_negatives[uid]=nil end"),
    ])
    return changed


def self_test():
    sys.path.insert(0, str(ROOT / ".cache/lua-test-runtime"))
    from lupa.lua51 import LuaRuntime
    from classic_turn_probe import instrument_lua
    if uses_builtin_filter(ROOT / "Server/nakama/modules"):
        # The all-mode implementation now has its own security regression fixtures.
        with chdir(ROOT):
            source = (ROOT / "Server/nakama/tests/cheat_security_test.lua").read_text(encoding="utf8")
            LuaRuntime(unpack_returned_tuples=True).execute(source)
        return
    with TemporaryDirectory(dir=QA) as directory:
        runtime = Path(directory) / "runtime"
        runtime.mkdir()
        for name in ("duel_match3.lua", "duel_test_accounts.lua"):
            shutil.copyfile(ROOT / "Server/nakama/modules" / name, runtime / name)
        instrument_lua(runtime)
        overlay(runtime)
        lua = LuaRuntime(unpack_returned_tuples=True)
        for name in ("duel_match3", "duel_test_accounts"):
            source = (runtime / f"{name}.lua").read_text(encoding="utf8")
            lua.compile(source)
            lua.globals()[name] = source
        lua.execute((HERE / "classic_tester_prefilter_validation.lua").read_text(encoding="utf8"))


def run(matrix_file):
    import classic_turn_probe
    import native_population_stack as population
    if uses_builtin_filter(ROOT / "Server/nakama/modules"):
        raise ValueError("Historical comparison requires the reference sources from before the built-in tester filter")
    matrix_file = matrix_file.resolve(strict=True)
    matrix = json.loads(matrix_file.read_text(encoding="utf8"))
    if not matrix.get("finishedUtc") or len(matrix["cells"]) != 8:
        raise ValueError("Wait for the eight reference cells to finish")
    baseline, = [c for c in matrix["cells"] if (c["pairs"], c["engine"], c["hz"]) == (100, "lua", 6)]
    if baseline["status"] not in ("observed", "target_missed") or input_digest() != matrix["inputSHA256"]:
        raise ValueError("Need a completed, matching reference Lua6/100 run")
    binary, = [p.parent / "nakama.exe" for p in OUTPUT.glob("*/build.json")
               if json.loads(p.read_text(encoding="utf8"))["binarySHA256"] == matrix["binarySHA256"]]
    verified_binary(binary)
    node = shutil.which("node")
    if not node:
        raise ValueError("Node unavailable")
    label = baseline["run"] + "-tester-prefilter"
    out = population.HERE / label
    if out.exists():
        raise ValueError("The dedicated follow-up output directory already exists")
    original_config = population.fixture.write_nakama_config
    original_probe = classic_turn_probe.instrument_lua

    def config(*args):
        filename, settings, password = original_config(*args)
        if settings["name"] != "escape-test" or settings["socket"]["address"] != "127.0.0.1":
            raise ValueError("Expected loopback test configuration")
        settings["runtime"].setdefault("env", []).append(FLAG)
        return filename, settings, password

    def instrument(runtime):
        # The ordinary fixture has already validated the untouched source copy.
        original = original_probe(runtime)
        overlay_hashes = overlay(runtime)
        (out / "tester-prefilter.json").write_text(json.dumps({"referenceRun": baseline["run"],
            "matrixInputSHA256": matrix["inputSHA256"], "binarySHA256": matrix["binarySHA256"],
            "flag": FLAG, "privateOverlay": overlay_hashes}, indent=2), encoding="utf8")
        return {**original, "privateTesterOverlaySha256": overlay_hashes["duel_match3.lua"]["after"]}

    population.fixture.write_nakama_config = config
    classic_turn_probe.instrument_lua = instrument
    sys.argv = [sys.argv[0], "--run-label", label, "--nakama-memory-mib", "5120", "--nakama-cpu", "1.75",
                "--postgres-memory-mib", "1024", "--postgres-cpu", "1.75", "--gomaxprocs", "2",
                "--go-memory-mib", "4096", "--match-capacity", "108", "--classic-tick-rate", "6",
                "--profile-classic", "--lua", "--qa-nakama", str(binary), "--", node, str(HERE / "population_capacity.mjs"),
                "{config}", "{measurements}", "classic100"]
    return population.main()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--self-test", action="store_true")
    mode.add_argument("--tester-prefilter", type=Path, metavar="COMPLETED_MATRIX_JSON")
    options = parser.parse_args()
    if options.self_test:
        self_test()
    else:
        raise SystemExit(run(options.tester_prefilter))
