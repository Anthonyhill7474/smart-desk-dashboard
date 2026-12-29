"""Trusted local/image preflight, regression dispatch and release checks."""

import json
import os
import re
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path

# Python isolated mode excludes the script directory. Import only the adjacent
# verification policy from the read-only mount.
sys.path.insert(0, str(Path(__file__).resolve().parent))
import verification


ROOT = Path("/work")
# The verification checks each test tool runs, expressed as the features that enable them.
SUITES = {
    "test_backend": ("F001", "F002", "F003"),
    "test_frontend": ("F004", "F005"),
    "test_browser": ("F032",),
}


def version_starts(command, prefix):
    try:
        return subprocess.check_output(command, stderr=subprocess.DEVNULL, timeout=15).decode().startswith(prefix)
    except (OSError, subprocess.SubprocessError):
        return False


def prime_dependencies():
    modules = ROOT / "frontend" / "node_modules"
    if (ROOT / "frontend/package-lock.json").is_file() and not modules.exists():
        shutil.copytree("/opt/frontend/node_modules", modules, symlinks=True)
    venv = ROOT / ".venv"
    if not venv.is_symlink():
        venv.symlink_to("/opt/venv")


def preflight(local=None):
    missing = {}

    def note(check, detail=""):
        missing.setdefault(check, [])
        if detail and detail not in missing[check]:
            missing[check].append(detail)
    if (not version_starts(["dotnet", "--version"], "10.")
            or not version_starts(["node", "--version"], "v24.")
            or not all(shutil.which(tool) for tool in ("git", "npm", "curl", "python3"))):
        note("toolchains", ".NET 10, Node 24, npm, git, curl, Python 3")
    if local:
        try:
            with socket.socket() as listener:
                listener.bind(("127.0.0.1", 0))
                listener.listen()
        except OSError:
            note("toolchains", "Loopback sockets unavailable for independent verification")
    lock_path = ROOT / "frontend/package-lock.json"
    lock = json.loads(lock_path.read_text()) if lock_path.is_file() else {"packages": {"": {}}}
    manifest = ROOT / "frontend/package.json"
    package = json.loads(manifest.read_text()) if manifest.is_file() else {}
    for key in ("dependencies", "devDependencies"):
        if package.get(key, {}) != lock["packages"][""].get(key, {}):
            note("frontend.locked", "package.json and lockfile disagree")
            break
    for path, entry in lock["packages"].items():
        if not path or entry.get("optional"):
            continue
        if not re.fullmatch(r"(?:node_modules/(?:@[a-zA-Z0-9_.-]+/)?[a-zA-Z0-9_.-]+/)*"
                            r"node_modules/(?:@[a-zA-Z0-9_.-]+/)?[a-zA-Z0-9_.-]+", path):
            note("frontend.locked", "Unsupported lockfile package path")
            continue
        manifest = (local / "frontend" if local else Path("/opt/frontend")) / path / "package.json"
        if not manifest.is_file() or json.loads(manifest.read_text()).get("version") != entry.get("version"):
            version = entry.get("version", "")
            if re.fullmatch(r"[0-9][A-Za-z0-9.+-]{0,60}", version):
                note("frontend.locked", f"{path.rsplit('node_modules/', 1)[-1]}@{version}")
            else:
                note("frontend.locked", "Unresolved locked package version")
    for project in verification.discover_dotnet_projects():
        for reference in ET.parse(project).getroot().findall(".//PackageReference"):
            name, version = reference.get("Include"), reference.get("Version")
            if (not name or not version or not re.fullmatch(r"[A-Za-z0-9_.-]+", name)
                    or not re.fullmatch(r"[0-9][A-Za-z0-9.+-]{0,60}", version)):
                note("dotnet.manifests", f"{project.name}: unresolved PackageReference")
            elif not ((Path(os.environ["RestoreFallbackFolders"]) if local else Path("/opt/nuget")) / name.lower() / version.lower()).is_dir():
                note("dotnet.manifests", f"{name}@{version} ({project.name})")
    python = local / ".venv/bin/python" if local else Path("/opt/venv/bin/python")
    if not python.is_file() or not browser_available(python):
        note("browser.playwright", "Playwright 1.48.0 and its sandboxed Chromium")
    print(json.dumps(missing, sort_keys=True))


def browser_available(python):
    try:
        return subprocess.run(
            [str(python), "-I", "-c",
             "from importlib.metadata import version; "
             "assert version('playwright') == '1.48.0'; "
             "from playwright.sync_api import sync_playwright; "
             "p=sync_playwright().start(); p.chromium.launch(chromium_sandbox=True).close(); p.stop()"],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=35,
        ).returncode == 0
    except subprocess.TimeoutExpired:
        return False


def prime_native_dependencies(local):
    modules = local / "frontend/node_modules"
    if (ROOT / "frontend/package-lock.json").is_file() and modules.is_dir():
        shutil.copytree(modules, ROOT / "frontend/node_modules", symlinks=True)
    venv = local / ".venv"
    if (venv / "bin/python").is_file():
        # A copy, not a link: the coding profile cannot read the owner's checkout.
        target = ROOT / ".venv"
        if target.exists() or target.is_symlink() or subprocess.run(
                ["/bin/cp", "-Rc", str(venv.resolve()), str(target)]).returncode:
            raise RuntimeError("Could not provision the Python environment.")


