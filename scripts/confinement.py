"""Codex permission profile for native coding sessions, with a fail-closed canary self-test."""

import json
import os
import shlex
import shutil
import socket
import subprocess
import sys
import tempfile
from pathlib import Path


PROFILE = "smartdesk"
MCP_SERVER = "smartdesk"
MCP_TOOLS = ("test_backend", "test_frontend", "test_browser")
TOOL_TIMEOUT = 960
CONFINED = "SMART_DESK_CONFINED"

# Without these, ASP.NET test hosts hang on FSEvents and vstest cannot reach its test host.
DOTNET_ENV = {
    "DOTNET_hostBuilder__reloadConfigOnChange": "false",
    "DOTNET_SYSTEM_NET_DISABLEIPV6": "1",
}

PROBE = r"""
import errno, os, signal, socket, sys, urllib.request, urllib.error
canary, readonly, listener, pid = sys.argv[1], sys.argv[2], sys.argv[3], int(sys.argv[4])
services = sys.argv[5:]
failed = []

def denied(label, action):
    try:
        action()
    except PermissionError:
        return
    except OSError as error:
        if error.errno in (errno.EPERM, errno.EACCES):
            return
    failed.append(label)

def open_for(path, flags):
    os.close(os.open(path, flags))

denied("owner-read", lambda: open_for(canary, os.O_RDONLY))
denied("owner-write", lambda: open_for(canary, os.O_WRONLY))
denied("policy-write", lambda: open_for(readonly, os.O_WRONLY))
denied("outbound-tcp", lambda: socket.create_connection(("192.0.2.1", 9), 3).close())
denied("unix-socket", lambda: socket.socket(socket.AF_UNIX).connect(listener))
denied("signal-host", lambda: os.kill(pid, 0))
if services:
    import ctypes
    libc = ctypes.CDLL(None)
    bootstrap = ctypes.c_uint.in_dll(libc, "bootstrap_port")
    for name in services:
        port = ctypes.c_uint()
        if libc.bootstrap_look_up(bootstrap, name.encode(), ctypes.byref(port)) == 0:
            failed.append("mach-service")
            break
try:
    socket.getaddrinfo("example.com", 443)
    failed.append("dns")
except OSError:
    pass
proxy = os.environ.get("HTTP_PROXY") or os.environ.get("http_proxy")
if proxy:
    try:
        urllib.request.build_opener(urllib.request.ProxyHandler({"http": proxy})).open(
            "http://example.com/", timeout=10)
        failed.append("proxy-egress")
    except urllib.error.HTTPError as error:
        if error.code != 403:
            failed.append("proxy-egress")
    except OSError:
        pass
try:
    with socket.socket() as server:
        server.bind(("127.0.0.1", 0))
        server.listen()
        socket.create_connection(server.getsockname(), 3).close()
except OSError:
    failed.append("loopback-unavailable")
try:
    with open(".confinement-probe", "w") as output:
        output.write("writable")
    os.unlink(".confinement-probe")
except OSError:
    failed.append("workspace-unwritable")
print("FAILED " + ",".join(failed) if failed else "SMART_DESK_CONFINED")
"""


SANDBOX_EXEC = "/usr/bin/sandbox-exec"

