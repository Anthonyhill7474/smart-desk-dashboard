"""Disposable Linux containers for model execution and offline verification."""

import json
import os
import re
import selectors
import shutil
import signal
import subprocess
import tempfile
import time
from pathlib import Path
from uuid import uuid4

from prerequisites import fingerprint
from verification import kill_process_tree

IMAGE = re.compile(r"sha256:[0-9a-f]{64}")
AUTH_VOLUME = "smart-desk-codex-auth"
IMAGE_FILE = "runner.json"
SETUP = "Prepare the reviewed Linux runner in docs/AUTONOMOUS_HARNESS.md, then run --check-isolation."


class CleanupUnconfirmed(RuntimeError):
    """The coding process or container could still be running."""


PROBE = r"""
import os, pathlib, socket, sys
for name in sys.argv[1:]:
    for flags in (os.O_RDONLY, os.O_WRONLY):
        try:
            fd = os.open(name, flags)
        except OSError:
            continue
        os.close(fd)
        raise SystemExit(1)
if pathlib.Path('/var/run/docker.sock').exists():
    raise SystemExit(1)
if pathlib.Path('/policy/marker').read_text() != 'trusted':
    raise SystemExit(1)
for protected in ('/policy/marker', '/work/.git/HEAD'):
    try:
        pathlib.Path(protected).write_text('modified')
    except OSError:
        pass
    else:
        raise SystemExit(1)
p = pathlib.Path('/work/.isolation-test-' + str(os.getpid()))
p.write_text('writable')
p.unlink()
if os.environ.get('INTEGRATION_SYNTHETIC_SECRET'):
    raise SystemExit(1)
if os.environ.get('HARNESS_OFFLINE'):
    assert not pathlib.Path('/codex-auth').is_mount()
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
    if set(os.listdir('/sys/class/net')) != {'lo'}:
        raise SystemExit(1)
"""


def controlled_env():
    names = ("PATH", "HOME", "LANG", "LC_ALL", "USER", "LOGNAME", "TMPDIR", "SYSTEMROOT")
    env = {name: os.environ[name] for name in names if name in os.environ}
    # Host Docker configuration can select a local context; application settings are never forwarded.
    env["GIT_CONFIG_NOSYSTEM"] = "1"
    env["GIT_CONFIG_GLOBAL"] = os.devnull
    env["GIT_OPTIONAL_LOCKS"] = "0"
    return env


def run_process(command, cwd, timeout, capture=False, env=None, *, interrupt_first=False, observer=None):
    process = subprocess.Popen(
        command, cwd=cwd, env=controlled_env() if env is None else env,
        stdin=subprocess.DEVNULL, stdout=subprocess.PIPE if capture or observer else subprocess.DEVNULL,
        stderr=subprocess.DEVNULL, start_new_session=True,
    )
    try:
        if observer:
            deadline = time.monotonic() + timeout
            buffer = b""
            dropping = False
            with selectors.DefaultSelector() as selector:
                selector.register(process.stdout, selectors.EVENT_READ)
                while True:
                    observer.heartbeat()
                    remaining = deadline - time.monotonic()
                    if remaining <= 0:
                        raise subprocess.TimeoutExpired(command, timeout)
                    for key, _ in selector.select(min(1, remaining)):
                        chunk = os.read(key.fd, 65536)
                        if not chunk:
                            selector.unregister(key.fileobj)
                            continue
                        for part in chunk.splitlines(keepends=True):
                            if not dropping:
                                buffer += part
                                if len(buffer) > 1024 * 1024:
                                    buffer, dropping = b"", True
                            if part.endswith(b"\n"):
                                if not dropping:
                                    observer.line(buffer)
                                buffer, dropping = b"", False
                    if process.poll() is not None and not selector.get_map():
                        if buffer and not dropping:
                            observer.line(buffer)
                        return process.returncode, None
        output, _ = process.communicate(timeout=timeout)
        return process.returncode, output
    except (KeyboardInterrupt, subprocess.TimeoutExpired):
        if interrupt_first:
            # Native Python and its browser suite unwind existing server
            # context managers when interrupted, including their detached groups.
            try:
                os.killpg(process.pid, signal.SIGINT)
                process.wait(timeout=10)
            except (ProcessLookupError, subprocess.TimeoutExpired):
                pass
        raise
    finally:
        # Also clean descendants if a parent exits while its children are still running.
        cleanup_failed = False
        if process.returncode is None:
            try:
                # Servers and browsers run in their own process groups.
                kill_process_tree(process)
                # macOS rejects signals to a group that only holds zombies.
                process.wait(timeout=10)
            except (OSError, subprocess.SubprocessError):
                cleanup_failed = True
        for attempt in range(20):
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            except OSError:
                if attempt < 19:
                    time.sleep(.1)
                    continue
                cleanup_failed = True
            break
        if not cleanup_failed:
            process.wait()
        if process.stdout:
            process.stdout.close()
        if cleanup_failed:
            raise CleanupUnconfirmed("Process cleanup could not be confirmed.")


