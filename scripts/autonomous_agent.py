
import argparse
import ast
import json
import re
import signal
import subprocess
import sys
import os
import stat
import tempfile
import threading
import hashlib
import time
from collections import Counter, defaultdict
from contextlib import contextmanager, nullcontext, redirect_stdout
from datetime import datetime, timezone
from uuid import uuid4
from pathlib import Path
from verification import commit_feature, is_allowed_path
from protection import inspect_even_if_ignored, path_reason, prompt_policy
from observability import JsonTerminal, SessionLog, display_text
from isolation import CleanupUnconfirmed, Runner, SETUP, controlled_env, policy_copy, stable_worktree_digest, workspace_copy
from native import NativeRunner, LIMITATION, SETUP as NATIVE_SETUP
from prerequisites import (
    APPROVALS, BLOCKERS, DECISIONS, LIVE, MANUAL, MILESTONES, OwnerState, STATUS,
    approval_state, config_state, evaluate, execution_issues, fingerprint, gate_issues, grant_approval,
    read_json, validate_metadata,
)


ROOT = Path(__file__).resolve().parents[1]

AGENT_DIR = ROOT / ".agent"
PROMPT_DIR = AGENT_DIR / "prompts"

FEATURE_FILE = AGENT_DIR / "feature_list.json"
PROGRESS_FILE = AGENT_DIR / "progress.md"

INITIALIZER_PROMPT = PROMPT_DIR / "initializer.md"
CODING_PROMPT = PROMPT_DIR / "coding.md"

VALID_STATUSES = {
    "pending",
    "ready",
    "complete",
    "blocked",
    "awaiting_manual_verification"
}


def run_git(*args):
    result = subprocess.run(
        ["git", "-c", "core.fsmonitor=false", *args],
        cwd=ROOT,
        env=controlled_env(),
        capture_output=True,
        text=True,
        check=True
    )

    return result.stdout.strip()


def require_clean_repository():
    status = run_git("status", "--porcelain", "--untracked-files=all")

    if status:
        raise RuntimeError(
            "The repository contains uncommitted changes.\n"
            "Review and commit your changes before starting."
        )

    run_git("rev-parse", "--verify", "HEAD")


def load_features():
    if not FEATURE_FILE.exists():
        raise RuntimeError("Feature list does not exist.")

    features = json.loads(FEATURE_FILE.read_text())

    validate_features(features)

    return features


def validate_features(features):
    if not isinstance(features, list) or not features:
        raise RuntimeError(
            "Feature list must be a non-empty JSON array."
        )

    required_fields = {
        "id",
        "name",
        "description",
        "dependencies",
        "acceptanceCriteria",
        "status"
    }

    seen_ids = set()

    for feature in features:
        if not isinstance(feature, dict):
            raise RuntimeError("Invalid feature object.")

        if not required_fields.issubset(feature):
            raise RuntimeError(
                "Feature is missing required fields."
            )

        if feature.keys() - (required_fields | {"milestone", "gates"}):
            raise RuntimeError("Unknown feature fields.")
        feature_id = feature["id"]

        if not isinstance(feature_id, str) or not re.fullmatch(
            r"F\d{3}", feature_id
        ):
            raise RuntimeError(
                f"Invalid feature ID: {feature_id}"
            )

        if feature_id in seen_ids:
            raise RuntimeError(
                f"Duplicate feature ID: {feature_id}"
            )

        seen_ids.add(feature_id)

        for field in ("name", "description"):
            value = feature[field]

            if not isinstance(value, str) or not value.strip():
                raise RuntimeError(
                    f"Invalid {field} for {feature_id}"
                )

        validate_metadata(feature)

        if not isinstance(feature["status"], str) or feature["status"] not in VALID_STATUSES:
            raise RuntimeError(
                f"Invalid status for {feature_id}"
            )

        dependencies = feature["dependencies"]

        if not isinstance(dependencies, list) or not all(
            isinstance(item, str) for item in dependencies
        ):
            raise RuntimeError(
                f"Invalid dependencies for {feature_id}"
            )

        criteria = feature["acceptanceCriteria"]

        if not isinstance(criteria, list) or not criteria:
            raise RuntimeError(
                f"Missing acceptance criteria for {feature_id}"
            )

        if not all(
            isinstance(item, str) and item.strip()
            for item in criteria
        ):
            raise RuntimeError(
                f"Invalid acceptance criteria for {feature_id}"
            )

    for feature in features:
        for dependency in feature["dependencies"]:
            if dependency not in seen_ids:
                raise RuntimeError(
                    f"{feature['id']} has unknown dependency: "
                    f"{dependency}"
                )

    validate_dependency_graph(features)


def validate_dependency_graph(features):
    remaining = {
        feature["id"]: set(feature["dependencies"])
        for feature in features
    }

    resolved = set()

    while remaining:
        ready = [
            feature_id
            for feature_id, dependencies in remaining.items()
            if dependencies.issubset(resolved)
        ]

        if not ready:
            raise RuntimeError(
                "Circular feature dependencies detected."
            )

        for feature_id in ready:
            resolved.add(feature_id)
            del remaining[feature_id]


REPORT = ".agent/blocker.json"
PACKAGE_ACTIONS = {
    "toolchains": ("Required toolchain missing", SETUP),
    "browser.playwright": ("Playwright 1.48.0 or sandboxed Chromium unavailable",
                           "From the repo root build the reviewed runner in docs/AUTONOMOUS_HARNESS.md. "
                           "The recipe installs requirements.txt and Chromium without manifest changes. Then use --check-isolation."),
    "frontend.locked": ("Missing or mismatched installed npm packages",
                        "From frontend/ run npm ci against package-lock.json in the reviewed image build. "
                        "No manifest changes for npm ci. For a new dependency, owner-review and commit the exact "
                        "dependency and version in package.json and package-lock.json, then rebuild and use --check-isolation."),
    "dotnet.manifests": ("Declared NuGet package or version missing from the offline cache",
                         "From the repository root restore the reviewed .csproj files while building the runner. "
                         "For a new reference, review and commit the .csproj change first. Rebuild and use --check-isolation."),
}
NATIVE_PACKAGE_ACTIONS = {
    "toolchains": ("Native toolchain or loopback verification unavailable", NATIVE_SETUP),
    "browser.playwright": (PACKAGE_ACTIONS["browser.playwright"][0],
                           "From the repo root provision .venv and Playwright Chromium as documented."),
    "frontend.locked": (PACKAGE_ACTIONS["frontend.locked"][0], "From frontend/ run the reviewed npm ci."),
    "dotnet.manifests": (PACKAGE_ACTIONS["dotnet.manifests"][0],
                         "Restore the reviewed project manifests to the local NuGet cache."),
}
CHECK_NAMES = (
    ".NET build", "Backend automated tests", "Backend HTTP smoke",
    "TypeScript compilation and frontend build", "Frontend automated tests", "Playwright browser suite",
)


class TerminationRequested(KeyboardInterrupt):
    pass


def terminate_session(_signum, _frame):
    raise TerminationRequested()


def selected_by(args):
    return lambda feature: ((not args.feature or feature["id"] == args.feature)
                            and (not args.milestone or feature.get("milestone", "foundations") == args.milestone))


def owner_lock(owner):
    import fcntl

    class Lock:
        def __enter__(self):
            owner.directory.mkdir(mode=0o700, parents=True, exist_ok=True)
            fd = os.open(owner.directory / "run.lock", os.O_CREAT | os.O_RDWR, 0o600)
            self.file = os.fdopen(fd, "w")
            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except OSError:
                self.file.close()
                raise RuntimeError("Another owner command or harness run is active.") from None

        def __exit__(self, *_):
            self.file.close()

    return Lock()