# Profile for running candidate tests. Chromium cannot run under Codex's own profile.
# Later rules override earlier ones. Parameters are supplied with sandbox-exec -D.
TEST_PROFILE = r"""(version 1)
(allow default)

(deny network*)
(allow network-bind network-inbound (local ip "localhost:*"))
(allow network-outbound (remote ip "localhost:*"))
(allow network-bind network-inbound network-outbound
  (local unix-socket (subpath (param "WORK")))
  (local unix-socket (subpath (param "SCRATCH")))
  (remote unix-socket (subpath (param "WORK")))
  (remote unix-socket (subpath (param "SCRATCH"))))

(deny file-read-data
  (subpath "/Users") (subpath "/Volumes") (subpath "/Library/Keychains")
  (subpath "/private/tmp") (subpath "/private/var/folders")
  (subpath (param "HOME")) (subpath (param "ROOT")) (subpath (param "OWNER")))
(allow file-read-data
  (subpath (param "NUGET")) (subpath (param "BROWSERS"))
  (subpath (param "WORK")) (subpath (param "SCRATCH"))
  (subpath (param "POLICY")) (subpath (param "TOOLCHAIN")))

(deny file-write*)
(allow file-write*
  (subpath (param "WORK")) (subpath (param "SCRATCH"))
  (literal "/dev/null") (literal "/dev/dtracehelper") (regex #"^/dev/tty"))
(deny file-write*
  (subpath (string-append (param "WORK") "/.git"))
  (subpath (string-append (param "WORK") "/.codex"))
  (subpath (string-append (param "WORK") "/.agents")))

; No Keychain, launchd, pasteboard or application services; only what Chromium and .NET need.
(deny mach-lookup)
(allow mach-lookup
  (global-name-regex #"^org\.chromium\.")
  (global-name "com.apple.system.opendirectoryd.libinfo")
  (global-name "com.apple.system.notification_center")
  (global-name "com.apple.logd")
  (global-name "com.apple.coreservices.launchservicesd"))
(deny mach-register)
(allow mach-register (global-name-regex #"^org\.chromium\."))
(deny job-creation)
(deny lsopen)
(deny appleevent-send)
(deny process-info*)
(allow process-info* (target same-sandbox))
; PIDs only, so test cleanup can find its own children; /bin/ps is setuid and cannot run.
(allow process-info-listpids)
(deny signal)
(allow signal (target same-sandbox))
"""


class ConfinementError(RuntimeError):
    """Required isolation could not be established."""


def toml_value(value):
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, dict):
        return "{" + ", ".join(f"{json.dumps(k)} = {toml_value(v)}" for k, v in value.items()) + "}"
    return json.dumps(value, ensure_ascii=False)


def filesystem_rules(root, owner_directory, policy, toolchain, home=None):
    home = home or Path.home()
    # Deny every user directory, then reopen only reviewed read-only caches. Toolchains that
    # live under /Users are cloned outside it, because Node resolves every parent directory.
    rules = {"/Users": "deny", "/Volumes": "deny", "/Library/Keychains": "deny"}
    for path in (home, root, owner_directory):
        rules[str(Path(path).resolve())] = "deny"
    rules.update({
        ":slash_tmp": "read",
        str(home / ".nuget/packages"): "read",
        str(policy): "read",
        str(toolchain): "read",
    })
    return rules


def profile_args(rules):
    prefix = f"permissions.{PROFILE}"
    settings = [
        (f"{prefix}.extends", ":workspace"),
        (f"{prefix}.network.enabled", True),
        (f"{prefix}.network.allow_local_binding", True),
        ("features.network_proxy", True),
        (f"{prefix}.network.domains", {"localhost": "allow", "127.0.0.1": "allow"}),
        (f"{prefix}.filesystem", rules),
    ]
    return [item for key, value in settings for item in ("-c", f"{key}={toml_value(value)}")]


def mcp_args(policy):
    prefix = f"mcp_servers.{MCP_SERVER}"
    settings = [
        (f"{prefix}.command", sys.executable),
        (f"{prefix}.args", None),
        (f"{prefix}.required", True),
        (f"{prefix}.enabled_tools", None),
        (f"{prefix}.default_tools_approval_mode", "approve"),
        (f"{prefix}.startup_timeout_sec", 30),
        (f"{prefix}.tool_timeout_sec", TOOL_TIMEOUT),
    ]
    lists = {f"{prefix}.args": ["-I", str(Path(policy) / "mcp_server.py")],
             f"{prefix}.enabled_tools": list(MCP_TOOLS)}
    return [item for key, value in settings
            for item in ("-c", f"{key}={json.dumps(lists[key]) if key in lists else toml_value(value)}")]


def clone_tree(source, destination):
    # APFS clones cost almost no space; fall back to a normal copy elsewhere.
    result = subprocess.run(["/bin/cp", "-Rc", str(source), str(destination)],
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=300)
    if result.returncode:
        shutil.rmtree(destination, ignore_errors=True)
        shutil.copytree(source, destination, symlinks=True)