def verify_artifact(destination, self_contained):
    binary = destination / "SmartDeskDashboard.Api"
    with binary.open("rb") as stream:
        header = stream.read(20)
    if len(header) != 20 or header[:6] != b"\x7fELF\x02\x01" or struct.unpack("<H", header[18:])[0] != 183:
        raise RuntimeError("Expected a Linux ARM64 ELF application host.")
    if not (destination / "wwwroot" / "index.html").is_file():
        raise RuntimeError("Published frontend is absent.")
    runtimeconfig = json.loads((destination / "SmartDeskDashboard.Api.runtimeconfig.json").read_text())
    options = runtimeconfig["runtimeOptions"]
    if self_contained:
        if not options.get("includedFrameworks") or not (destination / "libcoreclr.so").is_file():
            raise RuntimeError("Self-contained runtime is missing from the artifact.")
    elif not (options.get("framework") or options.get("frameworks")):
        raise RuntimeError("Framework-dependent runtime metadata is absent.")
    for file in destination.rglob("*"):
        name = file.name.lower()
        if (file.is_symlink() or name.startswith(".env") or name.endswith((".key", ".pem", ".pfx", ".p12", ".cs"))
                or name in {"config.json", "owner-config.example.json", "appsettings.development.json", "launchsettings.json"}):
            raise RuntimeError("Unexpected file in the publish artifact.")


def verify_production_host():
    import urllib.error
    import urllib.request

    port = verification.get_available_port()
    base = f"http://127.0.0.1:{port}"
    env = {**os.environ, "ASPNETCORE_ENVIRONMENT": "Production", "DOTNET_ENVIRONMENT": "Production"}
    with tempfile.TemporaryFile() as log:
        server = subprocess.Popen(
            ["dotnet", "run", "--project", str(verification.BACKEND_PROJECT), "--no-build",
             "--no-launch-profile", "--", "--urls", base], env=env, stdout=log,
            stderr=subprocess.STDOUT, start_new_session=True,
        )
        try:
            import time
            for _ in range(60):
                try:
                    if verification.get_http_response(base + "/api/health")[0] == 200:
                        break
                except (OSError, urllib.error.URLError):
                    pass
                if server.poll() is not None:
                    raise RuntimeError("Production host exited.")
                time.sleep(0.5)
            else:
                raise RuntimeError("Production health unavailable.")
            status, body = verification.get_http_response(base + "/")
            if status != 200 or b"<html" not in body.lower():
                raise RuntimeError("Production dashboard is absent.")
            if verification.get_http_response(base + "/dashboard/verification-route") != (200, body):
                raise RuntimeError("Production SPA fallback failed.")
            for route in ("/api/nonexistent", "/api/simulator/buttons", "/api/diagnostics/control-mappings"):
                if verification.get_http_response(base + route)[0] != 404:
                    raise RuntimeError("Production API boundary failed.")
            request = urllib.request.Request(base + "/api/dashboard/updates/negotiate?negotiateVersion=1", data=b"")
            with urllib.request.urlopen(request, timeout=5) as response:
                if not json.load(response).get("availableTransports"):
                    raise RuntimeError("Production SignalR negotiation failed.")
        finally:
            verification.stop_process(server)


def main():
    global ROOT
    local = None
    if sys.argv[1] == "--native":
        # MSBuild drops transitive framework references when macOS temporary
        # paths mix the /var symlink with /private/var.
        ROOT = Path(sys.argv[2]).resolve()
        local = Path(sys.argv[3])
    mode = sys.argv[-1]
    if mode == "self-check":
        print("Trusted verification policy loaded.")
        return
    verification.ROOT = ROOT
    verification.BACKEND_PROJECT = ROOT / "backend/SmartDeskDashboard.Api.csproj"
    verification.FRONTEND = ROOT / "frontend"
    if mode == "preflight":
        preflight(local)
        return
    if mode in SUITES:
        # Harness test tool: the checkout is already provisioned; run fixed suites only.
        verification.verify_feature([{"id": feature, "status": "complete"} for feature in SUITES[mode]])
        return
    if local and local.resolve() == ROOT:
        # Confined verification: a trusted prepare step already provisioned the checkout.
        pass
    elif local:
        prime_native_dependencies(local)
    else:
        prime_dependencies()
    if mode == "prepare":
        return
    if mode != "verify":
        raise RuntimeError("Unknown verification operation.")
    spec = json.loads((Path(__file__).resolve().with_name("assignment.json")).read_text())
    checks = spec["checks"]
    if local and "linux-arm64" in checks:
        raise RuntimeError("Linux ARM64 checks require the isolated runner.")
    verification.verify_feature(spec["features"])
    if "production" in checks:
        with verification.stage("production-host"):
            verify_production_host()
    if "linux-arm64" in checks:
        with verification.stage("linux-arm64-publish"), tempfile.TemporaryDirectory() as path:
            output = Path(path)
            verification.run_check([
                "dotnet", "publish", str(verification.BACKEND_PROJECT), "-c", "Release",
                "-r", "linux-arm64", "--self-contained", str(spec["self_contained"]).lower(),
                "-o", str(output),
            ])
            verify_artifact(output, spec["self_contained"])
    if "release-layout" in checks:
        # Release/rollback and draft layout tests run in the mandatory suites.
        # Automated artifact checks above also run for F072–F075.
        if "linux-arm64" not in checks:
            raise RuntimeError("Release layout requires published artifact checks.")


if __name__ == "__main__":
    main()
