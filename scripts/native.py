"""Same-user macOS runner for fixture-only implementation and verification."""

import json
import os
import shutil
import sys
import tempfile
from pathlib import Path

from isolation import controlled_env, run_process


SETUP = "Prepare the local Codex login and development toolchains in docs/AUTONOMOUS_HARNESS.md."
LIMITATION = ("Native runs share the owner account. Environment filtering and the Codex shell "
              "sandbox do not isolate same-user files or authenticate local owner decisions. "
              "Native verification can use host networking for loopback tests.")


class NativeRunner:
    mode = "native"
    image = None

    def __init__(self, root):
        self.root = root
        self.home = Path.home()

    def available(self):
        return sys.platform == "darwin" and bool(shutil.which("codex"))

    def environment(self, home, *, agent=False):
        env = controlled_env()
        env["PATH"] = os.pathsep.join(part for part in os.get_exec_path(env) if os.path.isabs(part))
        env.update({
            "HOME": str(home),
            "CFFIXED_USER_HOME": str(home),
            "XDG_CONFIG_HOME": str(home / ".config"),
            "TMPDIR": str(home),
            "CI": "true",
            "SMART_DESK_HARNESS_CHILD": "1",
            "CODEX_HOME": str(self.home / ".codex" if agent else home / ".codex"),
            "DOTNET_CLI_HOME": str(home),
            "DOTNET_NOLOGO": "1",
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER": "1",
            "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true",
            "MSBUILDDISABLENODEREUSE": "1",
            "NUGET_PACKAGES": str(home / "nuget"),
            "RestoreFallbackFolders": str(self.home / ".nuget/packages"),
            "RestoreConfigFile": str(home / "NuGet.Config"),
            "NuGetAudit": "false",
            "npm_config_userconfig": str(home / "user.npmrc"),
            "npm_config_globalconfig": str(home / "global.npmrc"),
            "npm_config_offline": "true",
            "PLAYWRIGHT_BROWSERS_PATH": str(self.home / "Library/Caches/ms-playwright"),
        })
        return env

    def execute(self, workspace, policy, command, timeout, *, coding=False, capture=False, observer=None):
        if not self.available():
            raise RuntimeError(f"Native runner unavailable. {SETUP}")
        with tempfile.TemporaryDirectory(prefix="native-home-", dir=workspace.parent) as temporary:
            home = Path(temporary)
            (home / "NuGet.Config").write_text(
                '<configuration><packageSources><clear /></packageSources></configuration>\n'
            )
            agent = coding and command[0] == "codex"
            if agent:
                # Let the CLI use its existing login. Generated shells get a minimal
                # environment through CLI policy; workspace-write remains enabled.
                command = [*command[:-1],
                           "-c", 'shell_environment_policy.inherit="none"',
                           "-c", 'shell_environment_policy.set=' + self.shell_environment(home),
                           command[-1]]
            else:
                command = [sys.executable, "-I", str(policy / "isolated_checks.py"),
                           "--native", str(workspace), str(self.root), command[-1]]
            return run_process(command, workspace, timeout, capture, self.environment(home, agent=agent),
                               interrupt_first=True, observer=observer)

    def shell_environment(self, home):
        env = self.environment(home)
        # Use TOML quoted strings, including for paths with spaces.
        return "{" + ", ".join(f"{name}={json.dumps(value, ensure_ascii=False)}"
                               for name, value in env.items()) + "}"
