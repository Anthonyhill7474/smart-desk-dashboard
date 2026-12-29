
import argparse
import ctypes
import json
import os
import shlex
import signal
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET

from contextlib import contextmanager
from pathlib import Path
from protection import is_allowed_path


ROOT = Path(__file__).resolve().parents[1]

BACKEND_PROJECT = (
    ROOT / "backend" / "SmartDeskDashboard.Api.csproj"
)

FRONTEND = ROOT / "frontend"

VERIFICATION_TIMEOUT = 600
STARTUP_TIMEOUT = 30


def child_processes():
    """Map each parent PID to its children (/proc on Linux images without ps)."""
    pairs = []
    proc = Path("/proc")

    if (proc / "self" / "stat").is_file():
        for entry in proc.glob("[0-9]*/stat"):
            try:
                fields = entry.read_text(errors="replace").rsplit(")", 1)[1]
            except OSError:
                continue
            pairs.append((int(entry.parent.name), int(fields.split()[1])))
    else:
        try:
            listing = subprocess.run(
                ["ps", "-A", "-o", "pid=", "-o", "ppid="],
                capture_output=True, text=True, check=True, timeout=15
            ).stdout
            pairs = [tuple(map(int, line.split())) for line in listing.splitlines()]
        except PermissionError:
            # The setuid ps cannot run inside the macOS test sandbox.
            pairs = libproc_children()

    children = {}
    for pid, parent in pairs:
        children.setdefault(parent, []).append(pid)

    return children


def libproc_children():
    library = ctypes.CDLL("/usr/lib/libproc.dylib")
    everyone = (ctypes.c_int * 65536)()
    total = library.proc_listallpids(everyone, ctypes.sizeof(everyone))
    children = (ctypes.c_int * 4096)()
    return [
        (children[index], parent)
        for parent in everyone[:max(total, 0)]
        for index in range(max(library.proc_listchildpids(parent, children, ctypes.sizeof(children)), 0))
    ]


def signal_quietly(send, target, signum):
    try:
        send(target, signum)
    except (ProcessLookupError, PermissionError):
        pass


def kill_process_tree(process):
    """Kill a running child and all descendants, including other process groups.

    Call only before the child is reaped. Each process is stopped before the
    next scan so it cannot fork or orphan descendants while being collected.
    """
    stopped = set()

    try:
        found = {process.pid}
        while found:
            for pid in found:
                signal_quietly(os.kill, pid, signal.SIGSTOP)
            stopped |= found
            children = child_processes()
            found = {
                child for parent in stopped
                for child in children.get(parent, ())
            } - stopped - {os.getpid()}
    finally:
        for pid in stopped:
            signal_quietly(os.kill, pid, signal.SIGKILL)


def run_check(command, cwd=None):
    printable = shlex.join(command)

    print(f"\n[VERIFY] {printable}", flush=True)

    # A separate session keeps a group-wide interrupt from ending the
    # intermediate parent before its descendants have been collected.
    process = subprocess.Popen(
        command,
        cwd=cwd or ROOT,
        env={**os.environ, "CI": "true"},
        start_new_session=True
    )

    try:
        returncode = process.wait(timeout=VERIFICATION_TIMEOUT)
    finally:
        try:
            if process.returncode is None:
                kill_process_tree(process)
        finally:
            # Also remove same-group descendants left by an exited parent.
            signal_quietly(os.killpg, process.pid, signal.SIGKILL)
            process.wait()

    if returncode:
        raise subprocess.CalledProcessError(returncode, command)

    print("[PASS] Verification succeeded.")

    return printable


@contextmanager
def stage(label):
    """Name the failing check with a fixed label; tool output is never persisted."""
    try:
        yield
    except subprocess.TimeoutExpired:
        print(f"\n[STAGE] {label} timed out", flush=True)
        raise
    except BaseException:
        print(f"\n[STAGE] {label} failed", flush=True)
        raise
    print(f"\n[STAGE] {label} passed", flush=True)


def get_available_port():
    with socket.socket(
        socket.AF_INET,
        socket.SOCK_STREAM
    ) as sock:
        sock.bind(("127.0.0.1", 0))

        return sock.getsockname()[1]


def stop_process(process):
    try:
        os.killpg(process.pid, signal.SIGTERM)
    except ProcessLookupError:
        pass

    try:
        process.wait(timeout=5)
    except subprocess.TimeoutExpired:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass

        process.wait()