def safe_path(root, name):
    relative = Path(name)
    if relative.is_absolute() or not relative.parts or any(
        part.lower() in {".git", ".."} or any(ord(char) < 32 for char in part) for part in relative.parts
    ):
        raise RuntimeError(f"Unsafe path in candidate checkout: {name!r}.")
    path = root
    for part in relative.parts[:-1]:
        path /= part
        if path.is_symlink() or (path.exists() and not path.is_dir()):
            raise RuntimeError(f"Unsafe parent path in candidate checkout: {name!r}.")
    return root / relative


def worktree_entries(root, extra=False):
    result = subprocess.run(["git", "-c", "core.fsmonitor=false", "ls-files", "-z", "--cached"],
                            cwd=root, env=controlled_env(), capture_output=True, check=True)
    names = set(os.fsdecode(result.stdout).split("\0")) - {""}
    if extra:
        # Enumerate independently of candidate ignore rules; only the owner's
        # committed ignore policy may exclude generated dependencies and outputs.
        untracked = subprocess.run(
            ["git", "-c", "core.fsmonitor=false", "ls-files", "-z", "--others"],
            cwd=root, env=controlled_env(), capture_output=True, check=True,
        ).stdout
        if untracked:
            ignored = subprocess.run(
                ["git", "-c", "core.fsmonitor=false", "check-ignore", "--no-index", "-z", "--stdin"],
                cwd=ROOT, env=controlled_env(), input=untracked, capture_output=True,
            )
            if ignored.returncode not in (0, 1):
                raise RuntimeError("Could not evaluate baseline ignore rules.")
            all_names = set(os.fsdecode(untracked).split("\0")) - {""}
            ignored_names = set(os.fsdecode(ignored.stdout).split("\0")) - {""}
            names.update(all_names - ignored_names - {".venv"})
            names.update(name for name in ignored_names if inspect_even_if_ignored(name))
    entries = {}
    for name in names:
        path = safe_path(root, name)
        try:
            info = path.lstat()
        except FileNotFoundError:
            continue
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise RuntimeError(f"Non-regular or linked file in candidate checkout: {name!r}.")
        if info.st_size > 64 * 1024 * 1024:
            raise RuntimeError(f"Oversized file in candidate checkout: {name!r}.")
        entries[name] = (0o755 if info.st_mode & stat.S_IXUSR else 0o644,
                         hashlib.sha256(path.read_bytes()).hexdigest())
    return entries


def git_metadata(workspace):
    directory = workspace / ".git"
    if directory.is_symlink() or not directory.is_dir():
        raise RuntimeError("Protected-file modification detected: '.git' (unsafe Git directory).")
    snapshot = []
    for path in sorted(directory.rglob("*")):
        info = path.lstat()
        if stat.S_ISDIR(info.st_mode):
            continue
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise RuntimeError(f"Protected-file modification detected: "
                               f"{str(path.relative_to(workspace))!r} (unsafe Git metadata).")
        digest = hashlib.sha256()
        with path.open("rb") as source:
            for block in iter(lambda: source.read(1024 * 1024), b""):
                digest.update(block)
        snapshot.append((str(path.relative_to(directory)), digest.digest()))
    return snapshot


def check_git_metadata(workspace, expected):
    actual = git_metadata(workspace)
    if expected != actual:
        before, after = dict(expected), dict(actual)
        name = sorted(name for name in before.keys() | after.keys() if before.get(name) != after.get(name))[0]
        raise RuntimeError(f"Protected-file modification detected: {('.git/' + name)!r} (Git metadata).")


def changed_entries(before, after):
    return {name for name in before.keys() | after.keys() if before.get(name) != after.get(name)}


def check_paths(paths, *, initialise=False):
    for name in sorted(paths):
        if initialise and name not in {".agent/feature_list.json", ".agent/progress.md"}:
            raise RuntimeError(f"Initializer changed a path outside its assignment: {name!r}.")
        reason = None if name == REPORT else path_reason(name)
        if reason:
            raise RuntimeError(f"Protected-file modification detected: {name!r} ({reason}).")


def check_ignore_integrity(workspace, before, after):
    if before.get(".gitignore") == after.get(".gitignore"):
        return
    if ".gitignore" not in after:
        raise RuntimeError("Protected-file modification detected: '.gitignore' (existing rules must be preserved).")
    old = (subprocess.run(["git", "show", "HEAD:.gitignore"], cwd=workspace, env=controlled_env(),
                          capture_output=True, check=True).stdout if ".gitignore" in before else b"")
    new = safe_path(workspace, ".gitignore").read_bytes()
    if not new.startswith(old) or (old and not old.endswith(b"\n")):
        raise RuntimeError("Protected-file modification detected: '.gitignore' (existing rules must be preserved).")
    candidates = sorted(before.keys() | after.keys())
    if candidates:
        input_data = b"".join(os.fsencode(name) + b"\0" for name in candidates)

        def ignored_in(root):
            result = subprocess.run(
                ["git", "-c", "core.fsmonitor=false", "check-ignore", "--no-index", "-z", "--stdin"],
                cwd=root, env=controlled_env(), input=input_data, capture_output=True,
            )
            if result.returncode not in (0, 1):
                raise RuntimeError("Could not evaluate candidate ignore rules.")
            return set(os.fsdecode(result.stdout).split("\0")) - {""}
        hidden = sorted(ignored_in(workspace) - ignored_in(ROOT))
        if hidden:
            raise RuntimeError(f"Protected-file modification detected: {hidden[0]!r} "
                               "(new ignore rule conceals a candidate file).")


