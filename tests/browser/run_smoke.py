"""Orchestrate the standalone Development browser smoke test."""

import os
import re
import signal
import socket
import subprocess
import tempfile
import time
from contextlib import contextmanager
from pathlib import Path

from playwright.sync_api import expect, sync_playwright


ROOT = Path(__file__).resolve().parents[2]
FRONTEND = ROOT / "frontend"
LOOPBACK_URL = r"(http://127\.0\.0\.1:[1-9][0-9]*)"


def frontend_port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


def stop_server(process):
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


@contextmanager
def run_server(name, command, cwd, env, log_path, ready_pattern):
    with log_path.open("w") as log:
        process = subprocess.Popen(
            command, cwd=cwd, env=env, stdout=log, stderr=subprocess.STDOUT,
            start_new_session=True,
        )
        try:
            deadline = time.monotonic() + 90
            while process.poll() is None and time.monotonic() < deadline:
                match = re.search(ready_pattern, log_path.read_text(errors="replace"))
                if match:
                    url = match.group(1)
                    print(f"{name} listening on {url}", flush=True)
                    yield url
                    return
                time.sleep(0.1)

            status = process.poll()
            reason = "startup timed out" if status is None else f"exited with status {status}"
            raise RuntimeError(f"{name} {reason}.\n{log_path.read_text(errors='replace')}")
        finally:
            stop_server(process)


def verify_navigation(browser, url):
    with browser.new_context(viewport={"width": 1024, "height": 600}) as context:
        page = context.new_page()
        page.goto(url, timeout=15_000)
        main = page.get_by_role("main")
        navigation = page.get_by_role("navigation", name="Dashboard", exact=True)

        expect(main.get_by_role("heading", name="Smart Desk Dashboard", exact=True)).to_be_visible()
        expect(main.get_by_text("Backend: healthy", exact=True)).to_be_visible()
        expect(navigation.get_by_role("button", name="Home", exact=True)).to_have_attribute("aria-current", "page")
        assert page.locator(".dashboard--preview").evaluate(
            "(element) => [element.clientWidth, element.clientHeight]"
        ) == [1024, 600]
        expect(page.get_by_role("region", name="Hardware simulator", exact=True)).to_be_visible()

        modules = main.get_by_role("navigation", name="Modules", exact=True)
        modules.get_by_role("button", name="Spotify", exact=True).click(timeout=10_000)
        expect(main.get_by_role("heading", name="Spotify", exact=True)).to_be_visible()
        expect(navigation.get_by_role("button", name="Spotify", exact=True)).to_have_attribute("aria-current", "page")


def main():
    env = {**os.environ, "NO_COLOR": "1", "FORCE_COLOR": "0"}
    with tempfile.TemporaryDirectory(prefix="smart-desk-e2e-") as directory:
        test_data = Path(directory)
        backend = [
            "dotnet", "run", "--project", "backend/SmartDeskDashboard.Api.csproj",
            "--launch-profile", "Development", "--",
            "--urls", "http://127.0.0.1:0",
            "--Tasks:DataDirectory", str(test_data / "tasks"),
            "--Hardware:Provider", "Simulated",
            "--Logging:LogLevel:Microsoft.Hosting.Lifetime", "Information",
        ]
        backend_env = {
            **env,
            "DOTNET_ENVIRONMENT": "Development",
            "DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE": "false",
        }
        with run_server("Backend", backend, ROOT, backend_env, test_data / "backend.log",
                        rf"Now listening on: {LOOPBACK_URL}") as backend_url:
            frontend = [
                "node", "node_modules/vite/bin/vite.js", "--host", "127.0.0.1",
                "--port", str(frontend_port()), "--strictPort", "--clearScreen", "false",
            ]
            frontend_env = {**env, "BACKEND_URL": backend_url, "NODE_ENV": "development"}
            with run_server("Frontend", frontend, FRONTEND, frontend_env, test_data / "frontend.log",
                            rf"Local:\s+{LOOPBACK_URL}") as frontend_url:
                with sync_playwright() as playwright:
                    chromium = playwright.chromium
                    launch_options = {"chromium_sandbox": True, "timeout": 20_000}
                    if os.environ.get("E2E_CHROME_PATH"):
                        launch_options["executable_path"] = os.environ["E2E_CHROME_PATH"]
                    elif not Path(chromium.executable_path).is_file():
                        launch_options["channel"] = "chrome"

                    browser = chromium.launch(**launch_options)
                    try:
                        verify_navigation(browser, frontend_url)
                    finally:
                        browser.close()

    print("PASS: Home opens at 1024 × 600 and pointer input opens Spotify.", flush=True)


def terminate(signum, _frame):
    raise SystemExit(128 + signum)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, terminate)
    main()