def get_http_response(url):
    opener = urllib.request.build_opener(
        urllib.request.ProxyHandler({})
    )

    try:
        with opener.open(url, timeout=2) as response:
            return response.status, response.read()

    except urllib.error.HTTPError as error:
        with error:
            return error.code, error.read()


def verify_backend_startup(health_required):
    if not BACKEND_PROJECT.exists():
        raise RuntimeError("Backend project is missing.")

    port = get_available_port()

    base_url = f"http://127.0.0.1:{port}"

    endpoint = "/api/health" if health_required else "/"

    expected_status = 200 if health_required else 404

    command = [
        "dotnet",
        "run",
        "--project",
        str(BACKEND_PROJECT),
        "--no-build",
        "--launch-profile",
        "Development",
        "--",
        "--urls",
        base_url
    ]

    print(f"\n[SMOKE] Starting backend on {base_url}")

    with tempfile.TemporaryFile() as output:
        process = subprocess.Popen(
            command,
            cwd=ROOT,
            stdout=output,
            stderr=subprocess.STDOUT,
            start_new_session=True
        )

        try:
            deadline = time.monotonic() + STARTUP_TIMEOUT

            while time.monotonic() < deadline:
                if process.poll() is not None:
                    raise RuntimeError(
                        "Backend exited before becoming ready."
                    )

                try:
                    status, body = get_http_response(
                        base_url + endpoint
                    )

                except (
                    urllib.error.URLError,
                    TimeoutError,
                    ConnectionError
                ):
                    time.sleep(0.5)
                    continue

                if status != expected_status:
                    raise RuntimeError(
                        f"Expected HTTP {expected_status}, "
                        f"received HTTP {status}."
                    )

                if health_required:
                    payload = json.loads(body)

                    if not isinstance(payload, dict):
                        raise RuntimeError(
                            "Health response must be a JSON object."
                        )

                    if payload.get("status") != "healthy":
                        raise RuntimeError(
                            "Health endpoint did not report healthy."
                        )

                print(
                    f"[PASS] GET {endpoint} "
                    f"returned HTTP {status}."
                )

                return (
                    f"Backend startup and GET {endpoint} "
                    f"(HTTP {status})"
                )

            raise RuntimeError(
                "Backend startup timed out."
            )

        except Exception:
            output.seek(0)

            print("\n--- Backend startup log ---")

            print(
                output.read().decode(
                    "utf-8",
                    errors="replace"
                )
            )

            raise

        finally:
            stop_process(process)
            print("[SMOKE] Backend process stopped.")


def discover_dotnet_projects():
    projects = []

    for directory in ("backend", "tests"):
        base = ROOT / directory

        for project in base.rglob("*.csproj"):
            relative = project.relative_to(ROOT)

            if any(
                part in {"bin", "obj", "node_modules"}
                for part in relative.parts
            ):
                continue

            projects.append(project)

    return sorted(set(projects))


def is_test_project(project):
    content = project.read_text().lower()

    return (
        project.stem.lower().endswith("tests")
        or "microsoft.net.test.sdk" in content
        or "<istestproject>true</istestproject>" in content
    )


def verify_backend_tests(project):
    with tempfile.TemporaryDirectory() as temp_dir:
        command = [
            "dotnet",
            "test",
            str(project),
            "--logger",
            "trx",
            "--results-directory",
            temp_dir
        ]

        result = run_check(command)

        reports = list(Path(temp_dir).rglob("*.trx"))

        if not reports:
            raise RuntimeError(
                f"No test results produced by {project.name}"
            )

        passed = 0
        failed = 0

        for report in reports:
            root = ET.parse(report).getroot()

            for counters in root.findall(".//{*}Counters"):
                passed += int(counters.get("passed", "0"))
                failed += int(counters.get("failed", "0"))

        if passed == 0 or failed > 0:
            raise RuntimeError(
                f"{project.name}: "
                f"{passed} passed, {failed} failed."
            )

        print(f"[PASS] {passed} backend tests passed.")

        return result


