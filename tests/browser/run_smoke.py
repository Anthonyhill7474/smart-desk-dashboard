"""Run browser workflows against isolated Development and Production hosts."""

import errno
import os
import re
import signal
import socket
import subprocess
import tempfile
import time
from contextlib import ExitStack, contextmanager
from pathlib import Path

from playwright.sync_api import sync_playwright

from appearance_scenarios import verify_appearance, verify_appearance_after_restart
from calendar_scenarios import verify_calendar
from fitness_scenarios import verify_fitness
from home_scenarios import verify_home
from investment_scenarios import verify_investments
from dashboard_scenarios import (
    VIEWPORT, create_tasks, expect_active, expect_live_interruption, pause_focus_session_before_restart, touch_page,
    verify_controls, verify_live_restart, verify_persisted_tasks, verify_transport_recovery,
)
from test_simulator_refinements import verify_development, verify_production
from priority_scenarios import verify_focus_summaries, verify_priorities
from spotify_scenarios import verify_spotify_connection
from weather_scenarios import verify_weather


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


@contextmanager
def dashboard_backend(env, test_data, stage, backend_url, production_assets=None):
    production = production_assets is not None
    environment = "Production" if production else "Development"
    backend = [
        "dotnet", "run", "--project", "backend/SmartDeskDashboard.Api.csproj",
        *(["--no-launch-profile"] if production else ["--launch-profile", "Development"]),
        "--", "--environment", environment, "--urls", backend_url,
        *(["--webroot", str(production_assets)] if production else []),
        "--Tasks:DataDirectory", str(test_data / ("production-tasks" if production else "tasks")),
        "--Hardware:Provider", "Simulated",
        "--Logging:LogLevel:Microsoft.Hosting.Lifetime", "Information",
    ]
    backend_env = {
        **env,
        "ASPNETCORE_ENVIRONMENT": environment,
        "DOTNET_ENVIRONMENT": environment,
        "DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE": "false",
    }
    with run_server(f"{stage} backend", backend, ROOT, backend_env, test_data / f"{stage}-backend.log",
                    rf"Now listening on: {LOOPBACK_URL}") as url:
        yield url


@contextmanager
def dashboard_frontend(env, test_data, stage, backend_url):
    port = str(frontend_port())
    frontend_env = {**env, "BACKEND_URL": backend_url, "NODE_ENV": "development"}
    frontend = [
        "node", "node_modules/vite/bin/vite.js", "--host", "127.0.0.1",
        "--port", port, "--strictPort", "--clearScreen", "false",
    ]
    with run_server(f"{stage} frontend", frontend, FRONTEND, frontend_env,
                    test_data / f"{stage}-frontend.log", rf"Local:\s+{LOOPBACK_URL}") as url:
        yield url


@contextmanager
def launch_browser():
    with sync_playwright() as playwright:
        chromium = playwright.chromium
        # Keep real scrollbar gutters: swipe exclusion depends on them, and headless hides them by default.
        options = {"chromium_sandbox": True, "timeout": 20_000, "ignore_default_args": ["--hide-scrollbars"]}
        if os.environ.get("E2E_CHROME_PATH"):
            options["executable_path"] = os.environ["E2E_CHROME_PATH"]
        elif not Path(chromium.executable_path).is_file():
            options["channel"] = "chrome"

        browser = chromium.launch(**options)
        try:
            yield browser
        finally:
            browser.close()


def verify_spotify_browser_authorization(env, test_data):
    with socket.socket() as listener:
        try:
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            listener.bind(("127.0.0.1", 5080))
            listener.listen(1)
        except OSError as error:
            if error.errno == errno.EADDRINUSE:
                raise RuntimeError("Port 5080 is already in use; the synthetic Spotify browser check requires it.") from error
            if error.errno in (errno.EACCES, errno.EPERM):
                raise RuntimeError("Permission denied opening loopback port 5080 for the synthetic Spotify browser check.") from error
            raise
    spotify_env = {
        **env,
        "Integrations__Spotify__Provider": "Spotify",
        "Integrations__Spotify__ClientId": "synthetic-browser-client",
        "Integrations__Spotify__RedirectUri": "http://127.0.0.1:5080/api/integrations/spotify/callback",
        "Integrations__OAuth__Storage": "Memory",
        "Playback__Provider": "Mock",
    }
    with dashboard_backend(spotify_env, test_data, "spotify-fixture", "http://127.0.0.1:5080"), launch_browser() as browser:
        page = browser.new_page()
        original_redirect = []

        def intercept_connect(route):
            response = route.fetch(max_redirects=0)
            headers = dict(response.headers)
            original_redirect.append(headers.get("location", ""))
            headers["location"] = "/api/health"
            route.fulfill(response=response, headers=headers)

        page.route("**/api/integrations/spotify/connect", intercept_connect)
        response = page.goto("http://127.0.0.1:5080/api/integrations/spotify")
        assert response.status == 200 and response.header_value("referrer-policy") == "same-origin"
        assert page.get_by_role("link", name="Back to dashboard").get_attribute("href") == "http://127.0.0.1:5173/"
        with page.expect_response(lambda item: item.url.endswith("/connect")) as result:
            page.get_by_role("button", name="Authorize Spotify").click()
        assert result.value.status == 303
        assert result.value.header_value("referrer-policy") == "no-referrer"
        assert len(original_redirect) == 1 and original_redirect[0].startswith("https://accounts.spotify.com/authorize?")
        page.wait_for_url("http://127.0.0.1:5080/api/health")
        assert "healthy" in page.locator("body").inner_text()
        invalid = page.goto("http://127.0.0.1:5080/api/integrations/spotify/callback")
        assert invalid.status == 400 and invalid.header_value("referrer-policy") == "no-referrer"
    print("PASS: Synthetic browser authorization form, redirect and callback protections", flush=True)


