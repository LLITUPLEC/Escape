"""Check concurrency and client latency without starting any fixture processes."""
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from classic_concurrency_report import cell_report, client_window_latencies
from duel_lifecycle_report import room_failures


class ClassicSoakReportTests(unittest.TestCase):
    def test_first_confirmed_swap_must_precede_room_failure(self):
        with TemporaryDirectory() as temp:
            qa = Path(temp)
            directory = qa / "shelter-capacity" / "test"
            directory.mkdir(parents=True)
            logs = qa / "native-session-stack"
            logs.mkdir()
            name = "native-1.log"
            (directory / "log-name.txt").write_text(name, encoding="ascii")
            data = {"workStarted": "1970-01-01T00:00:01Z", "workFinished": "1970-01-01T00:00:03Z",
                    "gameplay": {"pvp": {"swapsVerified": 2}}}
            (directory / "population.json").write_text(json.dumps(data), encoding="utf8")
            ids = [f"00000000-0000-0000-0000-{n:012d}.escape-test" for n in range(2)]
            events = [json.dumps({"ts":"1970-01-01T00:00:02.000200+00:00",
                                  "msg":f"Classic room {mid} callback loop/17 failed: match busy"}) for mid in ids]
            (logs / name).write_text("\n".join(events), encoding="utf8")
            self.assertIsNone(room_failures(directory)["work"]["previouslyAckedRoomsByCallback"])
            (directory / "classic-first-room-acks.json").write_text(json.dumps(dict(zip(ids,[1999,2000]))),encoding="utf8")
            work = room_failures(directory)["work"]
            self.assertEqual(work["uniqueBusyRoomsByCallback"]["loop"], 2)
            self.assertEqual(work["previouslyAckedRoomsByCallback"]["loop"], 1)

    def test_swaps_must_start_and_end_inside_the_same_observed_span(self):
        rows = [{"elapsed": t, "eligible": ok} for t, ok in
                [(1000, True), (2000, True), (3000, False), (4000, True), (7000, True), (12000, True)]]
        moves = [(1400, 1450), (1950, 2050), (4000, 4400), (6500, 6650), (6999, 7050), (11950, 12000)]
        with TemporaryDirectory() as temp:
            directory = Path(temp)
            (directory / "classic-client-swaps.json").write_text(json.dumps(moves), encoding="utf8")
            result = client_window_latencies(directory, rows, lambda r: r["eligible"], 3000, len(moves))
        self.assertEqual(result["atOnlineAndPairTarget"], {"n": 3, "p50": 150, "p95": 400, "p99": 400})
        self.assertEqual(result["afterRoleRamp"]["n"], 4)

    def test_separate_peaks_do_not_count_as_a_1000_player_250_pair_window(self):
        shape = {"pvp": 500, "mine": 100, "shelter": 400, "roleRampSeconds": 120, "classicOnly": True}
        rows = [{"elapsed": i*1000, "movingPairs": pairs, "movingMines": 100, "freshOnline": fresh,
                 "shelterFresh": 400, "phases": {"pvp": {}, "mine": {}}}
                for i, (pairs, fresh) in enumerate([(249, 1000), (250, 999)])]
        with TemporaryDirectory() as temp:
            directory = Path(temp)
            (directory/"population.json").write_text(json.dumps({"requested": shape, "battles": rows}), encoding="utf8")
            result = cell_report(directory, {})
        self.assertEqual(result["peakMovingAt1000"]["movingPairs"], 249)
        self.assertEqual(result["fresh1000AndPvpTarget"]["observations"], 0)
        self.assertIsNone(result["serverStagesWithinTargetWindows"]["pvpTarget"])


if __name__ == "__main__":
    unittest.main()