def verify_feature(features):
    completed = {
        feature["id"]
        for feature in features
        if feature["status"] == "complete"
    }

    checks = []

    print("\n=== Independent Verification ===")

    # F001: Backend build
    if "F001" in completed:
        if not BACKEND_PROJECT.exists():
            raise RuntimeError("Backend project missing.")

        with stage("backend-build"):
            checks.append(
                run_check([
                    "dotnet",
                    "build",
                    str(BACKEND_PROJECT)
                ])
            )

    # F002: Backend automated tests
    if "F002" in completed:
        with stage("backend-tests"):
            projects = discover_dotnet_projects()

            test_projects = [
                project
                for project in projects
                if is_test_project(project)
            ]

            if not test_projects:
                raise RuntimeError(
                    "Expected backend tests but found none."
                )

            for project in test_projects:
                checks.append(
                    verify_backend_tests(project)
                )

    # F001: Verify backend startup
    # F003 onward: Verify health endpoint
    if "F001" in completed:
        with stage("backend-startup"):
            checks.append(
                verify_backend_startup(
                    health_required="F003" in completed
                )
            )

    # F004: Frontend build
    if "F004" in completed:
        with stage("frontend-build"):
            if not (FRONTEND / "package.json").exists():
                raise RuntimeError("Frontend package.json missing.")

            checks.append(
                run_check(
                    ["npm", "run", "build"],
                    cwd=FRONTEND
                )
            )

    # F005: Frontend automated tests
    if "F005" in completed:
        with stage("frontend-tests"):
            checks.append(
                run_check(
                    ["npm", "test"],
                    cwd=FRONTEND
                )
            )

    # F032: End-to-end browser tests
    if "F032" in completed:
        with stage("browser-tests"):
            checks.append(
                run_check(
                    ["npm", "run", "test:e2e"],
                    cwd=FRONTEND
                )
            )

    if not checks:
        raise RuntimeError(
            "No verification checks were executed."
        )

    print("\nAll independent verification checks passed.")

    return checks


def git(*args):
    result = subprocess.run(
        ["git", "-c", "core.fsmonitor=false", *args],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=True
    )

    return result.stdout


def changed_paths():
    tracked = git(
        "diff",
        "--name-only",
        "--no-renames",
        "-z",
        "HEAD",
        "--"
    )

    untracked = git(
        "ls-files",
        "--others",
        "--exclude-standard",
        "-z"
    )

    return {
        path
        for path in (tracked + untracked).split("\0")
        if path
    }


def commit_feature(feature, expected_head):
    if git("rev-parse", "HEAD").strip() != expected_head:
        raise RuntimeError(
            "Git HEAD changed unexpectedly."
        )

    paths = changed_paths()

    if not paths:
        raise RuntimeError("No changes available to commit.")

    unexpected = [
        path
        for path in paths
        if not is_allowed_path(path)
    ]

    if unexpected:
        raise RuntimeError(
            "Unexpected files:\n" + "\n".join(unexpected)
        )

    subprocess.run(
        [
            "git",
            "-c", "core.fsmonitor=false",
            "--literal-pathspecs",
            "add",
            "-A",
            "--",
            *sorted(paths)
        ],
        cwd=ROOT,
        check=True,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.PIPE,
    )

    staged_paths = {
        path
        for path in git(
            "diff",
            "--cached",
            "--name-only",
            "--no-renames",
            "-z"
        ).split("\0")
        if path
    }

    if staged_paths != paths:
        raise RuntimeError(
            "Staged files differ from inspected files."
        )

    subprocess.run(
        ["git", "-c", "core.fsmonitor=false", "diff", "--cached", "--check"],
        cwd=ROOT,
        check=True,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.PIPE,
    )

    message = f"{feature['id']}: {feature['name']}"

    subprocess.run(
        ["git", "-c", "core.hooksPath=/dev/null", "-c", "core.fsmonitor=false", "commit", "-m", message],
        cwd=ROOT,
        check=True,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.PIPE,
    )

    if git("status", "--porcelain").strip():
        raise RuntimeError(
            "Working tree is not clean after commit."
        )

    commit_hash = git(
        "rev-parse",
        "--short",
        "HEAD"
    ).strip()

    print(f"\n[COMMIT] {commit_hash} — {message}")

    return commit_hash


def main():
    parser = argparse.ArgumentParser(
        description="Run independent feature verification."
    )

    parser.add_argument(
        "--feature",
        required=True,
        help="Feature to verify without changing its status."
    )

    args = parser.parse_args()

    feature_file = ROOT / ".agent" / "feature_list.json"

    features = json.loads(feature_file.read_text())

    assigned = next(
        (
            item for item in features
            if item["id"] == args.feature
        ),
        None
    )

    if assigned is None:
        parser.error("Unknown feature ID.")

    completed = {
        item["id"]
        for item in features
        if item["status"] == "complete"
    }

    if not set(assigned["dependencies"]).issubset(completed):
        parser.error("Feature dependencies are incomplete.")

    # Prospective completion in memory only.
    assigned["status"] = "complete"

    verify_feature(features)


if __name__ == "__main__":
    main()