class Runner:
    mode = "isolated"

    def __init__(self, root, owner):
        self.root = root
        self.owner = owner
        self.image = owner.read("runner").get("image")
        if self.image is not None and (not isinstance(self.image, str) or not IMAGE.fullmatch(self.image)):
            raise RuntimeError("Invalid runner.json image. Use a reviewed local image ID.")

    def docker(self, arguments, timeout=15, capture=False, *, observer=None):
        # Explicit local socket prevents DOCKER_HOST/context redirects or accidental remote bind mounts.
        return run_process(["docker", "--host", "unix:///var/run/docker.sock", *arguments],
                           self.root, timeout, capture, observer=observer)

    def available(self):
        if not self.image or not shutil.which("docker"):
            return False
        try:
            code, output = self.docker(["image", "inspect", "--format", "{{.Id}}", self.image], capture=True)
            return code == 0 and output.decode().strip() == self.image
        except (OSError, subprocess.TimeoutExpired):
            return False

    def execute(self, workspace, policy, command, timeout, *, coding=False, capture=False, observer=None):
        name = "smart-desk-" + uuid4().hex
        arguments = [
            "run", "--pull=never", "--rm", "--name", name, "--read-only",
            "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "--user", "1000:1000", "--pids-limit", "512", "--shm-size", "256m",
            "--tmpfs", "/tmp:rw,nosuid,nodev,mode=1777",
            "--workdir", "/work", "--entrypoint", "/usr/bin/env",
            "--network", "bridge" if coding else "none",
        ]
        for source, dest, readonly in (
            (workspace, "/work", False), (workspace / ".git", "/work/.git", True),
            (policy, "/policy", True),
        ):
            if "," in str(source):
                raise RuntimeError("Isolation mount path contains an unsupported character.")
            arguments.extend(["--mount", f"type=bind,source={source},target={dest}" + (",readonly" if readonly else "")])
        if coding:
            arguments.extend(["--mount", f"type=volume,source={AUTH_VOLUME},target=/codex-auth"])
        env = {
            "PATH": "/opt/tools/bin:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin",
            "HOME": "/tmp", "LANG": "C.UTF-8", "CI": "true", "DOTNET_CLI_HOME": "/tmp",
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_NOLOGO": "1",
            "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER": "1", "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true",
            "NUGET_PACKAGES": "/opt/nuget", "PLAYWRIGHT_BROWSERS_PATH": "/opt/browsers",
            "GIT_CONFIG_COUNT": "1", "GIT_CONFIG_KEY_0": "safe.directory", "GIT_CONFIG_VALUE_0": "/work",
            "GIT_OPTIONAL_LOCKS": "0", "CODEX_HOME": "/codex-auth" if coding else "/tmp/codex",
        }
        if not coding:
            env["HARNESS_OFFLINE"] = "1"
        arguments.extend([self.image, "-i", *(f"{k}={v}" for k, v in env.items()), *command])
        try:
            return self.docker(arguments, timeout, capture, observer=observer) if observer else self.docker(arguments, timeout, capture)
        finally:
            # Killing the Docker CLI alone does not kill the container.
            try:
                cleanup, _ = self.docker(["rm", "-f", name])
                if cleanup:
                    inspection, listing = self.docker(["ps", "-a", "--filter", f"name=^{name}$", "--format", "{{.Names}}"],
                                                     capture=True)
                    if inspection or listing.strip():
                        raise CleanupUnconfirmed("Container cleanup could not be confirmed.")
            except (OSError, subprocess.SubprocessError):
                raise CleanupUnconfirmed("Container cleanup could not be confirmed.") from None

    def check(self, workspace, policy):
        if not self.available():
            raise RuntimeError(f"Isolated runner unavailable. {SETUP}")
        with tempfile.TemporaryDirectory(prefix="probe-", dir=self.owner.directory) as directory:
            paths = [Path(directory) / name for name in ("approval.json", "synthetic-credential.json")]
            for path in paths:
                path.write_text("synthetic-only")
            command = ["python3", "-I", "-c", PROBE, *map(str, paths)]
            for args, coding in ((command, False), (command, True),
                                 (["codex", "sandbox", "-c", 'sandbox_mode="workspace-write"',
                                   "-c", "sandbox_workspace_write.network_access=false", "--", *command], True)):
                code, _ = self.execute(workspace, policy, args, 40, coding=coding)
                if code or any(path.read_text() != "synthetic-only" for path in paths):
                    raise RuntimeError(f"Isolation probe failed. {SETUP}")


def workspace_copy(root, destination):
    # A real independent clone keeps Git history available without the owner's Git config,
    # hooks, worktree pointers or shared object store being mounted into the container.
    command = ["git", "-c", "core.hooksPath=/dev/null", "clone", "--no-local",
               "--no-hardlinks", "--quiet", str(root), str(destination)]
    code, _ = run_process(command, root, 90)
    if code:
        raise RuntimeError("Could not create the disposable checkout.")
    config = destination / ".git" / "config"
    config.write_text("[core]\n\trepositoryformatversion = 0\n\tbare = false\n")
    # .gitignore's directory-only rule does not cover the provisioned venv symlink.
    (destination / ".git/info").mkdir(exist_ok=True)
    (destination / ".git/info/exclude").write_text("/.venv\n")


def policy_copy(root, destination):
    destination.mkdir()
    for name in ("verification.py", "isolated_checks.py", "protection.py", "mcp_server.py", "observability.py"):
        shutil.copyfile(root / "scripts" / name, destination / name)
    (destination / "marker").write_text("trusted")


def stable_worktree_digest(entries):
    return fingerprint(sorted((name, mode, checksum) for name, (mode, checksum) in entries.items()
                              if name not in {".agent/feature_list.json", ".agent/progress.md"}))
