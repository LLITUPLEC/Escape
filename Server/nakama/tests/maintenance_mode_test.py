"""Exercise reversible Escape gateway maintenance without touching a live host."""
from contextlib import contextmanager
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import call, patch


DEPLOY = Path(__file__).resolve().parents[1] / 'deploy'
sys.path.insert(0, str(DEPLOY))
import maintenance_mode as mode
import maintenance_scheduler as schedule
import deploy_runtime as runtime


class WorkspaceTest(unittest.TestCase):
    def setUp(self):
        scratch = DEPLOY.parents[2] / '.cache/qa/maintenance-tests'
        scratch.mkdir(parents=True, exist_ok=True)
        temp = TemporaryDirectory(dir=scratch)
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        (self.root / 'maintenance').mkdir()
        self.marker = mode.marker(self.root)


class MaintenanceTest(WorkspaceTest):
    def test_openings_are_closed_before_old_sockets_are_dropped(self):
        events = []

        def verify(enabled):
            self.assertEqual(enabled, self.marker.is_file())
            events.append(('gate', enabled))

        def restart(args, **kwargs):
            self.assertTrue(self.marker.is_file())
            self.assertEqual(args, ['docker', 'compose', '-p', 'escape', 'restart', '-t', '3', 'api-gateway'])
            self.assertTrue(kwargs['check'])
            events.append(('restart', True))

        with patch.object(mode, 'verify_gate', verify), patch.object(mode.subprocess, 'run', restart), \
                patch.object(mode, 'wait_verified', verify):
            mode.activate(self.marker)
        self.assertEqual(events, [('gate', False), ('gate', True), ('restart', True), ('gate', True)])

    def test_failed_activation_before_restart_restores_previous_gate(self):
        with patch.object(mode, 'verify_gate', side_effect=[None, RuntimeError('blocked check failed')]), \
                patch.object(mode.subprocess, 'run') as runner:
            with self.assertRaisesRegex(RuntimeError, 'blocked check failed'):
                mode.activate(self.marker)
        self.assertFalse(self.marker.exists())
        runner.assert_not_called()

    def test_scheduled_deadline_closes_before_restart_and_uses_only_local_validation(self):
        with patch.object(mode, 'restart_gateway', side_effect=lambda: self.assertTrue(self.marker.is_file())) as runner, \
                patch.object(mode, 'wait_verified') as waited:
            mode.activate_scheduled(self.marker)
        runner.assert_called_once_with()
        waited.assert_called_once_with(True, targets=(mode.GATEWAY_URL,))

    def test_failed_reopen_restores_the_marker(self):
        self.marker.touch()
        with patch.object(mode, 'verify_gate', side_effect=[None, RuntimeError('unhealthy public route')]) as verify, \
                patch.object(mode, 'verify_operator') as health:
            with self.assertRaisesRegex(RuntimeError, 'unhealthy public route'):
                mode.deactivate(self.marker)
        self.assertTrue(self.marker.is_file())
        health.assert_called_once_with()
        self.assertEqual(verify.call_args_list, [call(True), call(False, require_ready=True)])

    def test_maintenance_deploy_runs_real_smoke_on_operator_listener_only(self):
        with patch.object(runtime, 'wait_for_api_readiness') as readiness, patch.object(mode, 'verify_gate') as verify, \
                patch.object(runtime.subprocess, 'run') as smoke:
            runtime.run_post_restart_checks(maintenance=True)
        readiness.assert_called_once_with(maintenance=True)
        verify.assert_called_once_with(True)
        self.assertEqual(smoke.call_args_list, [
            call(['python3', 'security_smoke.py', '--url', mode.OPERATOR_URL], check=True),
            call(['python3', 'dashboard_smoke.py'], check=True),
        ])


