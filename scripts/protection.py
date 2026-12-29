"""Shared candidate and checkpoint path policy."""

from pathlib import PurePosixPath


PROTECTED_FILES = {
    "AGENTS.md", "docs/PROJECT_SPEC.md", "docs/AUTONOMOUS_HARNESS.md",
    "docs/INTEGRATION_SETUP.md", "requirements.txt",
}
PROTECTED_PREFIXES = (
    ".agent/prompts/", "docs/decisions/", "docs/design/", "tests/harness/",
)
APPLICATION_SCRIPTS = ("scripts/app/", "scripts/deployment/")
ALLOWED_FILES = {
    "README.md", ".gitignore", ".agent/feature_list.json", ".agent/progress.md",
}
ALLOWED_PREFIXES = ("backend/", "frontend/", "tests/", "docs/", *APPLICATION_SCRIPTS)


def path_reason(name):
    parts = PurePosixPath(name).parts
    if not parts or name.startswith("/") or any(part.lower() in {".", "..", ".git"} for part in parts):
        return "unsafe or Git metadata path"
    if any(part.lower() in {".gitattributes", ".gitmodules"} for part in parts):
        return "Git attributes or submodule configuration"
    if parts[-1].lower() == "agents.md":
        return "governance instructions"
    if parts[-1].lower() == ".gitignore" and name != ".gitignore":
        return "nested ignore policy"
    if name in PROTECTED_FILES or name.startswith(PROTECTED_PREFIXES):
        return "governance or harness policy"
    if name.startswith("scripts/") and not name.startswith(APPLICATION_SCRIPTS):
        return "harness-owned script or unsupported script location"
    if parts[-1].lower().startswith(".env") and parts[-1].lower() != ".env.example":
        return "potential credential file"
    if PurePosixPath(name).suffix.lower() in {".pem", ".key", ".pfx", ".p12"}:
        return "potential credential file"
    if name not in ALLOWED_FILES and not name.startswith(ALLOWED_PREFIXES):
        return "outside application candidate paths"
    return None


def is_allowed_path(name):
    return path_reason(name) is None


def inspect_even_if_ignored(name):
    parts = PurePosixPath(name).parts
    generated = {
        ".venv", "__pycache__", "node_modules", "bin", "obj", "dist", "coverage",
        "testresults", "playwright-report", "test-results", ".pytest_cache",
    }
    if any(part.lower() in generated for part in parts) or name.endswith((".pyc", ".pyo")):
        return False
    return name == ".agent/blocker.json" or path_reason(name) in {
        "unsafe or Git metadata path", "Git attributes or submodule configuration",
        "governance instructions", "nested ignore policy", "governance or harness policy",
        "harness-owned script or unsupported script location", "potential credential file",
    }


def prompt_policy():
    return (
        "\n\n## Candidate file policy\n"
        "Application code, application tests, README, implementation docs, application dependency "
        "manifests, and scripts under scripts/app/ or scripts/deployment/ may be changed. "
        "Only append to .agent/progress.md and update the assigned feature status. "
        "Root .gitignore additions must not hide candidate files or weaken inspection. "
        "Do not modify AGENTS.md, the project spec, approved design documents, decision documents, agent prompts, "
        "harness code or tests, root requirements.txt, verification, approval or prerequisite logic, Git metadata, "
        ".gitattributes, .gitmodules, nested .gitignore files, feature definitions or gates. "
        "Do not create credential files. The host independently checks this policy."
    )