def verify_spotify_dashboard_connection(env, test_data, production_assets):
    spotify_env = {
        **env,
        "Integrations__Spotify__Provider": "Spotify",
        "Integrations__Spotify__ClientId": "synthetic-browser-client",
        "Integrations__Spotify__RedirectUri": "http://127.0.0.1:5080/api/integrations/spotify/callback",
        "Integrations__OAuth__Storage": "Memory",
        "Playback__Provider": "Spotify",
    }
    with dashboard_backend(spotify_env, test_data, "spotify-connection", "http://127.0.0.1:5080",
                           production_assets=production_assets) as url, launch_browser() as browser:
        with browser.new_context(viewport=VIEWPORT, has_touch=True) as context:
            verify_spotify_connection(context.new_page(), url)
    print("PASS: Spotify playback, device failures and loopback connection controls", flush=True)


def main():
    env = {**os.environ, "NO_COLOR": "1", "FORCE_COLOR": "0"}
    with tempfile.TemporaryDirectory(prefix="smart-desk-e2e-") as directory:
        test_data = Path(directory)
        env["Preferences__DataDirectory"] = str(test_data / "preferences")
        verify_spotify_browser_authorization(env, test_data)
        with ExitStack() as browser_session:
            # Keep the frontend origin and browser page alive when the backend restarts.
            with dashboard_backend(env, test_data, "development", "http://127.0.0.1:0") as backend_url:
                url = browser_session.enter_context(dashboard_frontend(env, test_data, "development", backend_url))
                browser = browser_session.enter_context(launch_browser())
                context = browser_session.enter_context(browser.new_context(viewport=VIEWPORT, has_touch=True))
                page = context.new_page()
                verify_controls(page, url)
                print("PASS: Touch, contextual simulated controls, and hardware recovery", flush=True)
                verify_development(page, url)
                print("PASS: Focus completion and independent RGB output", flush=True)
                verify_transport_recovery(page, url)
                print("PASS: REST touch and live snapshot recovery during a transport interruption", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as home_context:
                    verify_home(home_context.new_page(), url)
                    print("PASS: Independent Home summaries, palette layout and accessible shortcuts", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as appearance_context:
                    verify_appearance(appearance_context.new_page(), url)
                    print("PASS: Appearance preview, invalid and failed saves, Apply, Cancel, and accessible controls",
                          flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as calendar_context:
                    verify_calendar(calendar_context.new_page(), url)
                    print("PASS: Calendar views, Home summary, stale recovery and simulated scrolling", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as weather_context:
                    verify_weather(weather_context.new_page(), url)
                    print("PASS: Synthetic weather forecasts, Home summary and simulated section selection", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as priority_context:
                    verify_priorities(priority_context.new_page(), url)
                    print("PASS: Priority loading, recovery, layout, and accessible Productivity tabs", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as summary_context:
                    verify_focus_summaries(summary_context.new_page(), url)
                    print("PASS: Priority and Calendar summaries and Focus controls at 1024 × 600", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as fitness_context:
                    verify_fitness(fitness_context.new_page(), url)
                    print("PASS: Synthetic fitness trends, Home summary, and accessible navigation", flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as investments_context:
                    verify_investments(investments_context.new_page(), url)
                    print("PASS: Synthetic investment watchlist, charts, Home summary, and instrument detail", flush=True)
                touch_page(page, "Productivity")
                create_tasks(page)
                print("PASS: Task and priority management, completion, and control layout", flush=True)
                pause_focus_session_before_restart(page)

            expect_live_interruption(page)
            expect_active(page, "Productivity")
            with dashboard_backend(env, test_data, "restart", backend_url):
                verify_live_restart(page)
                print("PASS: Live navigation, playback, hardware history, LEDs, timer reset, and tasks after backend restart",
                      flush=True)
                with browser.new_context(viewport=VIEWPORT, has_touch=True) as fresh_context:
                    verify_persisted_tasks(fresh_context.new_page(), url)
                    print("PASS: Task and priority state and Home summary after backend restart", flush=True)
                    verify_appearance_after_restart(fresh_context.new_page(), url)
                    print("PASS: Applied automatic appearance after backend restart", flush=True)

        production_assets = test_data / "production-dist"
        production_env = {
            **env,
            "NODE_ENV": "production",
            "Integrations__Spotify__Provider": "Disabled",
            "Integrations__OAuth__Storage": "Memory",
            "Playback__Provider": "Mock",
            "Preferences__DataDirectory": str(test_data / "production-preferences"),
        }
        subprocess.run(["npm", "run", "build", "--", "--outDir", str(production_assets)],
                       cwd=FRONTEND, env=production_env, check=True)
        verify_spotify_dashboard_connection(production_env, test_data, production_assets)
        with dashboard_backend(production_env, test_data, "production", "http://127.0.0.1:0",
                               production_assets=production_assets) as url, \
                launch_browser() as browser:
            with browser.new_context(viewport=VIEWPORT) as context:
                verify_production(context.new_page(), url)
                print("PASS: ASP.NET Core serves the production dashboard, REST and SignalR without a simulator",
                      flush=True)

    print("PASS: Simulated dashboard browser suite at 1024 × 600", flush=True)


def terminate(signum, _frame):
    raise SystemExit(128 + signum)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, terminate)
    main()
