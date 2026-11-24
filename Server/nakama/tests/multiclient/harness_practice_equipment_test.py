"""Safety checks for the sequential practice/equipment regression fixture."""
import importlib.util
from pathlib import Path
from types import SimpleNamespace
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("practice_suite", HERE / "run.py")
run = importlib.util.module_from_spec(spec)
spec.loader.exec_module(run)
spec = importlib.util.spec_from_file_location("practice_runner", HERE / "isolated_runner.py")
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)


class PracticeFixtureTests(unittest.TestCase):
    def suite(self, replies):
        suite = object.__new__(run.Suite)
        suite.args = SimpleNamespace(url="http://127.0.0.1:28350", console_url="http://127.0.0.1:28351")
        suite.checks, suite.failures = [], []
        suite.calls = []
        def console(method, path, body=None):
            suite.calls.append((method, body))
            return replies.pop(0)
        suite.console = console
        return suite

    def test_sequence_receives_canonical_catalog_on_exact_loopback_ports(self):
        args = runner.suite_arguments(Path("/opt/escape"), Path("/opt/escape/tests/owned"), "escape-multiclient-owned", "practice-equipment")
        self.assertEqual(args[args.index("--scenario") + 1], "practice-equipment")
        self.assertEqual(args[args.index("--item-catalog") + 1], str(Path("/opt/escape/tests/owned/item-catalog.json")))
        self.assertEqual(args[args.index("--url") + 1], "http://127.0.0.1:28350")

    def test_failed_practice_still_restores_absent_prior_aura_and_expires_all_vm_caches(self):
        suite = self.suite([(404, {}), (200, {"value": '{"test":true}', "version": "test"}), (200, {}), (404, {})])
        def fail(): raise RuntimeError("injected practice assertion")
        suite._global_boss_practice = fail
        with patch.object(run.time, "sleep") as sleep:
            with self.assertRaisesRegex(RuntimeError, "injected practice assertion"):
                suite.global_boss_practice()
        self.assertEqual([call[0] for call in suite.calls], ["GET", "GET", "DELETE", "GET"])
        sleep.assert_called_once_with(31)
        self.assertTrue(all(item["passed"] for item in suite.checks))

    def test_existing_prior_aura_restores_exact_value_using_the_current_cas(self):
        prior = '{"schedule_enabled":false,"operator_note":"keep"}'
        suite = self.suite([(200, {"value": prior, "version": "old"}),
            (200, {"value": '{"test":true}', "version": "current"}), (200, {}), (200, {"value": prior})])
        suite._global_boss_practice = lambda: None
        with patch.object(run.time, "sleep"):
            suite.global_boss_practice()
        restored = suite.calls[2]
        self.assertEqual(restored[0], "PUT")
        self.assertEqual(restored[1]["value"], prior)
        self.assertEqual(restored[1]["version"], "current")

    def test_production_is_rejected_before_any_fixture_read(self):
        suite = self.suite([])
        suite.args.url = "https://prokrust-play.ru"
        with self.assertRaisesRegex(RuntimeError, "requires isolated"):
            suite.global_boss_practice()
        self.assertEqual(suite.calls, [])


if __name__ == "__main__":
    unittest.main()
