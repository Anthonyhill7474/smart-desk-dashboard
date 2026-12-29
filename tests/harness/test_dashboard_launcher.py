import contextlib
import importlib.util
import io
import json
from pathlib import Path
import signal
import socket
import tempfile
import unittest
from unittest.mock import MagicMock, Mock, patch


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("run_dashboard", ROOT / "scripts" / "run_dashboard.py")
launcher = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(launcher)


class DashboardLauncherTests(unittest.TestCase):
    def test_default_mode_is_mock_and_root_is_script_relative(self):
        self.assertEqual(ROOT, launcher.ROOT)
        with patch.object(launcher, "run") as run:
            self.assertEqual(0, launcher.main([]))
            run.assert_called_once_with("mock")
        backend, frontend = launcher.environments("mock", Path("/not/read"), {"PATH": "/bin", "SECRET": "sensitive"})
        self.assertEqual("Mock", backend["Playback__Provider"])
        self.assertEqual("Disabled", backend["Integrations__Spotify__Provider"])
        self.assertNotIn("SECRET", backend)
        self.assertNotIn("SECRET", frontend)

    def test_spotify_configuration_only_enters_backend_environment(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "config.json"
            path.write_text(json.dumps({"spotify": {"client_id": "synthetic-client",
                                                     "redirect_uri": launcher.CALLBACK}}))
            backend, frontend = launcher.environments("spotify", path, {"PATH": "/bin", "VITE_SECRET": "hidden"})
            self.assertEqual("synthetic-client", backend["Integrations__Spotify__ClientId"])
            self.assertEqual("Spotify", backend["Playback__Provider"])
            self.assertEqual("Keychain", backend["Integrations__OAuth__Storage"])
            self.assertNotIn("synthetic-client", str(frontend))
            self.assertNotIn("VITE_SECRET", frontend)

    def test_missing_and_invalid_configuration_are_sanitized(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "config.json"
            for content in (None, "not json", '{"spotify":{"client_id":"private", "redirect_uri":"wrong"}}'):
                if content is not None:
                    path.write_text(content)
                with self.assertRaises(launcher.StartupError) as caught:
                    launcher.environments("spotify", path, {})
                self.assertNotIn("private", str(caught.exception))

    def test_child_output_does_not_expose_untrusted_content(self):
        process = Mock(stdout=io.StringIO(
            "secret-synthetic-token \x1b[31m\n"
            "error: secret-synthetic-token\n"
            "Now listening on: http://127.0.0.1:5080\n"))
        with contextlib.redirect_stdout(io.StringIO()) as output:
            launcher.stream_output(process, "backend")
        self.assertIn("Error reported", output.getvalue())
        self.assertIn("Listening on", output.getvalue())
        self.assertNotIn("secret-synthetic-token", output.getvalue())
        self.assertNotIn("\x1b", output.getvalue())

    def test_port_conflict(self):
        with socket.socket() as listener:
            listener.bind(("127.0.0.1", 0))
            listener.listen(1)
            with self.assertRaises(launcher.StartupError):
                launcher.check_port(listener.getsockname()[1])

    def test_health_readiness_validates_payload(self):
        process, stop = Mock(), Mock()
        process.poll.return_value = None
        stop.is_set.return_value = False
        response = MagicMock(status=200)
        response.read.return_value = b'{"status":"healthy"}'
        response.__enter__ = Mock(return_value=response)
        response.__exit__ = Mock(return_value=False)
        opener = Mock()
        opener.open.return_value = response
        with patch.object(launcher.urllib.request, "build_opener", return_value=opener):
            launcher.wait_ready(launcher.BACKEND + "/api/health", process, stop, timeout=1)
            response.read.return_value = b'{"status":"wrong"}'
            with self.assertRaises(launcher.StartupError):
                launcher.wait_ready(launcher.BACKEND + "/api/health", process, stop, timeout=1)

    def test_backend_and_frontend_start_failures_clean_up_owned_processes(self):
        for failing_step in (0, 1):
            backend, frontend = Mock(), Mock()
            error = launcher.StartupError("synthetic failure")
            with patch.object(launcher, "check_dependencies"), patch.object(launcher, "check_port"), \
                 patch.object(launcher, "launch", side_effect=[backend, frontend]), \
                 patch.object(launcher, "wait_ready", side_effect=[error] if failing_step == 0 else [None, error]), \
                 patch.object(launcher, "shutdown") as shutdown, \
                 patch.object(launcher.signal, "signal", return_value=signal.SIG_DFL):
                with self.assertRaises(launcher.StartupError):
                    launcher.run("mock")
                self.assertEqual([backend] if failing_step == 0 else [backend, frontend], shutdown.call_args.args[0])

    def test_ctrl_c_cleans_up_and_unexpected_exit_fails(self):
        backend, frontend = Mock(), Mock()
        backend.poll.return_value = 7
        backend.returncode = 7
        with patch.object(launcher, "check_dependencies"), patch.object(launcher, "check_port"), \
             patch.object(launcher, "launch", side_effect=[backend, frontend]), \
             patch.object(launcher, "wait_ready"), patch.object(launcher, "shutdown") as shutdown, \
             patch.object(launcher.signal, "signal", return_value=signal.SIG_DFL):
            with self.assertRaises(launcher.StartupError):
                launcher.run("mock")
            shutdown.assert_called_once_with([backend, frontend])
        with patch.object(launcher, "run", side_effect=KeyboardInterrupt), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, launcher.main([]))

    def test_shutdown_only_signals_owned_process_groups(self):
        process = Mock(pid=1234)
        with patch.object(launcher.os, "killpg") as kill:
            launcher.shutdown([process], timeout=0)
        self.assertEqual([(1234, signal.SIGTERM), (1234, 0), (1234, signal.SIGKILL)],
                         [call.args for call in kill.call_args_list])


if __name__ == "__main__":
    unittest.main()
