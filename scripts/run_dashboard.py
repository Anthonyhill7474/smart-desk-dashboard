#!/usr/bin/env python3
"""Start the owner-operated local dashboard without exposing configuration."""

import argparse
import json
import os
from pathlib import Path
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request


ROOT = Path(__file__).resolve().parent.parent
CALLBACK = "http://127.0.0.1:5080/api/integrations/spotify/callback"
BACKEND = "http://127.0.0.1:5080"
FRONTEND = "http://127.0.0.1:5173"
CONFIG = Path.home() / ".config" / "smart-desk-dashboard" / "config.json"
ENVIRONMENT = ("PATH", "HOME", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL", "TERM", "DOTNET_ROOT")


class StartupError(Exception):
    pass


def environments(mode, config=CONFIG, inherited=None):
    source = os.environ if inherited is None else inherited
    base = {key: source[key] for key in ENVIRONMENT if key in source}
    backend = dict(base, Integrations__Spotify__Provider="Disabled", Playback__Provider="Mock",
                   Integrations__OAuth__Storage="Memory")
    frontend = dict(base, BACKEND_URL=BACKEND)
    if mode == "spotify":
        try:
            with config.open(encoding="utf-8") as file:
                spotify = json.load(file)["spotify"]
            client_id, redirect = spotify["client_id"], spotify["redirect_uri"]
            if not isinstance(client_id, str) or not client_id.strip() or client_id == "REPLACE_WITH_SPOTIFY_CLIENT_ID":
                raise ValueError()
            if redirect != CALLBACK:
                raise ValueError()
        except (OSError, ValueError, TypeError, KeyError):
            raise StartupError("Spotify configuration is missing or invalid; review the owner configuration file.") from None
        backend.update(Integrations__Spotify__Provider="Spotify", Playback__Provider="Spotify",
                       Integrations__Spotify__ClientId=client_id.strip(),
                       Integrations__Spotify__RedirectUri=redirect, Integrations__OAuth__Storage="Keychain")
    return backend, frontend


def check_port(port):
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        try:
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            listener.bind(("127.0.0.1", port))
            listener.listen(1)
        except OSError:
            raise StartupError(f"Port {port} is unavailable; stop the other listener and retry.") from None


def check_dependencies():
    for executable in ("dotnet", "npm", "node"):
        if not shutil.which(executable):
            raise StartupError(f"{executable} is required but was not found on PATH.")
    if not (ROOT / "frontend" / "node_modules" / ".bin" / "vite").exists():
        raise StartupError("Frontend dependencies are missing; run npm ci in frontend after reviewing dependencies.")
    if not (ROOT / "backend" / "obj" / "project.assets.json").is_file():
        raise StartupError("Backend dependencies are missing; run dotnet restore for the backend project.")


def stream_output(process, name):
    # Application and build output can contain private values. Only publish fixed milestones.
    for line in process.stdout:
        if name == "backend" and line.strip() == "Now listening on: " + BACKEND:
            print("[backend] Listening on " + BACKEND, flush=True)
        elif " error " in line.lower() or line.lstrip().lower().startswith("error:"):
            print(f"[{name}] Error reported; details withheld to protect private data.", flush=True)


def launch(command, cwd, environment, name):
    process = subprocess.Popen(command, cwd=cwd, env=environment, stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, text=True, errors="replace",
                               start_new_session=True)
    threading.Thread(target=stream_output, args=(process, name), daemon=True).start()
    return process


def wait_ready(url, process, stop, timeout=60, other=None):
    deadline = time.monotonic() + timeout
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    while time.monotonic() < deadline:
        if stop.is_set():
            raise KeyboardInterrupt()
        if process.poll() is not None:
            raise StartupError(f"Required process exited during startup (exit {process.returncode}).")
        if other is not None and other.poll() is not None:
            raise StartupError(f"Backend exited during frontend startup (exit {other.returncode}).")
        try:
            with opener.open(url, timeout=0.5) as response:
                if response.status == 200:
                    if url.endswith("/api/health"):
                        data = json.loads(response.read(4096))
                        if data != {"status": "healthy"}:
                            raise StartupError("Backend health response was unexpected.")
                    return
        except (urllib.error.URLError, TimeoutError, ConnectionError):
            pass
        except (ValueError, UnicodeError):
            raise StartupError("Backend health response was invalid.") from None
        stop.wait(0.2)
    raise StartupError("Timed out waiting for application readiness.")


def shutdown(processes, timeout=5):
    for process in reversed(processes):
        try:
            os.killpg(process.pid, signal.SIGTERM)
        except ProcessLookupError:
            pass
    deadline = time.monotonic() + timeout
    for process in reversed(processes):
        try:
            process.wait(timeout=max(0, deadline - time.monotonic()))
        except subprocess.TimeoutExpired:
            pass
    # The leader can exit before a child, so check and stop each owned group.
    for process in reversed(processes):
        try:
            os.killpg(process.pid, 0)
        except ProcessLookupError:
            continue
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    for process in processes:
        process.wait()


def run(mode):
    if mode == "spotify" and sys.platform != "darwin":
        raise StartupError("Persistent Spotify authorization is unavailable on this platform; use mock mode.")
    backend_env, frontend_env = environments(mode)
    check_dependencies()
    check_port(5080)
    check_port(5173)
    stop = threading.Event()
    previous = {}
    processes = []
    try:
        for sig in (signal.SIGINT, signal.SIGTERM):
            previous[sig] = signal.signal(sig, lambda *_: stop.set())
        print(f"Starting dashboard in {mode} mode.", flush=True)
        processes.append(launch(["dotnet", "run", "--no-restore", "--project", str(ROOT / "backend" / "SmartDeskDashboard.Api.csproj"),
                                 "--launch-profile", "Development", "--", "--urls", BACKEND],
                                ROOT, backend_env, "backend"))
        wait_ready(BACKEND + "/api/health", processes[0], stop)
        processes.append(launch(["npm", "run", "dev", "--", "--host", "127.0.0.1", "--port", "5173", "--strictPort"],
                                ROOT / "frontend", frontend_env, "frontend"))
        wait_ready(FRONTEND + "/", processes[1], stop, other=processes[0])
        print(f"Dashboard: {FRONTEND}\nBackend: {BACKEND}\nPress Ctrl+C to stop.", flush=True)
        while not stop.wait(0.2):
            for name, process in zip(("Backend", "Frontend"), processes):
                if process.poll() is not None:
                    raise StartupError(f"{name} exited unexpectedly (exit {process.returncode}).")
    finally:
        shutdown(processes)
        for sig, handler in previous.items():
            signal.signal(sig, handler)


def main(argv=None):
    parser = argparse.ArgumentParser(description="Run the local Smart Desk Dashboard.")
    parser.add_argument("--mode", choices=("mock", "spotify"), default="mock")
    args = parser.parse_args(argv)
    try:
        run(args.mode)
    except KeyboardInterrupt:
        print("\nDashboard stopped.", flush=True)
        return 0
    except (StartupError, OSError) as error:
        print(f"Dashboard could not start or continue: {error}", file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
