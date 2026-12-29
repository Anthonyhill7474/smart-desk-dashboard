import argparse
import contextlib
import copy
import hashlib
import io
import json
import os
import re
import signal
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest.mock import patch


PROJECT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(PROJECT / "scripts"))

import autonomous_agent as harness
import isolated_checks
import isolation
import native
import observability
import prerequisites as gates
import protection
import verification


def feature(identifier, dependencies=(), **fields):
    return {
        "id": identifier, "name": f"Feature {identifier}", "status": "pending",
        "description": "Fixture plan", "acceptanceCriteria": ["Fixture accepted"],
        "dependencies": list(dependencies), **fields,
    }


def arguments(**overrides):
    return argparse.Namespace(**{
        "feature": None, "milestone": None, "max_iterations": 1,
        "model": "mock", "effort": "medium", "timeout": 10, "autocommit": False,
        "init": False, "resume_verification": None, "confirm_manual": None,
        "attest_live": False, "check_isolation": False, **overrides,
    })


def record():
    return {"completed": [], "verified": [], "commits": [], "coding_sessions": 0, "features": []}


class FakeRunner:
    image = "synthetic-image"
    mode = "isolated"

    def __init__(self, actions=(), *, verification_exit=0, packages=(), available=True):
        self.actions = iter(actions)
        self.verification_exit = verification_exit
        self.packages = packages
        self.present = available
        self.calls = []

    def available(self):
        return self.present

    def check(self, workspace, policy):
        self.calls.append("probe")

    def confine(self, workspace, policy):
        return []

    def execute(self, workspace, policy, command, timeout, **_):
        self.calls.append(command[-1] if command[0] != "codex" else "agent")
        if command[0] == "codex":
            next(self.actions)(workspace)
        elif command[-1] == "preflight":
            return 0, json.dumps({name: [] for name in self.packages}).encode()
        elif command[-1] == "verify":
            return self.verification_exit, None
        return 0, None


class HarnessTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name).resolve() / "repo"
        self.root.mkdir()
        self.owner = gates.OwnerState(self.root.parent / "owner")
        self.plan = self.root / ".agent/feature_list.json"
        self.progress = self.root / ".agent/progress.md"
        self.prompt = self.root / ".agent/coding.md"
        self.plan.parent.mkdir()
        self.progress.write_text("Existing progress\n")
        self.prompt.write_text("Implement a fixture.\n")
        (self.root / "README.md").write_text("Baseline\n")
        (self.root / "scripts").mkdir()
        for name in ("autonomous_agent.py", "verification.py", "isolated_checks.py", "isolation.py", "prerequisites.py", "native.py", "protection.py", "observability.py", "confinement.py", "mcp_server.py"):
            (self.root / "scripts" / name).write_text("trusted policy\n")
        self.git("init", "-q")
        self.git("config", "user.name", "Harness fixture")
        self.git("config", "user.email", "fixture@example.invalid")
        for module, values in (
            (harness, {"ROOT": self.root, "FEATURE_FILE": self.plan, "PROGRESS_FILE": self.progress, "CODING_PROMPT": self.prompt}),
            (verification, {"ROOT": self.root}),
        ):
            mock = patch.multiple(module, **values)
            mock.start()
            self.addCleanup(mock.stop)

    def git(self, *command):
        return subprocess.check_output(["git", *command], cwd=self.root, text=True).strip()

    def baseline(self, features):
        self.plan.write_text(json.dumps(features))
        self.git("add", ".")
        self.git("commit", "-qm", "fixture baseline")

    def session(self, runner, **kwargs):
        execution = record()
        with contextlib.redirect_stdout(io.StringIO()):
            result = harness.run_sessions(arguments(**kwargs), self.owner, runner, execution)
        return result, execution

    def ready(self, identifier):
        def action(workspace):
            path = workspace / ".agent/feature_list.json"
            data = json.loads(path.read_text())
            next(item for item in data if item["id"] == identifier)["status"] = "ready"
            path.write_text(json.dumps(data))
            with (workspace / ".agent/progress.md").open("a") as output:
                output.write(f"Implemented {identifier}\n")
            (workspace / "README.md").write_text(f"Work for {identifier}\n")
        return action

    def test_legacy_definitions_and_completed_features_preserved(self):
        actual = json.loads((PROJECT / ".agent/feature_list.json").read_text())
        before = json.loads(subprocess.check_output(
            ["git", "show", "HEAD:.agent/feature_list.json"], cwd=PROJECT
        ))
        harness.validate_features(actual)
        self.assertEqual(before[:41], actual[:41])
        design_criteria = {
            "F047": "Follow design v0.2 docs/design/modules/calendar.md and mockup screens calendar and calendar-week; use the shared semantic tokens and accessible subview navigation.",
            "F052": "Follow design v0.2 docs/design/modules/weather.md and mockup screens weather and weather-week; use the shared semantic tokens and accessible subview navigation.",
            "F055": "Follow design v0.2 docs/design/modules/productivity.md and mockup screen priorities; use shared semantic tokens and accessible subview navigation without altering timer restart behavior.",
            "F059": "Follow design v0.2 docs/design/modules/fitness.md and mockup screens fitness, fitness-nutrition and fitness-training; use shared semantic tokens and accessible subview navigation, with meaningful chart units and date ranges.",
            "F063": "Follow design v0.2 docs/design/modules/investments.md and mockup screens investments and investment-history; use shared semantic tokens and accessible subview navigation, and test read-only instrument detail and market status.",
        }
        actual_by_id = {item["id"]: item for item in actual}
        for old in before:
            new = actual_by_id[old["id"]]
            expected = copy.deepcopy(old)
            for dependency in (["F081", "F086"] if old["id"] in design_criteria else
                               ["F092"] if old["id"] == "F075" else
                               ["F089"] if old["id"] == "F074" else []):
                if dependency not in expected["dependencies"]:
                    expected["dependencies"].append(dependency)
            if old["id"] in design_criteria and design_criteria[old["id"]] not in expected["acceptanceCriteria"]:
                expected["acceptanceCriteria"].append(design_criteria[old["id"]])
            self.assertEqual({key: new[key] for key in expected if key != "status"},
                             {key: value for key, value in expected.items() if key != "status"})
            if old["status"] == "complete":
                self.assertEqual(new["status"], "complete")
        harness.validate_features([feature("F001")])

    def test_feature_metadata_rejects_commands_and_cross_feature_identifiers(self):
        for metadata in ({"verification": ["curl https://invalid"]}, {"approvals": ["spotify.oauth.pkce"]},
                         {"manual": "manual"}, {"other": []}):
            with self.subTest(metadata=metadata), self.assertRaises(RuntimeError):
                harness.validate_features([feature("F046", gates=metadata)])

    def test_oauth_platform_gates_cannot_be_omitted(self):
        definitions = json.loads((PROJECT / ".agent/feature_list.json").read_text())
        for identifier in ("F079", "F080"):
            item = next(row for row in definitions if row["id"] == identifier)
            self.assertIn("manual", item["gates"])
            without_manual = {**item, "gates": {key: value for key, value in item["gates"].items() if key != "manual"}}
            with self.subTest(feature=identifier), self.assertRaises(RuntimeError):
                gates.validate_metadata(without_manual)

    def test_design_owner_gate_cannot_be_omitted(self):
        definitions = json.loads((PROJECT / ".agent/feature_list.json").read_text())
        item = next(row for row in definitions if row["id"] == "F092")
        self.assertEqual(item["gates"]["manual"], ["design.visual"])
        without_manual = {**item, "gates": {key: value for key, value in item["gates"].items() if key != "manual"}}
        with self.assertRaises(RuntimeError):
            gates.validate_metadata(without_manual)
        with self.assertRaises(RuntimeError):
            gates.validate_metadata({**item, "gates": {**item["gates"], "manual": ["release.software"]}})

    def test_design_acceptance_waits_for_explicit_owner_confirmation(self):
        item = feature("F092", gates={"manual": ["design.visual"]})
        self.baseline([feature("F001", status="complete"), item])
        _, execution = self.session(FakeRunner([self.ready("F092")]), autocommit=True)
        self.assertFalse(execution["completed"])
        self.assertEqual(harness.load_features()[1]["status"], "awaiting_manual_verification")
        with contextlib.redirect_stdout(io.StringIO()):
            harness.confirm_manual(arguments(feature="F092", confirm_manual="F092", autocommit=True),
                                   harness.load_features(), self.owner, FakeRunner(), record())
        self.assertEqual(harness.load_features()[1]["status"], "complete")

    def test_committed_design_is_readable_but_protected_in_disposable_checkout(self):
        design = self.root / "docs/design/modules"
        design.mkdir(parents=True)
        (design / "home.md").write_text("Reviewed fixture design\n")
        image = b"\x89PNG\r\n\x1a\n\0fixture"
        (design.parent / "reference.png").write_bytes(image)
        self.baseline([feature("F046")])
        workspace = self.root.parent / "candidate"
        isolation.workspace_copy(self.root, workspace)
        self.assertEqual((workspace / "docs/design/modules/home.md").read_text(), "Reviewed fixture design\n")
        self.assertEqual((workspace / "docs/design/reference.png").read_bytes(), image)
        for name in ("docs/design/modules/home.md", "docs/design/reference.png"):
            with self.assertRaisesRegex(RuntimeError, "Protected"):
                harness.check_paths({name})

    def test_dependency_order_and_selection(self):
        plan = [feature("F042", gates={"approvals": ["spotify.oauth.pkce"]}),
                feature("F043", ["F042"]), feature("F046", milestone="calendar"),
                feature("F051", milestone="weather")]
        self.baseline(plan)
        rows, _ = harness.assessment(plan, arguments(), self.owner, {}, FakeRunner(), harness.worktree_entries(self.root))
        self.assertEqual(["F046", "F051"], [row["feature"] for row in rows if row["eligible"]])
        for selection in ({"feature": "F046"}, {"milestone": "calendar"}):
            rows, _ = harness.assessment(plan, arguments(**selection), self.owner, {}, FakeRunner(),
                                         harness.worktree_entries(self.root))
            self.assertEqual(["F046"], [row["feature"] for row in rows])

    def test_default_order_prioritizes_design_without_blocking_independent_work(self):
        plan = json.loads((PROJECT / ".agent/feature_list.json").read_text())
        for identifier in ("F046", "F051", "F058", "F062", "F076",
                           "F081", "F056", "F082", "F083", "F085", "F086", "F084"):
            next(item for item in plan if item["id"] == identifier)["status"] = "pending"
        self.baseline(plan)
        runner = FakeRunner()

        def eligible(**selection):
            rows, _ = harness.assessment(plan, arguments(**selection), self.owner, {}, runner,
                                         harness.worktree_entries(self.root))
            return [row["feature"] for row in rows if row["eligible"]]

        self.assertEqual(eligible()[0], "F081")
        for identifier in ("F046", "F051", "F058", "F062", "F076"):
            self.assertIn(identifier, eligible())
            self.assertEqual(eligible(feature=identifier), [identifier])

        for completed, expected in (("F081", "F056"), ("F056", "F082"),
                                    ("F082", "F083"), ("F083", "F085"),
                                    ("F085", "F086"), ("F086", "F084")):
            next(item for item in plan if item["id"] == completed)["status"] = "complete"
            self.assertEqual(eligible()[0], expected)

        next(item for item in plan if item["id"] == "F083")["status"] = "blocked"
        next(item for item in plan if item["id"] == "F085")["status"] = "pending"
        next(item for item in plan if item["id"] == "F086")["status"] = "pending"
        self.assertEqual(eligible()[0], "F085")
        self.assertNotIn("F084", eligible())
        self.assertIn("F046", eligible())
        for identifier in ("F081", "F056", "F082", "F083", "F085", "F086", "F084"):
            next(item for item in plan if item["id"] == identifier)["status"] = "blocked"
        self.assertEqual(eligible()[0], "F046")
        self.assertIn("F076", eligible())

    def test_default_session_assigns_reviewed_design_foundation_first(self):
        plan = json.loads((PROJECT / ".agent/feature_list.json").read_text())
        next(item for item in plan if item["id"] == "F081")["status"] = "pending"
        self.baseline(plan)
        _, execution = self.session(FakeRunner([self.ready("F081")]))
        self.assertEqual(execution["verified"], ["F081"])
        self.assertEqual(execution["coding_sessions"], 1)

    def test_missing_invalid_expired_revoked_and_changed_approval(self):
        item = feature("F042", gates={"approvals": ["spotify.oauth.pkce"]})
        identifier = "spotify.oauth.pkce"
        self.assertEqual(gates.approval_state({}, identifier, item), "missing")
        self.assertEqual(gates.approval_state({identifier: []}, identifier, item), "invalid")
        approval = gates.grant_approval(identifier, item, None, 1)
        records = {identifier: approval}
        self.assertEqual(gates.approval_state(records, identifier, item), "valid")
        self.assertEqual(gates.approval_state(records, identifier, {**item, "acceptanceCriteria": ["changed"]}), "invalid")
        self.assertEqual(gates.approval_state({identifier: {**approval, "scope": "changed"}}, identifier, item), "invalid")
        self.assertEqual(gates.approval_state({identifier: {**approval, "revoked": True}}, identifier, item), "revoked")
        expired = {**approval, "expires": "2000-01-01T00:00:00+00:00"}
        self.assertEqual(gates.approval_state({identifier: expired}, identifier, item), "expired")

    def test_config_parsing_and_presence_without_values_or_authorization(self):
        path = self.owner.directory / "config.json"
        self.assertEqual(gates.config_state(path, "spotify.local"), "missing")
        self.owner.directory.mkdir()
        for invalid in ("no json", "[]", '{"spotify": "invalid"}'):
            path.write_text(invalid)
            self.assertEqual(gates.config_state(path, "spotify.local"), "invalid")
        self.owner.write("config", {"spotify": {"client_id": gates.PLACEHOLDER, "redirect_uri": gates.CALLBACK}})
        self.assertEqual(gates.config_state(path, "spotify.local"), "missing")
        self.owner.write("config", {"spotify": {"client_id": "a" * 32, "redirect_uri": None}})
        self.assertEqual(gates.config_state(path, "spotify.local"), "invalid")
        self.owner.write("config", {"spotify": {"client_id": "a" * 32, "redirect_uri": gates.CALLBACK}})
        self.assertEqual(gates.config_state(path, "spotify.local"), "valid")
        issues = gates.gate_issues(feature("F045", gates={"config": ["spotify.local"],
                                                        "authorization": ["spotify.access"]}), self.owner, {})
        self.assertEqual([item["category"] for item in issues], ["authorization"])
        self.assertNotIn("a" * 32, json.dumps(issues))

    def test_opt_in_and_package_wait_are_separate(self):
        item = feature("F066", gates={"optIn": ["holdings.opt-in"], "packages": ["frontend.locked"]})
        issues = gates.gate_issues(item, self.owner, {"frontend.locked": ("missing", "npm ci")})
        self.assertEqual([item["category"] for item in issues], ["optional", "preflight"])

    def test_dry_run_status_and_owner_report_do_not_launch(self):
        self.baseline([feature("F042", gates={"approvals": ["spotify.oauth.pkce"]}), feature("F046")])
        for command in ("--dry-run", "--status", "--list-blocked"):
            runner = FakeRunner(available=False)
            output = io.StringIO()
            with patch.object(harness, "OwnerState", return_value=self.owner), patch.object(
                harness, "Runner", return_value=runner
            ), contextlib.redirect_stdout(output):
                self.assertEqual(harness.main(["--mode", "isolated", command]), 0)
            self.assertFalse(runner.calls)
            self.assertIn("--approve spotify.oauth.pkce", output.getvalue())
            self.assertIn("Coding sessions: 0", output.getvalue())

    def test_skip_gated_and_continue_independent_with_checkpoint(self):
        self.baseline([feature("F042", gates={"approvals": ["spotify.oauth.pkce"]}),
                       feature("F046"), feature("F047", ["F046"])])
        outcome, execution = self.session(FakeRunner([self.ready("F046"), self.ready("F047")]),
                                          max_iterations=2, autocommit=True)
        self.assertEqual(outcome, "iteration limit reached")
        self.assertEqual(execution["completed"], ["F046", "F047"])
        self.assertEqual(execution["coding_sessions"], 2)
        self.assertEqual(len(execution["commits"]), 2)
        self.assertFalse(self.git("status", "--porcelain"))

    def test_structured_report_persists_and_unchanged_run_skips(self):
        self.baseline([feature("F046"), feature("F051")])

        def blocked(workspace):
            (workspace / ".agent/blocker.json").write_text(json.dumps({
                "feature": "F046", "prerequisite": "dependency.unavailable",
            }))

        outcome, execution = self.session(FakeRunner([blocked, self.ready("F051")]), max_iterations=2, autocommit=True)
        self.assertEqual(execution["completed"], ["F051"])
        self.assertEqual(execution["coding_sessions"], 2)
        self.assertEqual(outcome, "iteration limit reached")
        next_outcome, next_execution = self.session(FakeRunner())
        self.assertEqual(next_outcome, "no eligible work")
        self.assertEqual(next_execution["coding_sessions"], 0)
        self.assertEqual(self.owner.read("blockers")["F046"]["id"], "dependency.unavailable")

    def test_no_eligible_and_preflight_wait_use_no_iterations(self):
        self.baseline([feature("F046", gates={"packages": ["frontend.locked"]})])
        result, execution = self.session(FakeRunner(packages=["frontend.locked"]))
        self.assertEqual(result, "no eligible work")
        self.assertEqual(execution["coding_sessions"], 0)
        self.assertEqual(execution["features"][0]["issues"][0]["id"], "frontend.locked")

    def test_unavailable_runner_fails_closed(self):
        self.baseline([feature("F046")])
        result, execution = self.session(FakeRunner(available=False))
        self.assertEqual(result, "waiting for isolation")
        self.assertEqual(execution["coding_sessions"], 0)

    def test_unexpected_verification_failure_keeps_owner_tree_clean(self):
        self.baseline([feature("F046"), feature("F051")])
        runner = FakeRunner([self.ready("F046")], verification_exit=1)
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(RuntimeError, "verification failed"):
            harness.run_sessions(arguments(max_iterations=2, autocommit=True), self.owner, runner, record())
        self.assertEqual(runner.calls.count("agent"), 1)
        self.assertFalse(self.git("status", "--porcelain"))
        self.assertEqual(harness.load_features()[0]["status"], "pending")

    def test_dirty_tree_and_protected_changes_stop(self):
        self.baseline([feature("F046")])
        (self.root / "README.md").write_text("Owner change\n")
        with self.assertRaisesRegex(RuntimeError, "uncommitted"):
            self.session(FakeRunner())
        self.assertEqual((self.root / "README.md").read_text(), "Owner change\n")
        self.git("checkout", "--", "README.md")

        def protected(workspace):
            (workspace / "scripts/verification.py").write_text("altered")

        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(RuntimeError, "Protected"):
            self.session(FakeRunner([protected]))
        self.assertFalse(self.git("status", "--porcelain"))

    def test_application_scripts_and_policy_are_shared_with_checkpoint(self):
        for name in ("scripts/app/start.sh", "scripts/deployment/package.sh", "backend/app.cs",
                     "tests/app.test.ts", "README.md", "requirements-app.txt"):
            if name == "requirements-app.txt":
                self.assertFalse(protection.is_allowed_path(name))
                continue
            self.assertTrue(protection.is_allowed_path(name), name)
            self.assertTrue(verification.is_allowed_path(name), name)
        for name in ("scripts/verification.py", "scripts/protection.py", "scripts/runner.Dockerfile",
                     "tests/harness/test_harness.py", "docs/decisions/x.md", "docs/design/README.md",
                     "docs/design/mockups/index.html", "AGENTS.md",
                     "frontend/.GITATTRIBUTES", "backend/.gitmodules", ".agent/prompts/coding.md",
                     "requirements.txt"):
            with self.subTest(path=name), self.assertRaisesRegex(RuntimeError, re.escape(name)):
                harness.check_paths({name})
            self.assertFalse(verification.is_allowed_path(name))
        self.assertIn("scripts/deployment/", protection.prompt_policy())

    def test_application_script_is_verified_and_checkpointed(self):
        self.baseline([feature("F046")])

        def action(workspace):
            self.ready("F046")(workspace)
            script = workspace / "scripts/deployment/start.sh"
            script.parent.mkdir(parents=True)
            script.write_text("#!/bin/sh\nexit 0\n")

        _, execution = self.session(FakeRunner([action]), autocommit=True)
        self.assertEqual(execution["completed"], ["F046"])
        self.assertEqual((self.root / "scripts/deployment/start.sh").read_text(), "#!/bin/sh\nexit 0\n")
        self.assertFalse(self.git("status", "--porcelain"))

    def test_git_metadata_diagnostic_identifies_changed_path(self):
        self.baseline([feature("F046")])

        def action(workspace):
            self.ready("F046")(workspace)
            (workspace / ".git/info/exclude").write_text("*\n")

        with self.assertRaisesRegex(RuntimeError, r"\.git/info/exclude.*Git metadata"):
            self.session(FakeRunner([action]))
        self.assertFalse(self.git("status", "--porcelain"))

    def test_ignore_additions_do_not_hide_tracked_or_candidate_files(self):
        (self.root / ".gitignore").write_text("*.log\n")
        (self.root / "backend").mkdir()
        (self.root / "backend/app.cs").write_text("fixture\n")
        self.baseline([feature("F046")])
        workspace, _ = harness.prepare_checkout(self.root.parent)
        before = harness.worktree_entries(self.root)
        ignore = workspace / ".gitignore"
        ignore.write_text("*.log\n*.cache\n")
        after = harness.worktree_entries(workspace, extra=True)
        harness.check_ignore_integrity(workspace, before, after)
        ignore.write_text("*.log\nbackend/\n")
        (workspace / "backend/hidden.cs").write_text("new file\n")
        after = harness.worktree_entries(workspace, extra=True)
        self.assertIn("backend/hidden.cs", after)
        with self.assertRaisesRegex(RuntimeError, "backend/"):
            harness.check_ignore_integrity(workspace, before, after)
        ignore.write_text("*.log\nscripts/verification.py\n")
        after = harness.worktree_entries(workspace, extra=True)
        with self.assertRaisesRegex(RuntimeError, "scripts/verification.py"):
            harness.check_ignore_integrity(workspace, before, after)
        ignore.write_text("*.cache\n")
        after = harness.worktree_entries(workspace, extra=True)
        with self.assertRaisesRegex(RuntimeError, "existing rules"):
            harness.check_ignore_integrity(workspace, before, after)

    def test_existing_ignore_rules_do_not_hide_protected_or_credential_files(self):
        (self.root / ".gitignore").write_text("*.log\n.env\n")
        self.baseline([feature("F046")])
        workspace, _ = harness.prepare_checkout(self.root.parent)
        (workspace / ".agent/prompts").mkdir()
        (workspace / ".agent/prompts/hidden.log").write_text("fixture")
        (workspace / "scripts/hidden.log").write_text("fixture")
        (workspace / ".env").write_text("synthetic")
        entries = harness.worktree_entries(workspace, extra=True)
        for name in (".agent/prompts/hidden.log", "scripts/hidden.log", ".env"):
            self.assertIn(name, entries)
            with self.assertRaisesRegex(RuntimeError, re.escape(name)):
                harness.check_paths({name})

    def test_retention_and_explicit_reverification_do_not_import(self):
        self.baseline([feature("F046")])
        runner = FakeRunner([self.ready("F046")], verification_exit=1)
        execution = record()
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(RuntimeError, "verification failed"):
            harness.run_sessions(arguments(retain_failed_candidate=True), self.owner, runner, execution)
        destination = Path(execution["retained_candidates"][0])
        log = Path(execution["session_logs"][0]).read_text()
        self.assertIn("coding: started", log)
        self.assertIn("verification: failed", log)
        self.assertEqual(destination.stat().st_mode & 0o777, 0o700)
        self.assertEqual((destination / "files/README.md").stat().st_mode & 0o777, 0o600)
        self.assertEqual((self.root / "README.md").read_text(), "Baseline\n")
        options = arguments(verify_retained_candidate=destination.name)
        result = record()
        with contextlib.redirect_stdout(io.StringIO()):
            outcome = harness.verify_retained(options, self.owner, FakeRunner(), result)
        self.assertIn("no changes imported", outcome)
        self.assertEqual(result["verified"], ["F046"])
        self.assertEqual(harness.load_features()[0]["status"], "pending")
        self.assertFalse(self.git("status", "--porcelain"))
        (destination / "files/README.md").write_text("tampered")
        with self.assertRaisesRegex(RuntimeError, "changed after retention"):
            harness.verify_retained(options, self.owner, FakeRunner(), record())

    def test_retained_verification_enforces_approval_and_dependencies(self):
        plan = [feature("F042", gates={"approvals": ["spotify.oauth.pkce"]}),
                feature("F046", ["F042"])]
        self.baseline(plan)
        self.owner.write("approvals", {"spotify.oauth.pkce": gates.grant_approval(
            "spotify.oauth.pkce", plan[0], None, None)})
        execution = record()
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(RuntimeError, "verification failed"):
            harness.run_sessions(arguments(retain_failed_candidate=True), self.owner,
                                 FakeRunner([self.ready("F042")], verification_exit=1), execution)
        candidate = Path(execution["retained_candidates"][0])
        self.owner.write("approvals", {})
        with self.assertRaisesRegex(RuntimeError, "prerequisites"):
            harness.verify_retained(arguments(verify_retained_candidate=candidate.name),
                                    self.owner, FakeRunner(), record())
        self.assertEqual(harness.load_features()[1]["status"], "pending")

    def test_codex_output_is_allowlisted_and_heartbeat_is_private(self):
        now = [0]
        with contextlib.redirect_stdout(io.StringIO()) as output:
            log = observability.SessionLog(self.owner.directory, "F042", 90, clock=lambda: now[0])
            log.line(b'{"type":"item.completed","item":{"type":"agent_message","text":"access_token=secret"}}')
            log.line(b'{"type":"turn.completed","usage":{"input_tokens":42,"output_tokens":5},"token":"secret"}')
            log.line(b'{"type":["synthetic-secret"]}')
            log.line(b'not-json-secret')
            now[0] = 30
            log.heartbeat()
            log.close()
        saved = log.path.read_text()
        self.assertEqual(log.path.stat().st_mode & 0o777, 0o600)
        self.assertNotIn("secret", saved + output.getvalue())
        self.assertIn('"input_tokens": 42', saved)
        self.assertIn('"elapsed_seconds": 30', saved)
        self.assertIn("coding: heartbeat", saved)

    def test_event_modes_are_readable_bounded_and_flushed(self):
        class Output(io.StringIO):
            def __init__(self):
                super().__init__()
                self.flushes = 0

            def flush(self):
                self.flushes += 1
                super().flush()

        now = [0]
        for mode in ("readable", "verbose", "json", "quiet"):
            with self.subTest(mode=mode):
                output = Output()
                with contextlib.redirect_stdout(output):
                    log = observability.SessionLog(self.owner.directory, "F042", 90, clock=lambda: now[0],
                                                   output=mode)
                    start = b'{"type":"item.started","item":{"id":"a","type":"command_execution","command":"npm test"}}'
                    log.line(start)
                    log.line(start)
                    now[0] += 2
                    log.line(b'{"type":"item.completed","item":{"id":"a","type":"command_execution",'
                             b'"command":"npm test","exit_code":0,"aggregated_output":'
                             b'"Build succeeded.\\n0 Warning(s)\\nsecret-value"}}')
                    log.line(b'{"type":"item.completed","item":{"id":"b","type":"agent_message",'
                             b'"text":"Bearer raw-secret \\u001b[31m"}}')
                    log.line(b'{"type":"item.completed","item":{"id":"c","type":"reasoning","text":"private trace"}}')
                    log.line(b'{"type":"item.completed","item":{"id":"d","type":"file_change",'
                             b'"changes":[{"kind":"add","path":"private-name"}]}}')
                    now[0] += 30
                    log.heartbeat()
                    log.close()
                result = output.getvalue()
                saved = log.path.read_text()
                self.assertGreater(output.flushes, 0)
                for secret in ("raw-secret", "secret-value", "private trace", "private-name", "\x1b"):
                    self.assertNotIn(secret, result + saved)
                self.assertEqual(saved.count('"stage": "coding: activity started"'), 1)
                self.assertIn('"duration_ms": 2000', saved)
                self.assertIn('"changed_files": 1', saved)
                self.assertIn('"remaining_seconds": 58', saved)
                self.assertIn('"verbose_output": "0 Warning(s)"', saved)
                if mode == "json":
                    self.assertTrue(all(isinstance(json.loads(line), dict) for line in result.splitlines()))
                elif mode == "quiet":
                    self.assertNotIn("activity started", result)
                else:
                    self.assertIn("activity started", result)
                    self.assertIn("npm test", result)
                    self.assertNotIn('"stage":', result)
                if mode == "verbose":
                    self.assertIn("Build succeeded.", result)

    def test_test_tool_outcomes_are_shown_without_tool_output(self):
        def call(identifier, server, text):
            return json.dumps({"type": "item.completed", "item": {
                "id": identifier, "type": "mcp_tool_call", "server": server, "tool": "test_browser",
                "result": {"content": [{"type": "text", "text": text}]}}}).encode()

        with contextlib.redirect_stdout(io.StringIO()) as output:
            log = observability.SessionLog(self.owner.directory, "F082", 90)
            log.line(call("a", "smartdesk", "test_browser: FAILED (7s, call 1 of 6)\nprivate detail"))
            log.line(call("b", "other", "test_browser: PASSED"))
            log.close()
        self.assertIn("test_browser", output.getvalue())
        self.assertIn("FAILED", output.getvalue())
        saved = log.path.read_text()
        self.assertNotIn("private detail", saved)
        self.assertNotIn("PASSED", saved)

    def test_progress_updates_are_marked_screened_and_bounded(self):
        def message(identifier, text):
            return json.dumps({"type": "item.completed",
                               "item": {"id": identifier, "type": "agent_message", "text": text}}).encode()

        unsafe = [
            "access_token=hunter2hunter2", "The password is hunter2", "Token: abc", "AKIAABCDEFGHIJKLMNOP",
            "Fixture value a1b2c3d4e5f6a7b8c9d0e1f2", "Opened https://example.test/callback",
            "Read /Users/someone/notes", "Mail person@example.test", "Ran echo $HOME", '{"refresh":"x"}',
            "x" * 201,
        ]
        for mode in ("readable", "verbose", "json", "quiet"):
            with self.subTest(mode=mode), contextlib.redirect_stdout(io.StringIO()) as output:
                log = observability.SessionLog(self.owner.directory, "F082", 90, output=mode)
                log.line(message("a", "PROGRESS: Added the settings endpoint\u2019s validation; 12 tests pass"))
                log.line(message("b", "unmarked private narrative"))
                for index, text in enumerate(unsafe):
                    log.line(message(f"u{index}", "PROGRESS: " + text))
                    log.line(message(f"v{index}", "PROGRESS: Separator"))
                todo = {"type": "item.updated", "item": {"id": "t", "type": "todo_list", "items": [
                    {"text": "Read the specification", "completed": True},
                    {"text": "Add regression tests", "completed": False}]}}
                log.line(json.dumps(todo).encode())
                log.line(json.dumps(todo).encode())
                for index in range(60):
                    log.line(message(f"n{index}", f"PROGRESS: Step {index}"))
                log.close()
                saved = log.path.read_text()
                result = output.getvalue()
                for hidden in ("hunter2", "Token: abc", "AKIA", "a1b2c3", "example.test", "/Users/someone",
                               "echo", "refresh", "x" * 201, "private narrative"):
                    self.assertNotIn(hidden, saved)
                    if mode != "readable":
                        self.assertNotIn(hidden, result)
                self.assertIn("endpoint's validation; 12 tests pass", saved)
                self.assertIn("[update withheld]", saved)
                self.assertEqual(saved.count("Plan 1/2 done; next: Add regression tests"), 1)
                self.assertEqual(saved.count('"stage": "coding: progress"'), observability.MAX_UPDATES + 1)
                if mode == "quiet":
                    self.assertNotIn("progress", result)
                else:
                    self.assertIn("12 tests pass", result)
                if mode == "readable":
                    self.assertIn("F082 | coding: progress", result)
                    self.assertNotIn("[message withheld]", result)

    def test_readable_mode_omits_withheld_tool_noise(self):
        with contextlib.redirect_stdout(io.StringIO()) as output:
            log = observability.SessionLog(self.owner.directory, "F082", 90)
            log.line(b'{"type":"item.completed","item":{"id":"a","type":"command_execution",'
                     b'"command":"cat private","exit_code":1}}')
            log.line(b'{"type":"item.completed","item":{"id":"b","type":"agent_message","text":"hello"}}')
            log.close()
        self.assertNotIn("withheld", output.getvalue())
        self.assertIn("[command withheld]", log.path.read_text())

    def test_json_terminal_wraps_summary_and_flushes(self):
        sink = io.StringIO()
        terminal = observability.JsonTerminal(sink)
        with contextlib.redirect_stdout(terminal):
            print("Status: pending", flush=True)
            print('{"timestamp":"now","feature":"F042","stage":"coding: started"}', flush=True)
        terminal.finish()
        rows = [json.loads(line) for line in sink.getvalue().splitlines()]
        self.assertEqual(rows[0]["message"], "Status: pending")
        self.assertEqual(rows[1]["feature"], "F042")

    def test_json_mode_wraps_complete_status_output(self):
        self.baseline([feature("F046")])
        output = io.StringIO()
        with patch.object(harness, "OwnerState", return_value=self.owner), patch.object(
            harness, "Runner", return_value=FakeRunner(available=False)
        ), contextlib.redirect_stdout(output):
            self.assertEqual(harness.main(["--mode", "isolated", "--status", "--output", "json"]), 0)
        self.assertTrue(all(isinstance(json.loads(line), dict) for line in output.getvalue().splitlines()))

    def test_json_mode_wraps_a_complete_fake_checkpoint(self):
        self.baseline([feature("F046")])
        output = io.StringIO()
        runner = FakeRunner([self.ready("F046")])
        with patch.object(harness, "OwnerState", return_value=self.owner), patch.object(
            harness, "Runner", return_value=runner
        ), contextlib.redirect_stdout(output):
            self.assertEqual(harness.main(
                ["--mode", "isolated", "--feature", "F046", "--autocommit", "--output", "json"]), 0)
        events = [json.loads(line) for line in output.getvalue().splitlines()]
        self.assertTrue(any(event.get("stage") == "preparation: session" for event in events))
        self.assertTrue(any("Commits:" in event.get("message", "") for event in events))
        self.assertEqual(harness.load_features()[0]["status"], "complete")
        self.assertFalse(self.git("status", "--porcelain"))

    def test_untrusted_failure_paths_are_not_printed(self):
        self.baseline([feature("F046")])
        known = "Protected-file modification detected: 'scripts/verification.py' (governance)."
        unknown = "Protected-file modification detected: 'scripts/access_token_secret-value' (governance)."
        self.assertIn("scripts/verification.py", harness.safe_failure_detail(known))
        self.assertNotIn("secret-value", harness.safe_failure_detail(unknown))
        self.assertIn("withheld", harness.safe_failure_detail(unknown))

    def test_failed_candidate_default_metadata_and_explicit_opt_out(self):
        self.baseline([feature("F046")])
        for options, expect_metadata in (({}, True), ({"no_retain_failed_candidate": True}, False)):
            execution = record()
            with self.subTest(options=options), contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(
                RuntimeError, "verification failed"
            ):
                harness.run_sessions(arguments(**options), self.owner,
                                     FakeRunner([self.ready("F046")], verification_exit=1), execution)
            paths = execution.get("retained_metadata", [])
            self.assertEqual(bool(paths), expect_metadata)
            if paths:
                directory = Path(paths[0])
                self.assertFalse((directory / "files").exists())
                self.assertFalse((directory / "manifest.json").exists())
                self.assertEqual(json.loads((directory / "metadata.json").read_text())["changed_file_count"], 3)
                with self.assertRaisesRegex(RuntimeError, "unavailable or unsafe"):
                    harness.verify_retained(arguments(verify_retained_candidate=directory.name),
                                            self.owner, FakeRunner(), record())
        self.assertFalse(self.git("status", "--porcelain"))

    def test_successful_iterations_commit_and_leave_the_checkout_clean(self):
        self.baseline([feature("F046"), feature("F051")])
        _, execution = self.session(FakeRunner([self.ready("F046"), self.ready("F051")]),
                                    max_iterations=2, autocommit=True)
        self.assertEqual(execution["verified"], ["F046", "F051"])
        self.assertEqual(self.git("rev-parse", "--short", "HEAD"),
                         self.git("rev-parse", "--short", execution["commits"][-1]))
        self.assertEqual(self.git("rev-list", "--count", "HEAD"), "3")
        self.assertFalse(self.git("status", "--porcelain", "--untracked-files=all"))

    def test_owner_checkout_edit_during_coding_is_preserved_and_reported(self):
        self.baseline([feature("F046")])
        head = self.git("rev-parse", "HEAD")

        def action(workspace):
            self.ready("F046")(workspace)
            (self.root / "README.md").write_text("Concurrent owner edit\n")
            (self.root / "private-name.txt").write_text("Concurrent new file\n")

        runner = FakeRunner([action])
        execution = record()
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaises(RuntimeError) as failure:
            harness.run_sessions(arguments(autocommit=True, retain_failed_candidate=True),
                                 self.owner, runner, execution)
        message = str(failure.exception)
        self.assertIn("while the run was in progress", message)
        self.assertIn("Changed committed files: README.md.", message)
        self.assertIn("New files (names withheld): 1.", message)
        self.assertNotIn("private-name", message)
        self.assertNotIn("verify", runner.calls)
        self.assertEqual(self.git("rev-parse", "HEAD"), head)
        self.assertEqual((self.root / "README.md").read_text(), "Concurrent owner edit\n")
        self.assertEqual(harness.load_features()[0]["status"], "pending")
        self.assertEqual(len(execution["retained_candidates"]), 1)

    def test_source_retention_refuses_sensitive_content(self):
        self.baseline([feature("F046")])

        def action(workspace):
            self.ready("F046")(workspace)
            (workspace / "README.md").write_text('access_token = "synthetic-secret-value"')

        execution = record()
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(RuntimeError, "verification failed"):
            harness.run_sessions(arguments(retain_failed_candidate=True), self.owner,
                                 FakeRunner([action], verification_exit=1), execution)
        directory = Path(execution["retained_metadata"][0])
        self.assertFalse((directory / "files").exists())
        self.assertFalse((directory / "manifest.json").exists())
        self.assertNotIn("synthetic-secret-value", (directory / "metadata.json").read_text())

    def test_retention_exempts_only_committed_fixture_lines(self):
        fixture = "const fake = { clientSecret: 'test-only-secret' };\n"
        (self.root / "frontend/tests").mkdir(parents=True, exist_ok=True)
        (self.root / "frontend/tests/ui.test.mjs").write_text(fixture)
        self.baseline([feature("F046")])
        for added, retained in (("// new case\n", True), (fixture, False),
                                ("const password = 'brand-new-value';\n", False)):
            def action(workspace):
                self.ready("F046")(workspace)
                (workspace / "frontend/tests/ui.test.mjs").write_text(fixture + added)

            execution = record()
            output = io.StringIO()
            with self.subTest(added=added), contextlib.redirect_stdout(output), self.assertRaisesRegex(
                RuntimeError, "verification failed"
            ):
                harness.run_sessions(arguments(retain_failed_candidate=True), self.owner,
                                     FakeRunner([action], verification_exit=1), execution)
            self.assertEqual("retained_candidates" in execution, retained)
            if not retained:
                self.assertIn("File: frontend/tests/ui.test.mjs", execution["retention_failure"])
                expected = ("1 (repeats a committed line), 2 (repeats a committed line)" if added == fixture
                            else "2 (new or edited)")
                self.assertTrue(execution["retention_failure"].endswith(f"Lines: {expected}"))
                self.assertNotIn("brand-new-value", output.getvalue() + execution["retention_failure"])

    def test_failed_verification_names_stage_and_committed_checkpoint_only(self):
        (self.root / "tests/browser").mkdir(parents=True, exist_ok=True)
        (self.root / "tests/browser/run_smoke.py").write_text('print("PASS: Committed step", flush=True)\n')
        self.baseline([feature("F046")])
        trusted = io.StringIO()
        with contextlib.redirect_stdout(trusted), self.assertRaises(ValueError):
            with verification.stage("browser-tests"):
                raise ValueError

        class FailingBrowser(FakeRunner):
            def execute(self, workspace, policy, command, timeout, *, observer=None, **kwargs):
                if command[-1] == "verify":
                    for line in ["PASS: Committed step", "PASS: synthetic-private-text",
                                 *trusted.getvalue().splitlines()]:
                        observer.line(line.encode() + b"\n")
                return super().execute(workspace, policy, command, timeout, **kwargs)

        execution = record()
        output = io.StringIO()
        with contextlib.redirect_stdout(output), self.assertRaisesRegex(RuntimeError, "verification failed"):
            harness.run_sessions(arguments(), self.owner,
                                 FailingBrowser([self.ready("F046")], verification_exit=1), execution)
        self.assertEqual(execution["failed_checks"]["F046"], [
            "Independent software verification (stage browser-tests; last checkpoint: PASS: Committed step)"])
        saved = Path(execution["session_logs"][-1]).read_text()
        self.assertNotIn("synthetic-private-text", saved + output.getvalue())

    def test_interruption_and_timeout_retain_metadata_without_importing(self):
        self.baseline([feature("F046")])

        for error in (KeyboardInterrupt(), subprocess.TimeoutExpired("synthetic", 1)):
            paths = []
            def action(workspace):
                paths.append(workspace)
                self.ready("F046")(workspace)
                raise error

            execution = record()
            with self.subTest(error=type(error).__name__), contextlib.redirect_stdout(io.StringIO()), self.assertRaises(
                type(error)
            ):
                harness.run_sessions(arguments(), self.owner, FakeRunner([action]), execution)
            self.assertEqual(len(execution["retained_metadata"]), 1)
            self.assertFalse(paths[0].exists())
            self.assertEqual(harness.load_features()[0]["status"], "pending")
            self.assertFalse(self.git("status", "--porcelain"))

    def test_unconfirmed_process_cleanup_skips_all_retention(self):
        self.baseline([feature("F046")])

        def action(workspace):
            self.ready("F046")(workspace)
            raise isolation.CleanupUnconfirmed("synthetic cleanup failure")

        execution = record()
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaises(isolation.CleanupUnconfirmed):
            harness.run_sessions(arguments(retain_failed_candidate=True), self.owner,
                                 FakeRunner([action]), execution)
        self.assertNotIn("retained_metadata", execution)
        self.assertNotIn("retained_candidates", execution)
        self.assertFalse(self.git("status", "--porcelain"))

    def test_sigterm_retains_metadata_and_restores_handler(self):
        self.baseline([feature("F046")])
        marker = self.root.parent / "late-child"

        def action(workspace):
            self.ready("F046")(workspace)
            timer = threading.Timer(.2, os.kill, (os.getpid(), signal.SIGTERM))
            timer.start()
            try:
                isolation.run_process(
                    [sys.executable, "-c", "import sys,time; from pathlib import Path; "
                     "time.sleep(.7); Path(sys.argv[1]).touch()", str(marker)], workspace, 10)
            finally:
                timer.cancel()

        previous = signal.getsignal(signal.SIGTERM)
        with patch.object(harness, "OwnerState", return_value=self.owner), patch.object(
            harness, "Runner", return_value=FakeRunner([action])
        ), contextlib.redirect_stdout(io.StringIO()):
            result = harness.main(["--mode", "isolated", "--feature", "F046"])
        self.assertEqual(result, 143)
        self.assertEqual(signal.getsignal(signal.SIGTERM), previous)
        saved = self.owner.read("last-run")
        self.assertEqual(saved["termination"], "interrupted")
        self.assertEqual(len(saved["retained_metadata"]), 1)
        self.assertFalse(self.git("status", "--porcelain"))
        time.sleep(.6)
        self.assertFalse(marker.exists())

    def test_streaming_process_redacts_and_keeps_timeout_cleanup(self):
        with contextlib.redirect_stdout(io.StringIO()):
            log = observability.SessionLog(self.owner.directory, "F046", 10)
            code, _ = isolation.run_process(
                [sys.executable, "-c", "print('{\"type\":\"turn.started\",\"secret\":\"abc\"}')"],
                self.root, 10, observer=log)
            log.close()
        self.assertEqual(code, 0)
        self.assertIn("turn started", log.path.read_text())
        self.assertNotIn("abc", log.path.read_text())
        with contextlib.redirect_stdout(io.StringIO()):
            log = observability.SessionLog(self.owner.directory, "F046", 1)
            with self.assertRaises(subprocess.TimeoutExpired):
                isolation.run_process([sys.executable, "-c", "import time; time.sleep(2)"],
                                      self.root, .1, observer=log)
            log.close()

    def test_offline_evidence_requires_manual_acceptance_and_detects_stale_source(self):
        item = feature("F075", gates={"manual": ["release.software"]})
        self.baseline([feature("F001", status="complete"), item, feature("F076", ["F075"])])
        _, execution = self.session(FakeRunner([self.ready("F075")]), autocommit=True)
        self.assertFalse(execution["completed"])
        self.assertEqual(harness.load_features()[1]["status"], "awaiting_manual_verification")
        self.assertIn("awaiting owner evidence", self.git("log", "-1", "--pretty=%s"))
        runner = FakeRunner()
        args = arguments(feature="F075", confirm_manual="F075", autocommit=True)
        (self.root / "README.md").write_text("Material change\n")
        self.git("add", "README.md")
        self.git("commit", "-qm", "update material")
        with self.assertRaisesRegex(RuntimeError, "stale"):
            harness.confirm_manual(args, harness.load_features(), self.owner, runner, record())
        _, retry = self.session(runner, feature="F075", resume_verification="F075", autocommit=True)
        self.assertEqual(retry["coding_sessions"], 0)
        self.assertEqual(retry["verified"], ["F075"])
        with contextlib.redirect_stdout(io.StringIO()):
            harness.confirm_manual(args, harness.load_features(), self.owner, runner, record())
        self.assertEqual(harness.load_features()[1]["status"], "complete")

    def test_candidate_diff_failure_is_rejected_before_host_import(self):
        self.baseline([feature("F046")])

        def bad_diff(workspace):
            self.ready("F046")(workspace)
            (workspace / "frontend").mkdir()
            (workspace / "frontend/example.ts").write_text("export {};  \n")

        with contextlib.redirect_stdout(io.StringIO()), self.assertRaisesRegex(RuntimeError, "Git diff"):
            self.session(FakeRunner([bad_diff]))
        self.assertFalse(self.git("status", "--porcelain"))

    def test_live_acceptance_needs_an_explicit_attestation(self):
        self.baseline([feature("F045", status="awaiting_manual_verification",
                               gates={"manual": ["spotify.live"]})])
        with self.assertRaisesRegex(RuntimeError, "--attest-live"):
            harness.confirm_manual(arguments(feature="F045", confirm_manual="F045"),
                                   harness.load_features(), self.owner, FakeRunner(), record())

    def test_mutating_owner_commands_are_rejected_in_runner(self):
        self.baseline([feature("F042", gates={"approvals": ["spotify.oauth.pkce"]})])
        is_file = Path.is_file

        def mounted(path):
            return path == Path("/policy/marker") or is_file(path)

        with patch.object(Path, "is_file", mounted), contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaises(SystemExit) as error:
                harness.main(["--approve", "spotify.oauth.pkce"])
        self.assertEqual(error.exception.code, 2)
        self.assertFalse(self.owner.directory.exists())

    def test_confidential_environment_is_filtered(self):
        with patch.dict(os.environ, {"Integrations__Spotify__ClientId": "sensitive", "NUGET_AUTH_TOKEN": "synthetic",
                                     "OPENAI_API_KEY": "synthetic", "DOCKER_HOST": "tcp://synthetic"}):
            env = isolation.controlled_env()
            self.assertTrue(all(key not in env for key in (
                "Integrations__Spotify__ClientId", "NUGET_AUTH_TOKEN", "OPENAI_API_KEY", "DOCKER_HOST"
            )))

    def test_verification_driver_imports_policy_in_isolated_python(self):
        output = subprocess.check_output(
            [sys.executable, "-I", str(PROJECT / "scripts/isolated_checks.py"), "self-check"], text=True
        )
        self.assertEqual(output.strip(), "Trusted verification policy loaded.")

    def test_installed_package_preflight_checks_declared_versions(self):
        frontend = self.root / "frontend"
        frontend.mkdir()
        manifest = {"dependencies": {"example": "1.2.3"}}
        (frontend / "package.json").write_text(json.dumps(manifest))
        (frontend / "package-lock.json").write_text(json.dumps({
            "packages": {"": manifest, "node_modules/example": {"version": "1.2.3"}}
        }))
        with patch.object(isolated_checks, "ROOT", self.root), patch.object(isolated_checks, "version_starts",
            return_value=True), patch.object(isolated_checks.subprocess, "run",
            return_value=argparse.Namespace(returncode=0)), patch.object(isolated_checks.shutil, "which", return_value="tool"):
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                isolated_checks.preflight()
            self.assertEqual(json.loads(output.getvalue())["frontend.locked"], ["example@1.2.3"])

    def test_timeout_kills_descendant_process_group(self):
        pidfile = self.root / "child.pid"
        marker = self.root / "child-still-running"
        command = [
            sys.executable, "-c",
            "import subprocess,sys,time; from pathlib import Path; "
            "child=subprocess.Popen([sys.executable,'-c',"
            "'import sys,time; from pathlib import Path; time.sleep(0.7); Path(sys.argv[1]).touch()',sys.argv[2]]); "
            "Path(sys.argv[1]).write_text(str(child.pid)); time.sleep(10)",
            str(pidfile), str(marker),
        ]
        with self.assertRaises(subprocess.TimeoutExpired):
            isolation.run_process(command, self.root, .4)
        self.assertTrue(pidfile.is_file())
        time.sleep(.6)
        self.assertFalse(marker.exists())

    def nested_tree(self, pidfile):
        """A command whose grandchild leaves its process group and keeps stdout open."""
        return [
            sys.executable, "-c",
            "import subprocess,sys,time; from pathlib import Path; "
            "child=subprocess.Popen([sys.executable,'-c','import time; time.sleep(30)'],start_new_session=True); "
            "Path(sys.argv[1]).write_text(str(child.pid)); time.sleep(30)",
            str(pidfile),
        ]

    def assert_process_gone(self, pidfile):
        pid = int(pidfile.read_text())
        for _ in range(50):
            state = subprocess.run(["ps", "-o", "stat=", "-p", str(pid)],
                                   capture_output=True, text=True).stdout.strip()
            if not state or state.startswith("Z"):
                return
            time.sleep(.1)
        os.kill(pid, 9)
        self.fail("Detached descendant survived cleanup.")

    def test_check_timeout_kills_detached_descendants_and_is_not_a_test_failure(self):
        pidfile = self.root / "grandchild.pid"
        output = io.StringIO()
        with patch.object(verification, "VERIFICATION_TIMEOUT", 3), contextlib.redirect_stdout(output), \
                self.assertRaises(subprocess.TimeoutExpired):
            with verification.stage("browser-tests"):
                verification.run_check(self.nested_tree(pidfile), cwd=self.root)
        self.assert_process_gone(pidfile)
        self.assertIn("[STAGE] browser-tests timed out", output.getvalue())
        self.assertNotIn("browser-tests failed", output.getvalue())
        observer = observability.SessionLog(self.root.parent, "F046", 60, phase="verification", output="quiet")
        for line in output.getvalue().splitlines():
            observer.line(line.encode() + b"\n")
        observer.close()
        self.assertEqual((observer.failed_stage, observer.timed_out), ("browser-tests", True))

    def test_check_failure_and_success_keep_their_results(self):
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertIn("-c", verification.run_check([sys.executable, "-c", "pass"], cwd=self.root))
            with self.assertRaises(subprocess.CalledProcessError):
                verification.run_check([sys.executable, "-c", "raise SystemExit(3)"], cwd=self.root)

    def test_runner_timeout_kills_descendants_in_other_process_groups(self):
        pidfile = self.root / "grandchild.pid"
        with self.assertRaises(subprocess.TimeoutExpired):
            isolation.run_process(self.nested_tree(pidfile), self.root, 3)
        self.assert_process_gone(pidfile)

    def test_native_verifier_resolves_symlinked_workspace_path(self):
        link = self.root.parent / "linked-workspace"
        link.symlink_to(self.root, target_is_directory=True)
        argv = ["isolated_checks.py", "--native", str(link), str(self.root), "preflight"]
        with patch.object(isolated_checks, "ROOT"), patch.object(verification, "ROOT"), \
                patch.object(verification, "BACKEND_PROJECT"), patch.object(verification, "FRONTEND"), \
                patch.object(isolated_checks, "preflight"), patch.object(sys, "argv", argv):
            isolated_checks.main()
            self.assertEqual(verification.ROOT, self.root.resolve())
            self.assertEqual(verification.BACKEND_PROJECT,
                             self.root.resolve() / "backend/SmartDeskDashboard.Api.csproj")

    def test_default_mode_uses_no_docker_and_discloses_same_user_access(self):
        self.baseline([feature("F046")])
        runner = FakeRunner(available=False)
        runner.mode = "native"
        with patch.object(harness, "OwnerState", return_value=self.owner), patch.object(
            harness, "NativeRunner", return_value=runner
        ), patch.object(harness, "Runner") as docker, contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertEqual(harness.main(["--dry-run"]), 0)
        docker.assert_not_called()
        self.assertIn("Execution mode: native", output.getvalue())
        self.assertIn("share the owner account", output.getvalue())
        self.assertEqual(runner.calls, [])

    def test_native_runs_independent_fixture_work_with_no_isolation_probe(self):
        self.baseline([
            feature("F045", gates={"manual": ["spotify.live"]}),
            feature("F046", ["F045"]), feature("F051"),
        ])
        runner = FakeRunner([self.ready("F051")])
        runner.mode = "native"
        outcome, execution = self.session(runner, autocommit=True)
        self.assertEqual(outcome, "iteration limit reached")
        self.assertEqual(runner.calls, ["preflight", "prepare", "agent", "verify"])
        self.assertEqual(execution["completed"], ["F051"])
        self.assertEqual(self.owner.read("evidence")["F051"]["execution_mode"], "native")
        self.assertEqual(harness.load_features()[0]["status"], "pending")

    def test_fixture_adapters_and_authorization_sensitive_gates(self):
        plan = json.loads((PROJECT / ".agent/feature_list.json").read_text())
        lookup = {item["id"]: item for item in plan}
        for identifier in ("F042", "F043", "F044", "F048", "F053", "F060", "F064"):
            self.assertEqual(gates.execution_issues(lookup[identifier], "native"), [], identifier)
        for identifier in ("F045", "F050", "F054", "F061", "F065", "F071", "F074", "F075"):
            self.assertIn("execution", {item["category"] for item in
                                       gates.execution_issues(lookup[identifier], "native")}, identifier)
        self.assertIn("sheets.account", lookup["F061"]["gates"]["authorization"])
        self.assertNotIn("authorization", lookup["F060"]["gates"])

    def test_live_verification_uses_owner_gates_and_never_launches_agent(self):
        item = feature("F045", gates={"manual": ["spotify.live"], "config": ["spotify.local"],
                                      "authorization": ["spotify.access"], "approvals": ["spotify.live"]})
        self.baseline([item, feature("F001", status="complete")])
        self.owner.write("config", {"spotify": {"client_id": "a" * 32, "redirect_uri": gates.CALLBACK}})
        self.owner.write("approvals", {
            key: gates.grant_approval(key, item, None, 30) for key in ("spotify.access", "spotify.live")
        })
        isolated = FakeRunner()
        self.assertEqual(self.session(isolated)[0], "no eligible work")
        local = FakeRunner()
        local.mode = "native"
        opts = {"feature": "F045", "resume_verification": "F045", "autocommit": True}
        self.assertEqual(self.session(local, **opts)[0], "verification prerequisites unavailable")
        self.assertNotIn("verify", local.calls)
        self.assertEqual(self.session(isolated, **opts)[0], "verification-only checks passed")
        self.assertEqual(isolated.calls, ["probe", "preflight", "verify"])
        self.assertEqual(harness.load_features()[0]["status"], "awaiting_manual_verification")
        args = arguments(feature="F045", confirm_manual="F045", attest_live=True, autocommit=True)
        with self.assertRaisesRegex(RuntimeError, "requires --mode isolated"):
            harness.confirm_manual(args, harness.load_features(), self.owner, local, record())
        evidence = self.owner.read("evidence")
        evidence["F045"]["execution_mode"] = "native"
        self.owner.write("evidence", evidence)
        with self.assertRaisesRegex(RuntimeError, "missing or stale"):
            harness.confirm_manual(args, harness.load_features(), self.owner, isolated, record())
        self.session(isolated, **opts)
        with contextlib.redirect_stdout(io.StringIO()):
            harness.confirm_manual(args, harness.load_features(), self.owner, isolated, record())
        self.assertTrue(self.owner.read("evidence")["F045"]["live"])
        self.assertEqual(harness.load_features()[0]["status"], "complete")

    def test_native_subprocesses_use_filtered_environment_and_coding_sandbox(self):
        runner = native.NativeRunner(self.root)
        self.baseline([feature("F046")])
        workspace, policy = harness.prepare_checkout(self.root.parent)
        self.owner.write("config", {"spotify": {"client_id": "synthetic-owner-config"}})
        inherited = {"Integrations__Spotify__ClientId": "inherited-value", "GOOGLE_APPLICATION_CREDENTIALS": "private",
                     "NUGET_AUTH_TOKEN": "private", "OPENAI_API_KEY": "private", "CODEX_HOME": "unreviewed",
                     "PYTHONPATH": "unreviewed", "E2E_CHROME_PATH": "unreviewed"}
        with patch.dict(os.environ, inherited), patch.object(runner, "available", return_value=True), patch.object(
            native, "run_process", return_value=(0, b"")
        ) as run, patch.object(native.confinement, "self_test"), patch.object(
            native.confinement, "provision_toolchain", return_value="/synthetic/toolchain/bin"
        ), patch.object(native.confinement, "chromium_path", return_value="/synthetic/chromium"):
            harness.launch_agent(runner, workspace, policy, "Synthetic fixture prompt", arguments(), record())
            runner.execute(workspace, policy, ["python3", "-I", "/policy/isolated_checks.py", "verify"], 10)
        prepare, coding, priming, verifier = [call.args for call in run.call_args_list]
        for cmd, cwd, _, _, env in (prepare, coding, priming, verifier):
            self.assertEqual(cwd, workspace)
            # The confined verifier sets its own browser wrapper; no inherited value survives.
            self.assertFalse({name for name, value in inherited.items() if name != "CODEX_HOME"
                              and env.get(name) == value})
            self.assertNotIn("synthetic-owner-config", str((cmd, env)))
            self.assertNotEqual(env["HOME"], str(runner.home))
        self.assertNotIn("--sandbox", coding[0])
        self.assertIn('default_permissions="smartdesk"', coding[0])
        self.assertIn('approval_policy="never"', coding[0])
        self.assertIn('shell_environment_policy.inherit="none"', coding[0])
        self.assertIn('PATH="/synthetic/toolchain/bin"', " ".join(coding[0]))
        self.assertEqual(coding[-1]["CODEX_HOME"], str(runner.home / ".codex"))
        self.assertNotEqual(coding[-1]["CODEX_HOME"], verifier[-1]["CODEX_HOME"])
        self.assertEqual(priming[0][-1], "prepare")
        # Verification runs under the test profile, against the checkout alone.
        self.assertEqual(verifier[0][0], native.confinement.SANDBOX_EXEC)
        self.assertEqual(verifier[0][-6:], ["-I", str(policy / "isolated_checks.py"), "--native",
                                            str(workspace), str(workspace), "verify"])

    def test_provisioned_venv_is_not_imported(self):
        (self.root / ".gitignore").write_text(".venv/\n")
        self.baseline([feature("F046")])
        workspace, _ = harness.prepare_checkout(self.root.parent)
        (workspace / ".venv/bin").mkdir(parents=True)
        (workspace / ".venv/bin/python").symlink_to(sys.executable)
        self.assertEqual(harness.worktree_entries(workspace, extra=True), harness.worktree_entries(self.root))
        (workspace / "unexpected").symlink_to(self.root / "README.md")
        with self.assertRaisesRegex(RuntimeError, "Non-regular"):
            harness.worktree_entries(workspace, extra=True)

    def test_native_starts_no_agent_when_confinement_fails(self):
        self.baseline([feature("F046")])
        runner = FakeRunner([self.ready("F046")])
        runner.mode = "native"
        with patch.object(runner, "confine", side_effect=RuntimeError("confinement")), self.assertRaisesRegex(
            RuntimeError, "confinement"
        ):
            self.session(runner)
        self.assertNotIn("agent", runner.calls)

    def test_native_stops_after_implementation_or_verification_failure(self):
        self.baseline([feature("F046"), feature("F051")])
        for failed_stage in ("implementation", "verification"):
            with self.subTest(failed_stage=failed_stage):
                runner = FakeRunner([self.ready("F046")], verification_exit=1)
                runner.mode = "native"
                execute = runner.execute

                def fail(workspace, policy, command, timeout, **options):
                    result = execute(workspace, policy, command, timeout, **options)
                    if failed_stage == "implementation" and command[0] == "codex":
                        return 1, None
                    return result

                with patch.object(runner, "execute", side_effect=fail), self.assertRaisesRegex(
                    RuntimeError, "failed"
                ):
                    self.session(runner, max_iterations=2, autocommit=True)
                self.assertEqual(runner.calls.count("agent"), 1)
                self.assertEqual("verify" in runner.calls, failed_stage == "verification")
                self.assertFalse(self.git("status", "--porcelain"))
                self.assertEqual(harness.load_features()[0]["status"], "pending")
                self.assertFalse(self.owner.read("evidence"))

    def test_runner_verifier_mount_and_environment_policy(self):
        self.owner.write("runner", {"image": "sha256:" + hashlib.sha256(b"image").hexdigest()})
        runner = isolation.Runner(self.root, self.owner)
        with patch.object(runner, "docker", return_value=(0, b"")) as docker:
            runner.execute(self.root, self.root / "policy", ["python3"], 1)
        options = docker.call_args_list[0].args[0]
        self.assertIn("none", options)
        self.assertIn("no-new-privileges", options)
        self.assertTrue(any("target=/policy,readonly" in item for item in options))
        self.assertTrue(any("target=/work/.git,readonly" in item for item in options))
        self.assertFalse(any(item.startswith("type=volume") for item in options))
        self.assertIn("-f", docker.call_args_list[-1].args[0])

    def test_isolated_cleanup_failure_is_reported_as_unconfirmed(self):
        self.owner.write("runner", {"image": "sha256:" + hashlib.sha256(b"image").hexdigest()})
        runner = isolation.Runner(self.root, self.owner)
        with patch.object(runner, "docker", side_effect=[(0, b""), (1, b""), (1, b"")]):
            with self.assertRaises(isolation.CleanupUnconfirmed):
                runner.execute(self.root, self.root / "policy", ["python3"], 1)


if __name__ == "__main__":
    unittest.main()