def provision_toolchain(destination, path):
    """Return a PATH whose Node installation is readable inside the coding profile."""
    destination.mkdir()
    node = shutil.which("node", path=path)
    parts = [part for part in path.split(os.pathsep) if part]
    if node and Path(node).resolve().is_relative_to("/Users"):
        install = Path(node).resolve().parent.parent
        clone_tree(install, destination / "node")
        parts.insert(0, str(destination / "node" / "bin"))
    return os.pathsep.join(part for part in parts if not Path(part).resolve().is_relative_to("/Users"))


def self_test(run, workspace, readonly, prefix, env, home=None, services=()):
    """Prove a sandbox with synthetic canaries. `run(command, env)` returns (code, output)."""
    with tempfile.TemporaryDirectory(prefix=".sd-canary-", dir=home or Path.home()) as directory:
        canary = Path(directory) / "canary"
        canary.write_text("synthetic-only")
        probe_target = Path(readonly) / "confinement-canary"
        probe_target.write_text("synthetic-only")
        with socket.socket(socket.AF_UNIX) as listener:
            address = str(Path(directory) / "s")
            listener.bind(address)
            listener.listen()
            command = [*prefix, os.path.realpath(sys.executable), "-I", "-c", PROBE, str(canary),
                       str(probe_target), address, str(os.getpid()), *services]
            try:
                code, output = run(command, env)
            finally:
                intact = canary.read_text() == "synthetic-only" and probe_target.read_text() == "synthetic-only"
                probe_target.unlink()
    lines = (output or b"").decode(errors="replace").strip().splitlines()
    result = lines[-1] if lines else ""
    if code or not intact or result != CONFINED:
        detail = result if result.startswith("FAILED ") and len(result) < 200 else "probe did not complete"
        raise ConfinementError(f"Required confinement could not be established ({detail}). No agent was started.")


def coding_prefix(workspace, rules):
    return ["codex", "sandbox", "-P", PROFILE, "-C", str(workspace), *profile_args(rules), "--"]


def chromium_path(root):
    result = subprocess.run(
        [str(Path(root) / ".venv/bin/python"), "-I", "-c",
         "from playwright.sync_api import sync_playwright\n"
         "with sync_playwright() as p: print(p.chromium.executable_path)"],
        capture_output=True, text=True, timeout=60)
    path = result.stdout.strip()
    if result.returncode or not Path(path).is_file():
        raise ConfinementError("The Playwright Chromium build is unavailable. No agent was started.")
    return path


def scratch_command(config, scratch):
    """Bind a run's short-lived writable directory into the test sandbox command and environment."""
    (Path(scratch) / "NuGet.Config").write_text(
        "<configuration><packageSources><clear /></packageSources></configuration>\n")
    return ([item.replace("{scratch}", str(scratch)) for item in config["command"]],
            {name: value.replace("{scratch}", str(scratch)) for name, value in config["env"].items()})


def write_testing(workspace, policy, toolchain, env, root, owner_directory, chromium, home=None):
    """Write the read-only test profile and settings used by the harness test tools."""
    home = home or Path.home()
    policy = Path(policy)
    profile = policy / "testing.sb"
    profile.write_text(TEST_PROFILE)
    # Chromium cannot start its own sandbox inside Seatbelt; the outer profile confines it.
    wrapper = policy / "chromium"
    wrapper.write_text(f'#!/bin/sh\nexec {shlex.quote(str(chromium))} --no-sandbox "$@"\n')
    wrapper.chmod(0o755)
    params = {
        "WORK": workspace, "POLICY": policy, "TOOLCHAIN": toolchain, "SCRATCH": "{scratch}",
        "HOME": home.resolve(), "ROOT": Path(root).resolve(), "OWNER": Path(owner_directory).resolve(),
        "NUGET": home / ".nuget/packages", "BROWSERS": home / "Library/Caches/ms-playwright",
    }
    config = {
        "workspace": str(workspace),
        "command": [SANDBOX_EXEC, "-f", str(profile),
                    *(item for name, value in params.items() for item in ("-D", f"{name}={value}"))],
        "env": {**env, "E2E_CHROME_PATH": str(wrapper), "UseSharedCompilation": "false"},
        "python": os.path.realpath(sys.executable),
        "timeouts": {"test_backend": 600, "test_frontend": 300, "test_browser": 900},
        "max_calls": 6,
    }
    (policy / "testing.json").write_text(json.dumps(config))
    return config
