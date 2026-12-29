import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path

PROJECT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PROJECT / "scripts"))
import confinement
import mcp_server
from isolation import controlled_env, policy_copy, run_process

CLEANUP = r"""
import subprocess, sys, time
sys.path.insert(0, sys.argv[1])
import verification
parent = subprocess.Popen([sys.executable, "-I", "-c",
    "import subprocess, sys, time\n"
    "child = subprocess.Popen(['/bin/sleep', '30'], start_new_session=True)\n"
    "print(child.pid, flush=True)\n"
    "time.sleep(30)"], stdout=subprocess.PIPE, text=True)
child = int(parent.stdout.readline())
verification.kill_process_tree(parent)
parent.wait(10)
import os
for _ in range(50):
    try:
        os.kill(child, 0)
    except ProcessLookupError:
        print("collected")
        break
    time.sleep(0.1)
"""


class ConfinementTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.run_directory = Path(directory.name).resolve()
        self.workspace = self.run_directory / "checkout"
        self.policy = self.run_directory / "policy"
        self.workspace.mkdir()
        self.policy.mkdir()
        self.rules = confinement.filesystem_rules(
            PROJECT, self.run_directory / "owner", self.policy, self.run_directory / "toolchain")

    def self_test(self, run, rules=None):
        prefix = confinement.coding_prefix(self.workspace, rules or self.rules)
        confinement.self_test(run, self.workspace, self.policy, prefix, controlled_env())

    def server(self, script, *tools, timeout=60, max_calls=6):
        """Run the real server from a policy copy against a synthetic check script."""
        for name in ("mcp_server.py", "observability.py", "verification.py", "protection.py"):
            shutil.copyfile(PROJECT / "scripts" / name, self.policy / name)
        (self.policy / "isolated_checks.py").write_text(script)
        (self.policy / "testing.json").write_text(json.dumps({
            "workspace": str(self.workspace), "command": [], "env": {"SCRATCH": "{scratch}"},
            "python": sys.executable, "max_calls": max_calls,
            "timeouts": dict.fromkeys(confinement.MCP_TOOLS, timeout),
        }))
        requests = "".join(
            json.dumps({"id": number, "method": "tools/call", "params": {"name": name}}) + "\n"
            for number, name in enumerate(tools))
        result = subprocess.run([sys.executable, "-I", str(self.policy / "mcp_server.py")],
                                input=requests, text=True, capture_output=True, timeout=60, check=True)
        return [json.loads(line)["result"] for line in result.stdout.splitlines()]

    def test_tools_report_bounded_sanitized_results_and_enforce_the_call_limit(self):
        script = (
            "import os, sys\n"
            "print('noise ' * 100000)\n"
            "print('AssertionError in ' + os.getcwd() + '/a.py using ' + os.environ['SCRATCH'])\n"
            "print('failed with access_token=hunter2hunter2')\n"
            "print('[STAGE] browser-tests failed')\n"
            "sys.exit(1 if sys.argv[-1] == 'test_browser' else 0)\n")
        failed, passed = self.server(script, "test_browser", "test_backend", max_calls=1)
        text = failed["content"][0]["text"]
        self.assertTrue(text.startswith("test_browser: FAILED"), text[:100])
        self.assertFalse(failed["isError"])
        self.assertIn("AssertionError in ./a.py using <tmp>", text)
        self.assertNotIn("hunter2", text)
        self.assertLess(len(text), 10000)
        self.assertTrue(passed["content"][0]["text"].startswith("test_backend: PASSED"))
        self.assertNotIn("AssertionError", passed["content"][0]["text"])
        # The limit survives a server restart.
        (refused,) = self.server(script, "test_browser", max_calls=1)
        self.assertTrue(refused["isError"])
        self.assertIn("call limit", refused["content"][0]["text"])

    def test_tool_timeout_stops_detached_descendants(self):
        record = self.workspace / "child"
        script = (
            "import subprocess, sys, time\n"
            "child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)'],\n"
            "                         start_new_session=True)\n"
            f"open({str(record)!r}, 'w').write(str(child.pid))\n"
            "time.sleep(60)\n")
        (result,) = self.server(script, "test_frontend", timeout=3)
        self.assertIn("TIMED OUT", result["content"][0]["text"])
        with self.assertRaises(ProcessLookupError):
            for _ in range(50):
                os.kill(int(record.read_text()), 0)
                time.sleep(0.1)

    @unittest.skipUnless(sys.platform == "darwin", "requires macOS Seatbelt")
    def test_real_test_profile_passes_and_an_unconfined_command_is_rejected(self):
        config = confinement.write_testing(
            self.workspace, self.policy, self.run_directory / "toolchain", controlled_env(),
            PROJECT, self.run_directory / "owner", "/synthetic/chromium")
        with tempfile.TemporaryDirectory(prefix="sdt-", dir="/private/tmp") as scratch:
            def check(prefix):
                confinement.self_test(
                    lambda command, env: run_process(command, self.workspace, 60, True, env),
                    self.workspace, self.policy, prefix, controlled_env(),
                    services=("com.apple.SecurityServer",))

            check([item.replace("{scratch}", scratch) for item in config["command"]])
            with self.assertRaisesRegex(confinement.ConfinementError, "owner-read.*mach-service"):
                check([])

            # The verifier's timeout cleanup must still find detached servers inside the sandbox.
            prefix, env = confinement.scratch_command(config, scratch)
            policy_copy(PROJECT, self.run_directory / "copy")
            shutil.copyfile(self.run_directory / "copy/verification.py", self.policy / "verification.py")
            shutil.copyfile(self.run_directory / "copy/protection.py", self.policy / "protection.py")
            code, output = run_process([*prefix, config["python"], "-I", "-c", CLEANUP, str(self.policy)],
                                       self.workspace, 60, True, env)
            self.assertEqual((code, output.split()[-1:]), (0, [b"collected"]), output)

    def test_self_test_fails_closed(self):
        self.self_test(lambda command, env: (0, b"SMART_DESK_CONFINED\n"))
        for result in ((1, b"SMART_DESK_CONFINED\n"), (0, b""), (0, b"FAILED dns\n")):
            with self.subTest(result=result), self.assertRaises(confinement.ConfinementError):
                self.self_test(lambda command, env: result)

        def tamper(command, env):
            Path(command[command.index("-I") + 3]).write_text("changed")
            return 0, b"SMART_DESK_CONFINED\n"

        with self.assertRaises(confinement.ConfinementError):
            self.self_test(tamper)
        self.assertEqual(list(self.policy.iterdir()), [])

    @unittest.skipUnless(sys.platform == "darwin" and shutil.which("codex"), "requires the macOS Codex sandbox")
    def test_real_profile_passes_and_a_loosened_profile_is_rejected(self):
        def run(command, env):
            return run_process(command, self.workspace, 60, True, env)

        self.self_test(run)
        loosened = {":slash_tmp": "read", str(self.policy): "read"}
        with self.assertRaisesRegex(confinement.ConfinementError, "owner-read"):
            self.self_test(run, loosened)

    def test_toolchain_under_user_directories_is_removed_from_path(self):
        with tempfile.TemporaryDirectory() as system:
            path = confinement.provision_toolchain(
                self.run_directory / "toolchain", f"/Users/synthetic/bin:{system}")
        self.assertNotIn("/Users/", path)

    def test_mcp_server_exposes_only_argument_free_fixed_tools(self):
        requests = [
            {"id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18"}},
            {"method": "notifications/initialized"},
            {"id": 2, "method": "tools/list"},
            {"id": 3, "method": "tools/call", "params": {"name": "test_browser", "arguments": {"path": "/"}}},
            {"id": 4, "method": "tools/call", "params": {"name": "shell"}},
            {"id": 5, "method": "tools/call", "params": {"name": "test_browser"}},
        ]
        source = io.StringIO("not json\n" + "".join(json.dumps(item) + "\n" for item in requests))
        sink = io.StringIO()
        mcp_server.main(source, sink)
        replies = {item["id"]: item for item in map(json.loads, sink.getvalue().splitlines())}
        self.assertEqual(sorted(replies), [1, 2, 3, 4, 5])
        self.assertEqual([tool["name"] for tool in replies[2]["result"]["tools"]], list(confinement.MCP_TOOLS))
        self.assertIn("error", replies[3])
        self.assertIn("error", replies[4])
        # Without harness-written settings beside the server, nothing runs.
        self.assertTrue(replies[5]["result"]["isError"])

    def test_mcp_server_runs_from_the_read_only_policy_copy(self):
        policy = self.run_directory / "copy"
        policy_copy(PROJECT, policy)
        result = subprocess.run(
            [sys.executable, "-I", str(policy / "mcp_server.py")], text=True, capture_output=True,
            input='{"id": 1, "method": "tools/list"}\n', timeout=30, check=True)
        self.assertEqual([tool["name"] for tool in json.loads(result.stdout)["result"]["tools"]],
                         list(confinement.MCP_TOOLS))


if __name__ == "__main__":
    unittest.main()