@contextmanager
def candidate_checkout(owner, args, record, head, before):
    with tempfile.TemporaryDirectory(prefix="smart-desk-run-") as directory:
        attempts = record["coding_sessions"]
        try:
            yield directory
        except BaseException as error:
            if isinstance(error, CleanupUnconfirmed):
                print("Candidate retention skipped: process cleanup could not be confirmed.", flush=True)
            elif not getattr(args, "no_retain_failed_candidate", False) and record["coding_sessions"] > attempts:
                destination = None
                try:
                    workspace = Path(directory) / "checkout"
                    after = worktree_entries(workspace, extra=True)
                    changes = changed_entries(before, after)
                    record["changed_files"] = len(changes)
                    if changes:
                        destination = owner.directory / "candidates" / uuid4().hex
                        destination.mkdir(mode=0o700, parents=True)
                        metadata = {"feature": record.get("current_feature"), "base": head,
                                    "changed_file_count": len(changes)}
                        fd = os.open(destination / "metadata.json", os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
                        with os.fdopen(fd, "w") as output:
                            json.dump(metadata, output, indent=2)
                        record.setdefault("retained_metadata", []).append(str(destination))
                        print(f"Failure metadata retained: {destination} (no source content).", flush=True)
                        if getattr(args, "retain_failed_candidate", False):
                            retain_source(workspace, destination, after, changes, metadata)
                            record.setdefault("retained_candidates", []).append(str(destination))
                            print(f"Unverified candidate retained: {destination}", flush=True)
                            print("Review without executing; do not promote before independent verification.", flush=True)
                except (OSError, RuntimeError, subprocess.SubprocessError) as failure:
                    reason = str(failure) if isinstance(failure, RetentionRefused) else type(failure).__name__
                    record["retention_failure"] = reason
                    print(f"Candidate retention failed; no candidate was promoted. Reason: {reason}", flush=True)
                    if destination and destination.exists():
                        record.setdefault("partial_candidates", []).append(str(destination))
                        print(f"Incomplete private retention requires manual review: {destination}", flush=True)
            raise


SENSITIVE_CONTENT = re.compile(
    r"(?i)(?:-----BEGIN [A-Z ]*PRIVATE KEY-----|"
    r"\bBearer\s+[A-Za-z0-9._~+/\-=]{8,}|"
    r"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}|"
    r"sk-[A-Za-z0-9_-]{20,}|ya29\.[A-Za-z0-9_-]{20,}|xox[baprs]-[A-Za-z0-9-]{20,})\b|"
    r"[?&](?:code|access_token|refresh_token|client_secret|code_verifier)=[^&\s]+|"
    r"(?:access[_-]?token|refresh[_-]?token|client[_-]?secret|api[_-]?key|"
    r"password|code[_-]?verifier|authorization[_-]?code)"
    r"['\"]?\s*[:=]\s*(?:['\"][^'\"\r\n]{4,}['\"]|[A-Za-z0-9._~+/\-]{8,}))",
)
RETAINABLE_SUFFIXES = {".cs", ".csproj", ".css", ".html", ".json", ".md", ".mjs", ".props",
                       ".py", ".sh", ".ts", ".tsx", ".xml", ".yaml", ".yml"}


class RetentionRefused(RuntimeError):
    """Carries only fixed text and already-committed paths, so it is safe to report."""


def committed_path_note(name):
    tracked = run_git("ls-files", "-z").split("\0")
    return f" File: {name}" if name in tracked else " File: [new file; name withheld]"


def flagged_lines(text):
    lines = Counter()
    for match in SENSITIVE_CONTENT.finditer(text):
        start = text.rfind("\n", 0, match.start()) + 1
        end = text.find("\n", match.end())
        lines[text[start:end if end >= 0 else len(text)]] += 1
    return lines


def sensitive_locations(text, base, name):
    """Ignore pattern matches only on lines already committed in the same baseline file.

    Returns line numbers and fixed labels, never content, so the result is safe to report.
    """
    found = flagged_lines(text)
    if not found:
        return []
    committed = subprocess.run(
        ["git", "-c", "core.fsmonitor=false", "show", f"{base}:{name}"],
        cwd=ROOT, env=controlled_env(), capture_output=True,
    )
    known = flagged_lines(committed.stdout.decode("utf-8", "replace")) if committed.returncode == 0 else Counter()
    added = found - known
    locations = {}
    for match in SENSITIVE_CONTENT.finditer(text):
        start = text.rfind("\n", 0, match.start()) + 1
        end = text.find("\n", match.end())
        line = text[start:end if end >= 0 else len(text)]
        if line in added or "PRIVATE KEY-----" in line:
            kind = "repeats a committed line" if line in known else "new or edited"
            locations[text.count("\n", 0, match.start()) + 1] = kind
    return [f"{number} ({kind})" for number, kind in sorted(locations.items())]


def retain_source(workspace, destination, after, changes, metadata):
    if len(changes) > 10000:
        raise RetentionRefused("Candidate exceeds retention limits.")
    content = {}
    total = 0
    for name in sorted(changes):
        if path_reason(name) or name == REPORT:
            raise RetentionRefused("Candidate contains a protected or sensitive path; only metadata was retained.")
        if name not in after:
            continue
        path = safe_path(workspace, name)
        if Path(name).suffix.lower() not in RETAINABLE_SUFFIXES and name != ".gitignore":
            raise RetentionRefused("Candidate contains an unsupported file type; only metadata was retained."
                                   + committed_path_note(name))
        size = path.stat().st_size
        total += size
        if size > 4 * 1024 * 1024 or total > 64 * 1024 * 1024:
            raise RetentionRefused("Candidate exceeds source retention limits.")
        data = path.read_bytes()
        try:
            text = data.decode("utf-8")
        except UnicodeDecodeError:
            raise RetentionRefused("Candidate contains non-text content; only metadata was retained."
                                   + committed_path_note(name)) from None
        if "\0" in text:
            raise RetentionRefused("Candidate contains non-text content; only metadata was retained."
                                   + committed_path_note(name))
        if hashlib.sha256(data).hexdigest() != after[name][1]:
            raise RetentionRefused("Candidate content changed during retention; only metadata was retained."
                                   + committed_path_note(name))
        locations = sensitive_locations(text, metadata["base"], name)
        if locations:
            raise RetentionRefused("Candidate contains credential-like content; only metadata was retained."
                                   + committed_path_note(name) + f" Lines: {', '.join(locations[:5])}")
        content[name] = data
    manifest = {"feature": metadata["feature"], "base": metadata["base"], "changes": []}
    for name in sorted(changes):
        entry = {"path": name, "deleted": name not in after}
        if name in after:
            target = safe_path(destination / "files", name)
            target.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            fd = os.open(target, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
            with os.fdopen(fd, "wb") as output:
                output.write(content[name])
            entry.update({"mode": after[name][0], "sha256": after[name][1]})
        manifest["changes"].append(entry)
    fd = os.open(destination / "manifest.json", os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    with os.fdopen(fd, "w") as output:
        json.dump(manifest, output, indent=2)


def verify_retained(args, owner, runner, record):
    require_clean_repository()
    if not re.fullmatch(r"[0-9a-f]{32}", args.verify_retained_candidate):
        raise RuntimeError("Invalid retained candidate identifier.")
    directory = owner.directory / "candidates" / args.verify_retained_candidate
    manifest_path = directory / "manifest.json"
    if (directory.is_symlink() or (directory / "files").is_symlink() or manifest_path.is_symlink()
            or not manifest_path.is_file() or manifest_path.stat().st_size > 1024 * 1024):
        raise RuntimeError("Retained candidate manifest is unavailable or unsafe.")
    manifest = json.loads(manifest_path.read_text())
    if not isinstance(manifest, dict) or set(manifest) != {"feature", "base", "changes"}:
        raise RuntimeError("Invalid retained candidate manifest.")
    identifier = manifest["feature"]
    if not isinstance(identifier, str) or not re.fullmatch(r"F\d{3}", identifier):
        raise RuntimeError("Invalid retained candidate feature.")
    head = run_git("rev-parse", "HEAD")
    branch = run_git("symbolic-ref", "--short", "HEAD")
    if manifest["base"] != head:
        raise RuntimeError("Retained candidate baseline differs from HEAD; review and reconcile it manually.")
    features = load_features()
    feature = next((item for item in features if item["id"] == identifier), None)
    if not feature or feature["status"] != "pending":
        raise RuntimeError("Retained candidate requires its original pending feature.")
    before = worktree_entries(ROOT)
    entries = manifest["changes"]
    if not isinstance(entries, list) or not entries or len(entries) > 10000:
        raise RuntimeError("Invalid retained candidate changes.")
    after = dict(before)
    paths = set()
    for entry in entries:
        if not isinstance(entry, dict) or not isinstance(entry.get("path"), str) or type(entry.get("deleted")) is not bool:
            raise RuntimeError("Invalid retained candidate entry.")
        name = entry["path"]
        if name in paths:
            raise RuntimeError("Duplicate retained candidate path.")
        paths.add(name)
        if entry["deleted"]:
            if set(entry) != {"path", "deleted"} or name not in before:
                raise RuntimeError("Invalid retained candidate deletion.")
            after.pop(name)
        else:
            if (set(entry) != {"path", "deleted", "mode", "sha256"} or entry["mode"] not in (0o644, 0o755)
                    or not isinstance(entry["sha256"], str) or not re.fullmatch(r"[a-f0-9]{64}", entry["sha256"])):
                raise RuntimeError("Invalid retained candidate content.")
            source = safe_path(directory / "files", name)
            info = source.lstat()
            if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_size > 64 * 1024 * 1024:
                raise RuntimeError("Unsafe retained candidate content.")
            if hashlib.sha256(source.read_bytes()).hexdigest() != entry["sha256"]:
                raise RuntimeError("Retained candidate content changed after retention.")
            after[name] = (entry["mode"], entry["sha256"])
    check_paths(paths)
    if REPORT in paths:
        raise RuntimeError("A blocker report is not a verifiable implementation.")
    with tempfile.TemporaryDirectory(prefix="smart-desk-retained-verify-") as temp:
        workspace, policy = prepare_checkout(Path(temp))
        if not runner.available():
            raise RuntimeError("Requested runner is unavailable.")
        if runner.mode == "isolated":
            runner.check(workspace, policy)
        packages = preflight(runner, workspace, policy)
        selected = argparse.Namespace(**vars(args))
        selected.feature, selected.milestone = identifier, None
        rows, _ = assessment(features, selected, owner, packages, runner, before)
        if not rows or not rows[0]["eligible"]:
            raise RuntimeError("Retained candidate prerequisites are not satisfied; check --status.")
        import_candidate(directory / "files", workspace, paths, after)
        check_ignore_integrity(workspace, before, after)
        updated = load_candidate(workspace)
        validate_session_changes(features, updated, identifier)
        feature = next(item for item in updated if item["id"] == identifier)
        if feature["status"] != "ready":
            raise RuntimeError("Retained candidate does not contain a ready handoff.")
        old_progress = PROGRESS_FILE.read_text()
        new_progress = (workspace / ".agent/progress.md").read_text()
        if not new_progress.startswith(old_progress) or len(new_progress) <= len(old_progress):
            raise RuntimeError("Retained candidate does not contain an appended progress entry.")
        validate_candidate_diff(workspace, before, after)
        metadata = git_metadata(workspace)
        snapshot = worktree_entries(workspace, extra=True)
        if snapshot != after:
            raise RuntimeError("Retained candidate differs from its manifest.")
        checks = automated_verify(runner, workspace, policy, updated, feature, owner, record)
        check_git_metadata(workspace, metadata)
        if snapshot != worktree_entries(workspace, extra=True):
            raise RuntimeError("Verification changed candidate source files.")
        ensure_baseline(head, branch)
        record["verified"].append(identifier)
        record.setdefault("checks", {})[identifier] = checks
    return "retained candidate checks passed; no changes imported or status updated"


def import_candidate(source, dest, paths, after):
    # Import only after candidate execution has stopped and paths are validated.
    for name in sorted(paths):
        target = safe_path(dest, name)
        if name not in after:
            target.unlink(missing_ok=True)
            continue
        if target.is_symlink() or (target.exists() and not target.is_file()):
            raise RuntimeError("Unsafe destination path.")
        target.parent.mkdir(parents=True, exist_ok=True)
        fd, temporary = tempfile.mkstemp(dir=target.parent)
        try:
            with os.fdopen(fd, "wb") as output:
                output.write(safe_path(source, name).read_bytes())
            os.chmod(temporary, after[name][0])
            os.replace(temporary, target)
        finally:
            Path(temporary).unlink(missing_ok=True)


def ensure_baseline(head, branch):
    if run_git("status", "--porcelain", "--untracked-files=all"):
        tracked = run_git("diff", "--name-only", "HEAD").splitlines()
        untracked = run_git("ls-files", "--others", "--exclude-standard").splitlines()
        raise RuntimeError(
            "The original checkout has uncommitted changes made while the run was in progress; "
            "nothing was imported. Do not edit it, or let other tools or agent sessions write to it, "
            f"during a run. Changed committed files: {', '.join(tracked) or 'none'}. "
            f"New files (names withheld): {len(untracked)}."
        )
    if run_git("rev-parse", "HEAD") != head or run_git("symbolic-ref", "--short", "HEAD") != branch:
        raise RuntimeError("Git HEAD or branch changed during execution.")


def preflight(runner, workspace, policy):
    code, output = runner.execute(workspace, policy, ["python3", "-I", "/policy/isolated_checks.py", "preflight"],
                                  90, capture=True)
    actions = NATIVE_PACKAGE_ACTIONS if runner.mode == "native" else PACKAGE_ACTIONS
    try:
        if not code and len(output) < 32_000:
            names = json.loads(output)
            if (isinstance(names, dict) and names.keys() <= actions.keys()
                    and all(isinstance(items, list) and all(
                        isinstance(item, str) and re.fullmatch(r"[A-Za-z0-9_./@ +:(),-]{1,200}", item)
                        for item in items) for items in names.values())):
                return {name: (actions[name][0] + (f" ({', '.join(details)})" if details else ""),
                               actions[name][1]) for name, details in names.items()}
    except (ValueError, TypeError):
        pass
    raise RuntimeError("Trusted dependency preflight failed.")


def validate_session_changes(before, after, assigned_id):
    if len(before) != len(after):
        raise RuntimeError("Agent changed the number of features.")
    for old, new in zip(before, after):
        if {k: v for k, v in old.items() if k != "status"} != {k: v for k, v in new.items() if k != "status"}:
            raise RuntimeError("Agent modified the feature plan or ordering.")
        if old["id"] != assigned_id and old["status"] != new["status"]:
            raise RuntimeError("Agent changed an unassigned feature.")


def load_candidate(workspace):
    try:
        features = json.loads((workspace / ".agent/feature_list.json").read_text())
        validate_features(features)
        return features
    except (ValueError, RuntimeError):
        raise RuntimeError("Candidate feature plan is invalid.") from None


def launch_agent(runner, workspace, policy, prompt, args, record, owner=None, feature="initializer", name="Initializer"):
    observer = (SessionLog(owner.directory, feature, 90, phase="preparation",
                           output=getattr(args, "output", "readable"), record=record) if owner else None)
    if observer:
        record.setdefault("session_logs", []).append(str(observer.path))
        safe_name = "[withheld]" if SENSITIVE_CONTENT.search(name) else display_text(name)
        safe_model = "[withheld]" if SENSITIVE_CONTENT.search(args.model) else args.model
        observer.emit("session", feature_name=safe_name,
                      iteration=f"{record['coding_sessions'] + 1}/{args.max_iterations}",
                      execution_mode=runner.mode, model=safe_model, effort=args.effort,
                      session_timeout=args.timeout,
                      retention=("disabled" if getattr(args, "no_retain_failed_candidate", False)
                                 else "source opt-in" if getattr(args, "retain_failed_candidate", False)
                                 else "metadata only"),
                      workspace=str(workspace))
    try:
        code, _ = runner.execute(workspace, policy, ["python3", "-I", "/policy/isolated_checks.py", "prepare"],
                                 90, coding=True, observer=observer)
        if code:
            raise RuntimeError("Could not prepare the disposable coding checkout.")
        command = [
            "codex", "exec", "--json", "-m", args.model, "--effort", args.effort, "--sandbox", "workspace-write",
            "--ignore-user-config", "--ephemeral", "--web-search", "disabled", "--no-subagents",
            "-c", 'approval_policy="never"', "-c", "sandbox_workspace_write.network_access=false",
            "-c", "features.shell_snapshot=false", "-c", "features.apps=false", prompt,
        ]
        if runner.mode == "isolated":
            command.insert(-1, "--ignore-rules")
        metadata = git_metadata(workspace)
        record["coding_sessions"] += 1
        if observer:
            observer.set_phase("coding", args.timeout)
        code, _ = runner.execute(workspace, policy, command, args.timeout, coding=True, observer=observer)
        if observer:
            observer.emit("finished" if code == 0 else "failed", exit_code=code)
    except BaseException:
        if observer:
            observer.emit("failed or interrupted")
        raise
    finally:
        if observer:
            observer.close()
    if code:
        raise RuntimeError(f"Codex execution failed (exit {code}). No changes imported.")
    check_git_metadata(workspace, metadata)


def browser_checkpoints():
    """Progress labels come from the committed suite, never from candidate output."""
    labels = set()
    for name in run_git("ls-files", "-z", "tests/browser/*.py").split("\0"):
        if name:
            labels.update(re.findall(r'print\(\s*"(PASS: [^"\\{}]+)"', run_git("show", f"HEAD:{name}")))
    return labels


def automated_verify(runner, workspace, policy, features, feature, owner, record=None):
    if any(item["category"] == "execution" for item in execution_issues(feature, runner.mode)):
        raise RuntimeError("This feature requires isolated software verification.")
    checks = feature.get("gates", {}).get("verification", [])
    mode = None
    if "linux-arm64" in checks:
        mode = owner.read("approvals").get("linux.publish-mode", {}).get("decision")
        if mode not in DECISIONS:
            raise RuntimeError("Approved Linux ARM64 publish mode is missing.")
    prospective = [{**item, "status": "complete"} if item["id"] == feature["id"] else item for item in features]
    (policy / "assignment.json").write_text(json.dumps({
        "features": [{"id": item["id"], "status": item["status"]} for item in prospective],
        "checks": checks, "self_contained": mode == "self-contained",
    }))
    previous_log = record.get("session_logs", [])[-1] if record and record.get("session_logs") else None
    observer = SessionLog(owner.directory, feature["id"], 5400, phase="verification", path=previous_log,
                          output=record.get("output_mode", "readable") if record else "readable", record=record,
                          checkpoints=browser_checkpoints())
    if record is not None and not previous_log:
        record.setdefault("session_logs", []).append(str(observer.path))
    try:
        code, _ = runner.execute(workspace, policy, ["python3", "-I", "/policy/isolated_checks.py", "verify"],
                                 5400, observer=observer)
        observer.emit("finished" if code == 0 else "failed", exit_code=code)
    except BaseException:
        observer.emit("interrupted or timed out")
        raise
    finally:
        observer.close()
    if code:
        if record is not None:
            detail = f"stage {observer.failed_stage}" if observer.failed_stage else "stage not identified"
            if observer.timed_out:
                detail += " timed out"
            if observer.failed_stage == "browser-tests":
                detail += f"; last checkpoint: {observer.last_checkpoint or 'none'}"
            record.setdefault("failed_checks", {})[feature["id"]] = [f"Independent software verification ({detail})"]
            print(f"Independent verification failed: {detail}.", flush=True)
        raise RuntimeError("Independent software verification failed. No changes imported.")
    enabled = {item["id"] for item in prospective if item["status"] == "complete"}
    check_flags = ("F001", "F002", "F001", "F004", "F005", "F032")
    return [name for name, flag in zip(CHECK_NAMES, check_flags) if flag in enabled] + checks


def revision(entries, feature, owner):
    # Use the complete material tree conservatively. State/progress changes alone never invalidate evidence.
    policy = [(name, hashlib.sha256((ROOT / "scripts" / name).read_bytes()).hexdigest())
              for name in ("autonomous_agent.py", "isolation.py", "verification.py", "isolated_checks.py", "prerequisites.py", "native.py", "protection.py", "observability.py")]
    records = owner.read("approvals") if feature.get("gates") else {}
    gate_ids = [name for key in ("approvals", "authorization", "resources", "optIn")
                for name in feature.get("gates", {}).get(key, [])]
    if "linux-arm64" in feature.get("gates", {}).get("verification", []):
        gate_ids.append("linux.publish-mode")
    config_binding = None
    if "spotify.local" in feature.get("gates", {}).get("config", []):
        if config_state(owner.directory / "config.json", "spotify.local") == "valid":
            data = read_json(owner.directory / "config.json", {})["spotify"]
            config_binding = fingerprint([data["client_id"], data["redirect_uri"]])
    approvals = [[name, records.get(name, {}).get("record_id"), records.get(name, {}).get("revoked")]
                 for name in gate_ids]
    return fingerprint([stable_worktree_digest(entries), feature["acceptanceCriteria"],
                        feature.get("gates", {}), approvals, config_binding, policy])


def save_result(features, feature, owner, checks, entries, head, args, record, mode):
    identifier = feature["id"]
    manual = bool(feature.get("gates", {}).get("manual"))
    feature["status"] = "awaiting_manual_verification" if manual else "complete"
    record["current_status"] = feature["status"]
    FEATURE_FILE.write_text(json.dumps(features, indent=2, ensure_ascii=False) + "\n")
    with PROGRESS_FILE.open("a") as progress:
        progress.write(f"\n### Independent verification: {identifier}\n- Result: PASSED ({mode}, software checks)\n")
        for check in checks:
            progress.write(f"- Passed: {check}\n")
        if manual:
            progress.write("- Implementation checkpoint. Owner evidence is outstanding.\n")
    if args.autocommit:
        checkpoint(record, feature, head)
    evidence = owner.read("evidence")
    evidence[identifier] = {
        "automated": checks, "execution_mode": mode, "fingerprint": revision(entries, feature, owner),
        "revision": run_git("rev-parse", "HEAD") if args.autocommit else head,
        "working_tree_result": not args.autocommit, "when": datetime.now(timezone.utc).isoformat(),
    }
    owner.write("evidence", evidence)
    record["verified"].append(identifier)
    record.setdefault("checks", {})[identifier] = checks
    if not manual:
        record["completed"].append(identifier)


def checkpoint(record, feature, head):
    if feature["status"] == "awaiting_manual_verification":
        feature = {**feature, "name": feature["name"] + " [implementation, awaiting owner evidence]"}
    record["commits"].append(commit_feature(feature, head))


def validate_candidate_diff(candidate, before, after):
    added = sorted(after.keys() - before.keys())
    git = ["git", "-c", "core.fsmonitor=false", "--literal-pathspecs"]
    if added:
        subprocess.run([*git, "add", "--intent-to-add", "--", *added], cwd=candidate,
                       env=controlled_env(), capture_output=True, check=True)
    result = subprocess.run([*git, "diff", "--no-ext-diff", "--no-textconv", "--check", "HEAD"],
                            cwd=candidate, env=controlled_env(), capture_output=True)
    if result.returncode:
        raise RuntimeError("Candidate failed Git diff validation. No changes imported.")


def materialize_verified(runner, workspace, policy, before, after, features, feature, owner, head, branch, args, record):
    changes = changed_entries(before, after)
    with tempfile.TemporaryDirectory(prefix="smart-desk-verify-") as directory:
        candidate = Path(directory).resolve() / "checkout"
        workspace_copy(ROOT, candidate)
        import_candidate(workspace, candidate, changes, after)
        validate_candidate_diff(candidate, before, after)
        metadata = git_metadata(candidate)
        candidate_before = worktree_entries(candidate, extra=True)
        checks = automated_verify(runner, candidate, policy, features, feature, owner, record)
        check_git_metadata(candidate, metadata)
        if candidate_before != worktree_entries(candidate, extra=True):
            raise RuntimeError("Verification changed candidate source files.")
    ensure_baseline(head, branch)
    if changes and after != worktree_entries(workspace, extra=True):
        raise RuntimeError("Coding candidate changed during verification.")
    import_candidate(workspace, ROOT, changes, after)
    run_git("diff", "--check", "HEAD")
    save_result(features, feature, owner, checks, after, head, args, record, runner.mode)


def report_blocker(owner, path, feature, context):
    try:
        value = json.loads(path.read_text()) if path.stat().st_size <= 4096 else None
        if (not isinstance(value, dict) or set(value) != {"feature", "prerequisite"}
                or value["feature"] != feature["id"] or value["prerequisite"] not in BLOCKERS):
            raise RuntimeError("Invalid structured blocker report.")
    except (ValueError, TypeError, OSError):
        raise RuntimeError("Invalid structured blocker report.") from None
    blockers = owner.read("blockers")
    blockers[feature["id"]] = {"id": value["prerequisite"], "context": context}
    owner.write("blockers", blockers)


def prepare_checkout(path):
    workspace = path / "checkout"
    policy = path / "policy"
    workspace_copy(ROOT, workspace)
    policy_copy(ROOT, policy)
    return workspace, policy


def assessment(features, args, owner, packages, runner, entries):
    proof = owner.read("evidence")
    blockers = owner.read("blockers")

    def accepted(feature):
        if not feature.get("gates", {}).get("manual"):
            return True
        evidence = proof.get(feature["id"], {})
        return (evidence.get("accepted") is True and evidence.get("fingerprint") == revision(entries, feature, owner)
                and (feature["id"] not in LIVE or (evidence.get("live") is True
                                                     and evidence.get("execution_mode") == "isolated"))
                and not gate_issues(feature, owner, {}))

    # Bind retries to declared readiness and owner-managed decisions, not unrelated Git checkpoints.
    context = fingerprint([
        [(item["id"], item.get("gates"), item["acceptanceCriteria"]) for item in features],
        owner.read("approvals"), sorted(packages), runner.mode, runner.image,
        {name: config_state(owner.directory / "config.json", name)
         for item in features for name in item.get("gates", {}).get("config", [])},
    ])
    return evaluate(features, selected_by(args), owner, packages, blockers, context, accepted, runner.mode), context


def run_sessions(args, owner, runner, record):
    if not args.check_isolation:
        require_clean_repository()
    if args.init and (FEATURE_FILE.exists() or PROGRESS_FILE.exists()):
        raise RuntimeError("Initialization files already exist.")
    runner_checked = False
    for _ in range(args.max_iterations):
        features = [] if args.init else load_features()
        entries = worktree_entries(ROOT)
        head = run_git("rev-parse", "HEAD")
        branch = run_git("symbolic-ref", "--short", "HEAD")
        with candidate_checkout(owner, args, record, head, entries) as directory:
            workspace, policy = prepare_checkout(Path(directory).resolve())
            if not (args.init or args.resume_verification or args.check_isolation):
                rows, _ = assessment(features, args, owner, {}, runner, entries)
                record["features"] = rows
                if not any(row["eligible"] for row in rows):
                    return "no eligible work"
            if not runner_checked:
                if not runner.available():
                    setup = SETUP if runner.mode == "isolated" else NATIVE_SETUP
                    record["environment"] = f"{runner.mode.title()} runner unavailable. {setup}"
                    return "waiting for isolation" if runner.mode == "isolated" else "waiting for native toolchain"
                if runner.mode == "isolated":
                    runner.check(workspace, policy)
                    record["isolation_probes"] = "passed"
                runner_checked = True
            if args.check_isolation:
                return "isolation probes passed"
            if args.init:
                launch_agent(runner, workspace, policy, INITIALIZER_PROMPT.read_text(), args, record, owner)
                after = worktree_entries(workspace, extra=True)
                paths = changed_entries(entries, after)
                check_paths(paths, initialise=True)
                if any(f["status"] != "pending" for f in load_candidate(workspace)):
                    raise RuntimeError("All initial features must be pending.")
                if not (workspace / ".agent/progress.md").read_text().strip():
                    raise RuntimeError("Missing initializer progress.")
                validate_candidate_diff(workspace, entries, after)
                ensure_baseline(head, branch)
                import_candidate(workspace, ROOT, paths, after)
                return "initializer handoff"
            packages = preflight(runner, workspace, policy)
            rows, context = assessment(features, args, owner, packages, runner, entries)
            record["features"] = rows
            if args.resume_verification:
                feature = next(item for item in features if item["id"] == args.resume_verification)
                allowed = {"ready", "awaiting_manual_verification", "complete"}
                if feature["id"] in LIVE:
                    allowed.add("pending")
                if feature["status"] not in allowed:
                    raise RuntimeError("Recovery requires a committed ready, awaiting or completed implementation.")
                row = rows[0]
                if (gate_issues(feature, owner, packages) or
                        any(item["category"] not in {"live", "manual", "verification", "reported", "owner"} for item in row["issues"])):
                    return "verification prerequisites unavailable"
                if feature["status"] == "complete" and not feature.get("gates", {}).get("manual"):
                    metadata = git_metadata(workspace)
                    checks = automated_verify(runner, workspace, policy, features, feature, owner, record)
                    check_git_metadata(workspace, metadata)
                    if entries != worktree_entries(workspace, extra=True):
                        raise RuntimeError("Verification changed candidate source files.")
                    record["verified"].append(feature["id"])
                    record.setdefault("checks", {})[feature["id"]] = checks
                    return "verification-only checks passed"
                materialize_verified(runner, workspace, policy, entries, entries, features, feature,
                                     owner, head, branch, args, record)
                return "verification-only checks passed"
            next_row = next((row for row in rows if row["eligible"]), None)
            if next_row is None:
                return "no eligible work"
            identifier = next_row["feature"]
            record["current_feature"] = identifier
            record["current_status"] = "in progress"
            feature = next(item for item in features if item["id"] == identifier)
            prompt = (CODING_PROMPT.read_text() + f"\n\nImplement {identifier} only. "
                      "Set only its status to ready when done. Use synthetic data."
                      " If blocked, follow the structured blocker protocol." + prompt_policy())
            if identifier == "F071":
                prompt += "\nApproved publish mode: " + owner.read("approvals")["linux.publish-mode"]["decision"]
            launch_agent(runner, workspace, policy, prompt, args, record, owner, identifier, feature["name"])
            after = worktree_entries(workspace, extra=True)
            changes = changed_entries(entries, after)
            record["changed_files"] = len(changes)
            check_paths(changes)
            check_ignore_integrity(workspace, entries, after)
            ensure_baseline(head, branch)
            if REPORT in changes:
                if changes != {REPORT} or REPORT not in after:
                    raise RuntimeError("Blocker handoff contained unexpected repository changes.")
                report_blocker(owner, workspace / REPORT, feature, context)
                record["current_status"] = "blocked"
                print(f"{identifier} reported a persisted prerequisite.")
                continue
            updated = load_candidate(workspace)
            validate_session_changes(features, updated, identifier)
            feature = next(item for item in updated if item["id"] == identifier)
            if feature["status"] != "ready":
                raise RuntimeError("Agent did not provide a ready handoff.")
            old_progress = PROGRESS_FILE.read_text()
            new_progress = (workspace / ".agent/progress.md").read_text()
            if not new_progress.startswith(old_progress) or len(new_progress) <= len(old_progress):
                raise RuntimeError("Agent did not append a valid progress entry.")
            materialize_verified(runner, workspace, policy, entries, after, updated, feature,
                                 owner, head, branch, args, record)
            if not args.autocommit:
                return "verified changes await owner checkpoint"
    return "iteration limit reached"


def confirm_manual(args, features, owner, runner, record):
    require_clean_repository()
    feature = next(item for item in features if item["id"] == args.confirm_manual)
    identifier = feature["id"]
    if not feature.get("gates", {}).get("manual") or feature["status"] not in {"awaiting_manual_verification", "complete"}:
        raise RuntimeError("No manual verification handoff exists for this feature.")
    if (identifier in LIVE) != args.attest_live:
        raise RuntimeError("For a live gate, run the owner-reviewed live checks and supply --attest-live.")
    if identifier in LIVE and runner.mode != "isolated":
        raise RuntimeError("Live acceptance requires --mode isolated and separate protected owner execution.")
    evidence = owner.read("evidence")
    result = evidence.get(identifier, {})
    head = run_git("rev-parse", "HEAD")
    current = revision(worktree_entries(ROOT), feature, owner)
    rows, _ = assessment(features, args, owner, {}, runner, worktree_entries(ROOT))
    if (gate_issues(feature, owner, {}) or
            any(item["category"] not in {"live", "manual", "reported"} for item in rows[0]["issues"])):
        raise RuntimeError("Owner or dependency gates remain unresolved.")
    if (not result.get("automated") or result.get("fingerprint") != current
            or (identifier in LIVE and result.get("execution_mode") != "isolated")):
        raise RuntimeError("Automated evidence is missing or stale. Run --resume-verification first.")
    # Display the approved acceptance scope. The explicit command is the owner attestation.
    scope = MANUAL[identifier]
    print(f"{identifier} {scope}")
    for criterion in feature["acceptanceCriteria"]:
        print(f"  {criterion}")
    feature["status"] = "complete"
    FEATURE_FILE.write_text(json.dumps(features, indent=2, ensure_ascii=False) + "\n")
    with PROGRESS_FILE.open("a") as progress:
        progress.write(f"\n### Owner acceptance: {identifier}\n- Scope: {scope}\n- Accepted revision: {head}\n")
        if identifier == "F075":
            live_status = release_live_status(features, owner, runner, args)
            for live_id, state in live_status.items():
                progress.write(f"- {live_id}: {state}\n")
            record["live_checks"] = live_status
            progress.write("- Physical Raspberry Pi and touchscreen checks remain outstanding.\n")
    if args.autocommit:
        checkpoint(record, feature, head)
    result.update({"accepted": True, "acceptance_id": uuid4().hex, "acceptance_scope": scope, "accepted_revision": head,
                   "accepted_at": datetime.now(timezone.utc).isoformat(), "live": args.attest_live})
    owner.write("evidence", evidence)
    record["completed"].append(identifier)
    return "owner acceptance recorded"


def summary(record):
    print(f"Execution mode: {record.get('mode', 'isolated')}")
    if record.get("mode") == "native":
        print(LIMITATION)
    if record.get("isolation_probes") == "passed":
        print("Isolation probes passed for this run.")
    print(f"\nTermination: {record['termination']}")
    if record.get("current_feature"):
        print(f"Feature: {record['current_feature']} — {record.get('current_status', record['termination'])}")
    if "duration_seconds" in record:
        print(f"Duration: {record['duration_seconds']}s")
    print(f"Coding sessions: {record['coding_sessions']}")
    if "changed_files" in record:
        print(f"Changed files: {record['changed_files']}")
    print("Completed:", ", ".join(record["completed"]) or "none")
    print("Verified:", ", ".join(record["verified"]) or "none")
    print("Commits:", ", ".join(record["commits"]) or "none")
    for identifier, checks in record.get("checks", {}).items():
        print(f"{identifier} checks passed: {', '.join(checks)}")
    for identifier, checks in record.get("failed_checks", {}).items():
        print(f"{identifier} checks failed: {', '.join(checks)}")
    for identifier, usage in record.get("token_usage", {}).items():
        print(f"{identifier} last reported token usage: {json.dumps(usage, sort_keys=True)}")
    print("Eligible remaining (prerequisite view):",
          ", ".join(row["feature"] for row in record["features"] if row["eligible"]) or "none")
    print("Blocked or waiting:",
          ", ".join(row["feature"] for row in record["features"] if row["issues"] and row["status"] != "complete") or "none")
    grouped = defaultdict(list)
    for row in record["features"]:
        for item in row["issues"]:
            grouped[(item["category"], item["id"], item["reason"], item["action"])].append(row["feature"])
    for (category, identifier, reason, action), features in sorted(grouped.items()):
        print(f"{category} {identifier} ({', '.join(features)}): {reason}.")
        if action:
            print(f"  {action}")
    for identifier, state in record.get("live_checks", {}).items():
        print(f"{identifier}: {state}")
    for failure in record["failures"]:
        print(f"Unexpected failure: {failure}")
    for path in record.get("session_logs", []):
        print(f"Sanitized session log: {path}")
    for path in record.get("retained_candidates", []):
        print(f"Unverified retained candidate: {path}")
    for path in record.get("retained_metadata", []):
        print(f"Failure metadata: {path}")
    for path in record.get("partial_candidates", []):
        print(f"Incomplete retained data (not verifiable): {path}")
    if record["failures"]:
        print("Review the failure and retained candidate, if any; then check --status before retrying.")
    if record.get("environment"):
        print(f"Runner: {record['environment']}")
    if grouped or record.get("environment"):
        print(f"Readiness: {STATUS} --mode {record['mode']}")
    if record.get("retained_candidates"):
        identifier = Path(record["retained_candidates"][-1]).name
        print(f"Review first; then: python3 scripts/autonomous_agent.py --mode {record['mode']} "
              f"--verify-retained-candidate {identifier}")
    elif record.get("current_feature"):
        print(f"Next: python3 scripts/autonomous_agent.py --mode {record['mode']} --status "
              f"--feature {record['current_feature']}")


def safe_failure_detail(detail):
    if detail.startswith(("Invalid feature ID:", "Duplicate feature ID:", "Unexpected files:")):
        return "Invalid feature plan or unexpected candidate files; untrusted details withheld."
    if re.match(r"^F\d{3} has unknown dependency:", detail):
        return "Invalid feature dependency; untrusted details withheld."
    prefixes = ("Protected-file modification detected:", "Unsafe path in candidate checkout:",
                "Unsafe parent path in candidate checkout:", "Non-regular or linked file in candidate checkout:",
                "Oversized file in candidate checkout:", "Initializer changed a path outside its assignment:")
    if not detail.startswith(prefixes):
        return display_text(detail)
    try:
        tracked = set(run_git("ls-files", "-z").split("\0"))
    except (OSError, subprocess.SubprocessError):
        tracked = set()
    tracked.update({".git", ".git/HEAD", ".git/index", ".git/config", ".git/info/exclude"})
    quoted = re.compile(r"""'(?:\\.|[^'\\])*'|"(?:\\.|[^"\\])*" """.strip())

    def replace(match):
        try:
            path = ast.literal_eval(match.group())
        except (ValueError, SyntaxError):
            return "'[untrusted path withheld]'"
        return match.group() if isinstance(path, str) and path in tracked else "'[untrusted path withheld]'"

    return display_text(quoted.sub(replace, detail))


def main(argv=None):
    parser = argparse.ArgumentParser(description="Smart Desk Dashboard Autonomous Agent")
    modes = parser.add_mutually_exclusive_group()
    for mode in ("init", "status", "dry-run", "list-blocked", "list-approvals", "check-isolation"):
        modes.add_argument("--" + mode, action="store_true")
    for mode in ("approve", "revoke", "resume-verification", "confirm-manual", "clear-blocker", "verify-retained-candidate"):
        modes.add_argument("--" + mode)
    parser.add_argument("--mode", choices=("native", "isolated"), help="Default: native; --check-isolation selects isolated.")
    parser.add_argument("--feature")
    parser.add_argument("--milestone", choices=sorted(MILESTONES))
    parser.add_argument("--decision", choices=sorted(DECISIONS))
    parser.add_argument("--expires-in-days", type=int)
    parser.add_argument("--attest-live", action="store_true")
    parser.add_argument("--max-iterations", type=int, default=1)
    parser.add_argument("--model", default="gpt-6.2-sol")
    parser.add_argument("--effort", default="medium", choices=("low", "medium", "high", "xhigh"))
    parser.add_argument("--timeout", type=int, default=1800)
    parser.add_argument("--autocommit", action="store_true")
    retention = parser.add_mutually_exclusive_group()
    retention.add_argument("--retain-failed-candidate", action="store_true",
                           help="Opt in to screened, unverified source retention after failure.")
    retention.add_argument("--no-retain-failed-candidate", action="store_true",
                           help="Disable even metadata retention after failure.")
    parser.add_argument("--output", choices=("readable", "verbose", "json", "quiet"), default="readable")
    args = parser.parse_args(argv)
    previous = (signal.signal(signal.SIGTERM, terminate_session)
                if threading.current_thread() is threading.main_thread() else None)
    try:
        if args.output == "json":
            terminal = JsonTerminal(sys.stdout)
            try:
                with redirect_stdout(terminal):
                    return run_main(args, parser)
            finally:
                terminal.finish()
        return run_main(args, parser)
    finally:
        if previous is not None:
            signal.signal(signal.SIGTERM, previous)


def run_main(args, parser):
    if args.mode is None:
        args.mode = "isolated" if args.check_isolation else "native"
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._:-]{0,99}", args.model):
        parser.error("Invalid model identifier.")
    if args.max_iterations < 1 or args.timeout < 1:
        parser.error("Iterations and timeout must be positive.")
    if args.decision and not args.approve or args.expires_in_days is not None and (
        not args.approve or not 1 <= args.expires_in_days <= 3650
    ):
        parser.error("Approval modifiers require --approve and a valid expiration.")
    if args.check_isolation and args.mode != "isolated":
        parser.error("--check-isolation requires --mode isolated.")
    if args.attest_live and not args.confirm_manual:
        parser.error("--attest-live requires --confirm-manual.")
    if args.resume_verification or args.confirm_manual:
        if args.feature or args.milestone:
            parser.error("Recovery and manual acceptance already select a specific feature.")
        args.feature = args.resume_verification or args.confirm_manual
    if args.verify_retained_candidate and (args.feature or args.milestone):
        parser.error("Retained candidate verification selects its own feature.")
    passive = args.status or args.dry_run or args.list_blocked
    owner_mode = args.list_approvals or args.approve or args.revoke or args.clear_blocker
    if args.max_iterations > 1 and not (args.autocommit or passive or owner_mode):
        parser.error("Multiple coding iterations require --autocommit.")
    if args.init and (args.feature or args.milestone):
        parser.error("Initialization does not select a feature.")
    if (args.approve or args.revoke) and (args.approve or args.revoke) not in APPROVALS:
        parser.error("Unknown approval identifier.")
    if (owner_mode or args.confirm_manual) and (Path("/policy/marker").is_file() or os.environ.get("SMART_DESK_HARNESS_CHILD") == "1"):
        parser.error("Owner commands must run outside the isolated execution container.")
    owner = OwnerState()
    started = time.monotonic()
    record = {"completed": [], "verified": [], "commits": [], "coding_sessions": 0,
              "features": [], "failures": [], "termination": None, "mode": args.mode,
              "output_mode": args.output}
    report = not owner_mode
    try:
        if owner.directory.resolve().is_relative_to(ROOT):
            raise RuntimeError("Owner state must be outside the project checkout.")
        features = [] if args.init else load_features()
        if args.feature and args.feature not in {f["id"] for f in features}:
            parser.error("Unknown feature identifier.")
        if args.clear_blocker and args.clear_blocker not in {f["id"] for f in features}:
            parser.error("Unknown blocker feature identifier.")
        with owner_lock(owner) if not (passive or args.list_approvals) else nullcontext():
            if owner_mode:
                return approval_command(args, owner, features)
            runner = NativeRunner(ROOT) if args.mode == "native" else Runner(ROOT, owner)
            if passive:
                packages = {}
                if runner.available():
                    with tempfile.TemporaryDirectory(prefix="smart-desk-status-") as directory:
                        workspace, policy = prepare_checkout(Path(directory).resolve())
                        packages = preflight(runner, workspace, policy)
                    if args.mode == "isolated":
                        record["environment"] = "Readiness only. Run --mode isolated --check-isolation to test isolation."
                else:
                    setup = NATIVE_SETUP if args.mode == "native" else SETUP
                    record["environment"] = f"{args.mode.title()} runner unavailable. {setup}"
                record["features"], _ = assessment(features, args, owner, packages, runner, worktree_entries(ROOT))
                if args.list_blocked:
                    record["features"] = [row for row in record["features"] if row["issues"]]
                record["termination"] = "dry run" if args.dry_run else "status only"
            elif args.confirm_manual:
                record["termination"] = confirm_manual(args, features, owner, runner, record)
            elif args.verify_retained_candidate:
                record["termination"] = verify_retained(args, owner, runner, record)
            else:
                record["termination"] = run_sessions(args, owner, runner, record)
            if not passive:
                refresh_summary(args, owner, runner, record)
                record["duration_seconds"] = int(time.monotonic() - started)
                owner.write("last-run", record)
    except KeyboardInterrupt as error:
        record["termination"] = "interrupted"
        record["current_status"] = "interrupted"
        record["duration_seconds"] = int(time.monotonic() - started)
        if report:
            if not passive:
                try:
                    with owner_lock(owner):
                        owner.write("last-run", record)
                except (RuntimeError, OSError):
                    pass
            summary(record)
        return 143 if isinstance(error, TerminationRequested) else 130
    except (RuntimeError, OSError, ValueError, subprocess.SubprocessError) as error:
        # Never print subprocess output, candidate JSON or credentials.
        detail = safe_failure_detail(str(error)) if isinstance(error, RuntimeError) else {
            subprocess.TimeoutExpired: "Process timed out and was cleaned up.",
            subprocess.CalledProcessError: "Git or a subprocess returned an unexpected failure.",
        }.get(type(error), "Invalid or unavailable local state.")
        record["failures"].append(detail)
        record["termination"] = "unexpected failure"
        record["current_status"] = "failed"
        record["duration_seconds"] = int(time.monotonic() - started)
        if report and not passive:
            try:
                with owner_lock(owner):
                    owner.write("last-run", record)
            except (RuntimeError, OSError):
                pass
        if not report:
            print(f"ERROR: {detail}", file=sys.stderr)
            return 1
    record["duration_seconds"] = int(time.monotonic() - started)
    if report:
        summary(record)
        if not passive and (owner.directory / "last-run.json").is_file():
            print(f"Execution record: {owner.directory / 'last-run.json'}")
    return int(bool(record["failures"]) or (args.check_isolation and record["termination"] != "isolation probes passed"))


def release_live_status(features, owner, runner, args):
    chart_args = argparse.Namespace(**vars(args))
    chart_args.feature = chart_args.milestone = None
    rows, _ = assessment(features, chart_args, owner, {}, runner, worktree_entries(ROOT))
    return {row["feature"]: ("Owner-accepted live evidence" if row["status"] == "complete" and not row["issues"]
                             else "Connected-release limitation, current live evidence unavailable")
            for row in rows if row["feature"] in LIVE}


def refresh_summary(args, owner, runner, record):
    if args.init:
        return
    retained = {item["id"]: (item["reason"], item["action"])
                for row in record["features"] for item in row["issues"] if item["category"] == "preflight"}
    record["features"], _ = assessment(load_features(), args, owner, retained, runner,
                                       worktree_entries(ROOT, extra=True))


def approval_command(args, owner, features):
    records = owner.read("approvals")
    feature_map = {item["id"]: item for item in features}
    if args.list_approvals:
        for identifier, (feature, scope) in APPROVALS.items():
            if feature in feature_map:
                state = approval_state(records, identifier, feature_map[feature])
                details = ""
                if state == "valid":
                    item = records[identifier]
                    details = f" [{item['record_id']}, {item['issued']}, expires {item['expires'] or 'never'}]"
                    if item.get("decision"):
                        details += f" {item['decision']}"
                print(f"{identifier} ({feature}) {state}{details}\n  {scope}")
        return 0
    if args.clear_blocker:
        blockers = owner.read("blockers")
        blockers.pop(args.clear_blocker, None)
        owner.write("blockers", blockers)
        print(f"Cleared reviewed blocker for {args.clear_blocker}.")
        return 0
    identifier = args.approve or args.revoke
    feature_id, scope = APPROVALS[identifier]
    if feature_id not in feature_map:
        raise RuntimeError("Approval feature is absent from this repository.")
    print(f"{identifier} ({feature_id})\n  {scope}")
    if args.approve:
        days = args.expires_in_days or (30 if identifier.endswith((".live", ".access")) or identifier == "sheets.account" else None)
        records[identifier] = grant_approval(identifier, feature_map[feature_id], args.decision, days)
        print(f"Approval recorded as {records[identifier]['record_id']}.")
    else:
        if identifier not in records or not isinstance(records[identifier], dict):
            raise RuntimeError("No approval record to revoke.")
        records[identifier]["revoked"] = True
        records[identifier]["revoked_at"] = datetime.now(timezone.utc).isoformat()
        print("Approval revoked.")
    owner.write("approvals", records)
    return 0


if __name__ == "__main__":
    sys.exit(main())
