"""Build deterministic turn fixtures from the canonical Classic Lua engine."""
import argparse
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / ".cache/lua-test-runtime"))
from lupa.lua51 import LuaRuntime, lua_type


def convert(value, key=""):
    if lua_type(value) != "table":
        return value
    keys = list(value.keys())
    if (keys and all(isinstance(k, int) for k in keys)) or key == "frames":
        return [convert(value[i]) for i in range(1, len(keys) + 1)]
    return {k: convert(value[k], k) for k in keys}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cases", type=int, default=1000)
    parser.add_argument("--output", type=Path, default=ROOT / ".cache/qa/classic-go-parity/turns.jsonl")
    args = parser.parse_args()
    lua = LuaRuntime()
    oracle = lua.execute((ROOT / "Server/nakama/tests/classic_go_oracle.lua").read_text(encoding="utf-8"))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("w", encoding="utf-8") as stream:
        for case in range(1, args.cases + 1):
            json.dump(convert(oracle(case)), stream, ensure_ascii=False, separators=(",", ":"))
            stream.write("\n")
    print(f"Generated {args.cases} Classic Lua turns in {args.output}")


if __name__ == "__main__":
    main()
