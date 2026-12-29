"""Same-user macOS runner for fixture-only implementation and verification."""

import json
import os
import shutil
import sys
import tempfile
from pathlib import Path

import confinement
from isolation import controlled_env, run_process


SETUP = "Prepare the local Codex login and development toolchains in docs/AUTONOMOUS_HARNESS.md."
LIMITATION = ("Native runs share the owner account. Codex permission and macOS Seatbelt profiles confine "
              "coding commands and tests; the Codex CLI and harness tool server are not confined. "
              "Neither authenticates local owner decisions.")


class NativeRunner:
    mode = "native"
    image = None

    def __init__(self, root, owner_directory=None):
        self.root = root
        self.home = Path.home()
        self.owner_directory = Path(owner_directory or self.home / ".config/smart-desk-dashboard")
        self.shell_path = None

    def available(self):
        return sys.platform == "darwin" and bool(shutil.which("codex"))

    def confine(self, workspace, policy):
        """Provision the coding toolchain, prove both sandboxes and return the Codex arguments."""
        workspace, policy = Path(workspace).resolve(), Path(policy).resolve()
        toolchain = workspace.parent / "toolchain"
        with tempfile.TemporaryDirectory(prefix="native-home-", dir=workspace.parent) as temporary:
            env = self.environment(Path(temporary))
            (Path(temporary) / ".codex").mkdir()
            self.shell_path = confinement.provision_toolchain(toolchain, env["PATH"])
            rules = confinement.filesystem_rules(self.root, self.owner_directory, policy, toolchain, self.home)
            run = lambda command, env: run_process(command, workspace, 60, True, env)
            confinement.self_test(run, workspace, policy, confinement.coding_prefix(workspace, rules), env, self.home)
        self.confine_tests(workspace, policy, toolchain, self.shell_path)
        return ["-c", f'default_permissions="{confinement.PROFILE}"',
                *confinement.profile_args(rules), *confinement.mcp_args(policy)]

    def confine_tests(self, workspace, policy, toolchain, path):
        """Write the test profile for this checkout and prove it before any candidate code runs."""
        template = self.environment(Path("{scratch}"))
        template["PATH"] = path
        config = confinement.write_testing(
            workspace, policy, toolchain, template, self.root, self.owner_directory,
            confinement.chromium_path(self.root), self.home)
        with tempfile.TemporaryDirectory(prefix="sdt-", dir="/private/tmp") as scratch:
            prefix, env = confinement.scratch_command(config, scratch)
            confinement.self_test(
                lambda command, env: run_process(command, workspace, 60, True, env),
                workspace, policy, prefix, env, self.home,
                ("com.apple.SecurityServer", "com.apple.pasteboard.1"))
        return config

    def verify(self, workspace, policy, checks, timeout, capture, observer):
        """Independent verification of a fresh checkout, confined like the coding session's tests."""
        workspace, policy = Path(workspace).resolve(), Path(policy).resolve()
        with tempfile.TemporaryDirectory(prefix="native-home-", dir=workspace.parent) as temporary:
            env = self.environment(Path(temporary))
            # Trusted step: copy the owner's provisioned dependencies. No candidate code runs.
            code, output = run_process([*checks, str(self.root), "prepare"], workspace, 600, False, env)
        if code:
            return code, output
        with tempfile.TemporaryDirectory(prefix="native-verify-", dir=workspace.parent) as temporary:
            toolchain = Path(temporary).resolve() / "toolchain"
            path = confinement.provision_toolchain(toolchain, env["PATH"])
            config = self.confine_tests(workspace, policy, toolchain, path)
            with tempfile.TemporaryDirectory(prefix="sdt-", dir="/private/tmp") as scratch:
                prefix, env = confinement.scratch_command(config, scratch)
                command = [*prefix, config["python"], *checks[1:], str(workspace), "verify"]
                return run_process(command, workspace, timeout, capture, env,
                                   interrupt_first=True, observer=observer)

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
            **confinement.DOTNET_ENV,
        })
        return env

    def execute(self, workspace, policy, command, timeout, *, coding=False, capture=False, observer=None):
        if not self.available():
            raise RuntimeError(f"Native runner unavailable. {SETUP}")
        checks = [sys.executable, "-I", str(Path(policy) / "isolated_checks.py"), "--native", str(workspace)]
        if not coding and command[-1] == "verify":
            return self.verify(workspace, policy, checks, timeout, capture, observer)
        with tempfile.TemporaryDirectory(prefix="native-home-", dir=workspace.parent) as temporary:
            home = Path(temporary)
            (home / "NuGet.Config").write_text(
                '<configuration><packageSources><clear /></packageSources></configuration>\n'
            )
            agent = coding and command[0] == "codex"
            if agent:
                # Let the CLI use its existing login. Generated shells get a minimal
                # environment through CLI policy; the permission profile remains enforced.
                command = [*command[:-1],
                           "-c", 'shell_environment_policy.inherit="none"',
                           "-c", 'shell_environment_policy.set=' + self.shell_environment(home),
                           command[-1]]
            else:
                command = [*checks, str(self.root), command[-1]]
            return run_process(command, workspace, timeout, capture, self.environment(home, agent=agent),
                               interrupt_first=True, observer=observer)

    def shell_environment(self, home):
        env = self.environment(home)
        if self.shell_path:
            env["PATH"] = self.shell_path
        # Use TOML quoted strings, including for paths with spaces.
        return "{" + ", ".join(f"{name}={json.dumps(value, ensure_ascii=False)}"
                               for name, value in env.items()) + "}"