class ScheduleTest(WorkspaceTest):
    def setUp(self):
        super().setUp()
        self.now = 1_790_000_000_000
        self.closed = self.reopened = 0
        self.locked = self.failed_reopen = self.failed_restart = False
        self.controller = self.new_controller()

    def new_controller(self):
        return schedule.Controller(self.root, lambda: self.now, self.operations_lock, self.close, self.reopen)

    @contextmanager
    def operations_lock(self, _root):
        if self.locked:
            raise mode.OperationBusy()
        yield

    def close(self, path):
        mode.write_marker(path)
        self.closed += 1
        if self.failed_restart:
            raise subprocess.SubprocessError('restart failed')

    def reopen(self, path):
        if self.failed_reopen:
            raise RuntimeError('private game is unavailable')
        path.unlink()
        self.reopened += 1

    def start(self, delay=15, duration=30):
        return self.controller.execute({'action': 'schedule', 'delay_minutes': delay, 'duration_minutes': duration})

    def cancel(self, start):
        return self.controller.execute({'action': 'cancel', 'starts_at_unix_ms': start})

    def public(self, name):
        return json.loads((self.marker.parent / name).read_text(encoding='utf-8'))

    def test_scheduled_countdown_survives_reboot_and_reopens_at_deadline(self):
        pending = self.start()
        self.assertEqual(pending['starts_at_unix_ms'] - self.now, 15 * schedule.MINUTE_MS)
        self.assertEqual(pending['ends_at_unix_ms'] - pending['starts_at_unix_ms'], 30 * schedule.MINUTE_MS)
        self.assertEqual(self.public(mode.PUBLIC_SCHEDULE)['state'], 'scheduled')
        self.controller = self.new_controller()
        self.now = pending['starts_at_unix_ms'] - 1
        self.controller.tick()
        self.assertFalse(self.marker.exists())
        self.now += 1
        self.controller.tick()
        self.assertTrue(self.marker.exists())
        self.assertEqual(self.public(mode.PUBLIC_ACTIVE)['state'], 'active')
        self.assertFalse((self.marker.parent / mode.PUBLIC_SCHEDULE).exists())
        self.controller = self.new_controller()
        self.controller.tick()
        self.assertEqual(self.closed, 1)
        self.now = pending['ends_at_unix_ms']
        self.controller.tick()
        self.assertEqual(self.reopened, 1)
        self.assertEqual(self.controller.status()['state'], 'off')
        self.assertEqual(self.controller.status()['starts_at_unix_ms'], 0)

    def test_failed_restart_retries_and_unhealthy_backend_keeps_gate_closed(self):
        pending = self.start(0, 1)
        self.failed_restart = True
        with self.assertRaises(subprocess.SubprocessError):
            self.controller.tick()
        self.assertTrue(self.marker.exists())
        self.failed_restart = False
        self.controller = self.new_controller()
        self.controller.tick()
        self.assertEqual(self.closed, 2)
        self.now = pending['ends_at_unix_ms']
        self.failed_reopen = True
        with self.assertRaises(RuntimeError):
            self.controller.tick()
        self.assertEqual(self.controller.status()['state'], 'active')
        self.assertTrue(self.marker.exists())
        self.failed_reopen = False
        self.controller.tick()
        self.assertFalse(self.marker.exists())

    def test_locked_deploy_defers_reopen_and_status_remains_readable(self):
        pending = self.start(0, 1)
        self.controller.tick()
        self.locked = True
        self.now = pending['ends_at_unix_ms']
        with self.assertRaises(mode.OperationBusy):
            self.controller.tick()
        with self.assertRaises(mode.OperationBusy):
            self.cancel(pending['starts_at_unix_ms'])
        self.assertEqual(self.controller.execute({'action': 'status'})['state'], 'active')
        self.locked = False
        self.controller.tick()
        self.assertFalse(self.marker.exists())

    def test_invalid_inputs_and_stale_cancellation_cannot_change_current_plan(self):
        for delay, duration in ((-1, 1), (True, 1), (1, True), (1, 0), (1441, 1), (1, 1441), (1.0, 1)):
            with self.subTest(delay=delay, duration=duration):
                with self.assertRaisesRegex(schedule.RequestError, 'invalid_maintenance'):
                    self.start(delay, duration)
        old = self.start()
        with self.assertRaisesRegex(schedule.RequestError, 'maintenance_already_planned'):
            self.start()
        self.cancel(old['starts_at_unix_ms'])
        self.now += 1
        new = self.start()
        with self.assertRaisesRegex(schedule.RequestError, 'maintenance_conflict'):
            self.cancel(old['starts_at_unix_ms'])
        self.assertEqual(self.controller.status()['starts_at_unix_ms'], new['starts_at_unix_ms'])

    def test_expired_countdown_does_not_trigger_delayed_outage_and_manual_gate_can_reopen(self):
        pending = self.start(0, 1)
        self.now = pending['ends_at_unix_ms'] + 1
        self.controller.tick()
        self.assertEqual(self.closed, 0)
        self.assertEqual(self.controller.status()['state'], 'off')
        mode.write_marker(self.marker)
        self.assertEqual(self.controller.status()['state'], 'active')
        self.assertEqual(self.controller.status()['starts_at_unix_ms'], 0)
        self.cancel(0)
        self.assertFalse(self.marker.exists())


if __name__ == '__main__':
    unittest.main()
