"""Trusted vocabulary and owner-side eligibility checks. No application code runs here."""

import hashlib
import json
import re
from datetime import datetime, timedelta, timezone
from pathlib import Path
from uuid import uuid4


CALLBACK = "http://127.0.0.1:5080/api/integrations/spotify/callback"
OWNER = Path.home() / ".config" / "smart-desk-dashboard"
STATUS = "python3 scripts/autonomous_agent.py --status"
APPROVALS = {
    "spotify.oauth.pkce": ("F042", f"Backend-managed Authorization Code with PKCE; {CALLBACK}; "
                          "user-read-playback-state and user-modify-playback-state; backend token "
                          "refresh; existing authorized playback devices; fake OAuth in automated "
                          "tests; no Client Secret and no lyrics authorization."),
    "spotify.token-storage": ("F042", "Approve macOS/Linux token protection and reauthorization design."),
    "calendar.oauth.readonly": ("F048", "Approve Google project, OAuth flow, callback, calendar list and event read-only scopes, and token protection."),
    "weather.provider": ("F053", "Approve named provider and plan, Melbourne coverage, authentication, cost, rate limits, attribution and permitted caching."),
    "sheets.schema": ("F060", "Approve private worksheet, columns, date formats and metrics; use synthetic equivalents in tests."),
    "sheets.oauth.readonly": ("F060", "Approve read-only Sheets authorization design, selected resource and protected token storage."),
    "markets.provider": ("F064", "Approve named plan and source, ETF/equity coverage, cost, currency, delay, caching, attribution and rate limits."),
    "holdings.opt-in": ("F066", "Opt into manual holdings and approve entry/import, privacy and valuation."),
    "dashboard.navigation": ("F067", "Approve persisted page ordering with unchanged global control meanings."),
    "dashboard.accessibility": ("F068", "Approve existing-layout accessibility and state conventions at 1024 by 600. Substantial redesign is outside scope."),
    "dashboard.controls": ("F069", "Approve contextual simulation mappings and RGB conventions with existing global mappings."),
    "linux.publish-mode": ("F071", "Approve Linux ARM64 publish mode and runtime dependency assumptions."),
    "linux.oauth-storage": ("F080", "Approve the protected, application-writable Linux OAuth credential store and deployment model."),
    "lyrics.opt-in": ("F074", "Opt into authorized synchronized lyrics research with approved cost and display/data rights. Playback approval does not cover lyrics."),
}
LIVE = {
    "F045": ("spotify", "Authorize an eligible Spotify account and use an existing device. Check authorization, refresh, metadata, actions, device unavailable and disconnect/reauthorization."),
    "F050": ("calendar", "Authorize the selected calendar. Check today, upcoming, all-day and recurring rendering, refresh and disconnect."),
    "F054": ("weather", "Authorize the approved provider and configured location. Check current, hourly, daily, attribution, timestamps and stale/offline recovery."),
    "F061": ("sheets", "Authorize the selected spreadsheet. Check worksheet mapping, computed summaries, refresh, invalid mapping and disconnect."),
    "F065": ("markets", "Authorize the approved provider and selected public symbols. Check currency, delay, timestamps, attribution, throttling and unavailable behavior."),
    "F079": ("oauth", "Review macOS Keychain access restrictions and separately verify Spotify authorization, restart recovery, rotation and disconnect without recording credentials."),
}
for feature_id, (service, scope) in LIVE.items():
    APPROVALS[f"{service}.live"] = (feature_id, scope)
    APPROVALS[f"{service}.access"] = (
        feature_id, "Attest that the owner has separately tested actual authorized service access in the reviewed application."
    )
APPROVALS["sheets.account"] = ("F061", "Attest authorized account access to the selected Sheets resource after owner review.")
APPROVALS["lyrics.rights"] = ("F074", "Confirm authorized access and synchronized display rights for the selected provider.")
PORTALS = {
    "spotify": "https://developer.spotify.com/dashboard",
    "calendar": "https://console.cloud.google.com/",
    "sheets": "https://console.cloud.google.com/",
}
MANUAL = {feature: f"{service}.live" for feature, (service, _) in LIVE.items()}
MANUAL["F075"] = "release.software"
MANUAL["F080"] = "oauth.linux-device"
MANUAL["F092"] = "design.visual"
CONFIG = {"spotify.local": "spotify client_id and exact redirect_uri", **{
    f"{service}.ready": f"non-secret owner readiness flag for configured {service}"
    for service in ("calendar", "weather", "sheets", "markets")
}}
VOCAB = {
    "approvals": APPROVALS, "config": CONFIG, "authorization": {f"{s}.access" for s, _ in LIVE.values()} | {"sheets.account"},
    "resources": {"sheets.schema", "lyrics.rights"}, "packages": {"frontend.locked", "dotnet.manifests", "browser.playwright", "toolchains"},
    "optIn": {"holdings.opt-in", "lyrics.opt-in"}, "verification": {"fixtures", "production", "linux-arm64", "release-layout"},
}
MILESTONES = {"foundations", "spotify", "calendar", "weather", "productivity", "fitness", "investments", "dashboard", "packaging", "release", "design"}
DECISIONS = {"framework-dependent", "self-contained"}
PUBLIC_DECISIONS = {
    "spotify.token-storage", "calendar.oauth.readonly", "weather.provider", "markets.provider",
    "sheets.schema", "sheets.oauth.readonly", "holdings.opt-in", "lyrics.rights", "linux.oauth-storage",
}
PLACEHOLDER = "REPLACE_WITH_SPOTIFY_CLIENT_ID"


def fingerprint(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True).encode()).hexdigest()


def validate_metadata(feature):
    if "milestone" in feature and (not isinstance(feature["milestone"], str)
                                   or feature["milestone"] not in MILESTONES):
        raise RuntimeError("Unknown milestone identifier.")
    meta = feature.get("gates", {})
    if not isinstance(meta, dict) or meta.keys() - (VOCAB.keys() | {"manual"}):
        raise RuntimeError("Invalid feature gates.")
    if feature["id"] in LIVE and meta.get("manual") != [MANUAL[feature["id"]]]:
        raise RuntimeError("Live features require their registered manual gate.")
    if feature["id"] == "F080" and meta.get("manual") != [MANUAL["F080"]]:
        raise RuntimeError("Linux OAuth storage requires its registered device verification gate.")
    if feature["id"] == "F092" and meta.get("manual") != [MANUAL["F092"]]:
        raise RuntimeError("Design acceptance requires its registered owner verification gate.")
    for key, values in meta.items():
        if not isinstance(values, list) or any(not isinstance(value, str) for value in values):
            raise RuntimeError("Gate identifiers must be arrays of strings.")
        allowed = {MANUAL.get(feature["id"])} if key == "manual" else VOCAB[key]
        if len(set(values)) != len(values) or any(value not in allowed for value in values):
            raise RuntimeError(f"Unknown or duplicate {key} gate for {feature['id']}.")
        if key in {"approvals", "authorization", "resources", "optIn"} and any(
            APPROVALS[value][0] != feature["id"] for value in values
        ):
            raise RuntimeError(f"Approval is out of scope for {feature['id']}.")


def read_json(path, default):
    try:
        with path.open() as source:
            return json.load(source)
    except FileNotFoundError:
        return default
    except (ValueError, OSError):
        raise RuntimeError(f"Invalid or unreadable owner file: {path.name}") from None


def config_state(path, identifier):
    try:
        data = read_json(path, {})
        if not isinstance(data, dict):
            return "invalid"
        service = identifier.split(".")[0]
        if service not in data:
            return "missing"
        config = data[service]
        if not isinstance(config, dict):
            return "invalid"
        if identifier == "spotify.local":
            client = config.get("client_id")
            if config.get("redirect_uri") not in {None, CALLBACK}:
                return "invalid"
            if client in (None, "", PLACEHOLDER) or "redirect_uri" not in config:
                return "missing"
            return "valid" if (isinstance(client, str) and re.fullmatch(r"[a-fA-F0-9]{32}", client)
                               and config.get("redirect_uri") == CALLBACK) else "invalid"
        ready = config.get("configured")
        if ready is True:
            return "valid"
        return "missing" if ready is None or ready is False else "invalid"
    except (RuntimeError, TypeError):
        return "invalid"


class OwnerState:
    def __init__(self, directory=OWNER):
        self.directory = directory

    def read(self, name):
        value = read_json(self.directory / f"{name}.json", {})
        if not isinstance(value, dict):
            raise RuntimeError(f"Invalid owner file: {name}.json")
        return value

    def write(self, name, data):
        import os
        import tempfile
        self.directory.mkdir(mode=0o700, parents=True, exist_ok=True)
        fd, path = tempfile.mkstemp(dir=self.directory)
        try:
            with os.fdopen(fd, "w") as output:
                json.dump(data, output, indent=2)
                output.write("\n")
            os.replace(path, self.directory / f"{name}.json")
        finally:
            Path(path).unlink(missing_ok=True)


def decision_digest(identifier):
    if identifier not in PUBLIC_DECISIONS:
        return None
    path = Path(__file__).resolve().parents[1] / "docs" / "decisions" / f"{identifier}.md"
    if path.is_symlink() or not path.is_file() or not path.read_bytes().strip():
        return None
    return hashlib.sha256(path.read_bytes()).hexdigest()


def approval_fingerprint(identifier, feature, decision):
    return fingerprint([identifier, APPROVALS[identifier], feature["acceptanceCriteria"],
                        feature.get("gates", {}), decision, decision_digest(identifier), CALLBACK if identifier.startswith("spotify.") else None])


def approval_state(records, identifier, feature):
    if identifier in PUBLIC_DECISIONS and not decision_digest(identifier):
        return "reviewed decision document missing"
    record = records.get(identifier)
    if record is None:
        return "missing"
    try:
        decision = record["decision"]
        if (record["identifier"] != identifier or record["feature"] != feature["id"]
                or record["scope"] != APPROVALS[identifier][1]
                or record["fingerprint"] != approval_fingerprint(identifier, feature, decision)
                or (identifier == "linux.publish-mode" and decision not in DECISIONS)
                or (identifier != "linux.publish-mode" and decision is not None)
                or not re.fullmatch("[0-9a-f]{32}", record["record_id"])
                or not isinstance(record["revoked"], bool)):
            return "invalid"
        now = datetime.now(timezone.utc)
        issued = datetime.fromisoformat(record["issued"])
        expires = record["expires"]
        if issued > now:
            return "invalid"
        if record["revoked"]:
            return "revoked"
        if expires and (expiry := datetime.fromisoformat(expires)) <= now:
            return "expired"
        if expires and expiry <= issued:
            return "invalid"
    except (KeyError, TypeError, ValueError, AttributeError):
        return "invalid"
    return "valid"


def grant_approval(identifier, feature, decision, days):
    if identifier == "linux.publish-mode" and decision not in DECISIONS:
        raise RuntimeError("Supply --decision framework-dependent or --decision self-contained.")
    if identifier != "linux.publish-mode" and decision is not None:
        raise RuntimeError("--decision is only supported for linux.publish-mode.")
    if identifier in PUBLIC_DECISIONS and not decision_digest(identifier):
        raise RuntimeError(f"Prepare docs/decisions/{identifier}.md with the reviewed non-sensitive decision.")
    now = datetime.now(timezone.utc)
    return {
        "record_id": uuid4().hex, "identifier": identifier, "feature": feature["id"],
        "scope": APPROVALS[identifier][1], "decision": decision, "revoked": False,
        "fingerprint": approval_fingerprint(identifier, feature, decision),
        "issued": now.isoformat(), "expires": (now + timedelta(days=days)).isoformat() if days else None,
    }


def issue(category, identifier, reason, action=None):
    return {"category": category, "id": identifier, "reason": reason, "action": action}


def owner_action(category, identifier, owner):
    service = identifier.split(".")[0]
    portal = f" Portal: {PORTALS[service]}." if service in PORTALS else ""
    if category == "configuration":
        return f"Set {CONFIG[identifier]} in {owner.directory / 'config.json'}. See docs/INTEGRATION_SETUP.md.{portal}"
    mode = " --decision framework-dependent" if identifier == "linux.publish-mode" else ""
    decision = (f" Commit the reviewed non-sensitive decision in docs/decisions/{identifier}.md."
                if identifier in PUBLIC_DECISIONS else "")
    return (f"{APPROVALS[identifier][1]}{portal}{decision} After completing that step, run "
            f"python3 scripts/autonomous_agent.py --approve {identifier}{mode}. "
            f"Records: {owner.directory / 'approvals.json'}.")


def gate_issues(feature, owner, package_states):
    gates = feature.get("gates", {})
    result = []
    for key, category in (("approvals", "approval"), ("authorization", "authorization"),
                          ("resources", "resource"), ("optIn", "optional")):
        if gates.get(key):
            records = owner.read("approvals")
            for identifier in gates[key]:
                state = approval_state(records, identifier, feature)
                if state != "valid":
                    result.append(issue(category, identifier, state, owner_action(category, identifier, owner)))
    for identifier in gates.get("config", []):
        state = config_state(owner.directory / "config.json", identifier)
        if state != "valid":
            result.append(issue("configuration", identifier, state, owner_action("configuration", identifier, owner)))
    for identifier in gates.get("packages", []):
        if identifier in package_states:
            result.append(issue("preflight", identifier, *package_states[identifier]))
    return result


def execution_issues(feature, mode):
    identifier = feature["id"]
    gates = feature.get("gates", {})
    result = []
    if identifier in LIVE and feature["status"] == "pending":
        result.append(issue("owner", identifier, "live-only acceptance",
                            f"Review the implementation and run --mode isolated --resume-verification {identifier} "
                            "for independent fixture regressions. Perform live checks separately."))
    if mode == "native" and (identifier in LIVE or gates.get("authorization") or gates.get("config")
                             or "lyrics.rights" in gates.get("resources", [])
                             or "linux-arm64" in gates.get("verification", [])):
        result.append(issue("execution", "isolated", "not eligible for native execution",
                            "Use the probed isolated runner for software checks and separate protected owner execution for live checks."))
    return result


def evaluate(features, selected, owner, package_states, blockers, context, accepted, mode="isolated"):
    completed = {f["id"] for f in features if f["status"] == "complete" and accepted(f)}
    rows = []
    for feature in features:
        identifier, status = feature["id"], feature["status"]
        if not selected(feature):
            continue
        issues = []
        if identifier in completed:
            rows.append({"feature": identifier, "status": "complete", "issues": [], "eligible": False})
            continue
        for dependency in feature["dependencies"]:
            if dependency not in completed:
                issues.append(issue("dependency", dependency, "incomplete"))
        issues.extend(execution_issues(feature, mode))
        issues.extend(gate_issues(feature, owner, package_states))
        if "linux-arm64" in feature.get("gates", {}).get("verification", []) and identifier != "F071":
            publishing = next((item for item in features if item["id"] == "F071"), None)
            state = approval_state(owner.read("approvals"), "linux.publish-mode", publishing) if publishing else "missing"
            if state != "valid":
                issues.append(issue("approval", "linux.publish-mode", state,
                                    owner_action("approval", "linux.publish-mode", owner)))
        if status in {"awaiting_manual_verification", "complete"}:
            live = identifier in LIVE
            mode_option = " --mode isolated" if live else ""
            command = (f"python3 scripts/autonomous_agent.py{mode_option} --confirm-manual {identifier}"
                       + (" --attest-live" if live else ""))
            issues.append(issue("live" if live else "manual", identifier, "evidence missing or stale",
                                f"Review the implementation and use {command} after performing the checks."))
        elif status == "ready":
            issues.append(issue("verification", identifier, "implementation ready",
                                f"Run python3 scripts/autonomous_agent.py --mode {mode} --resume-verification {identifier}."))
        elif status == "blocked":
            issues.append(issue("blocked", identifier, "persistent owner review required"))
        if blockers.get(identifier, {}).get("context") == context:
            blocker = blockers[identifier]["id"]
            issues.append(issue("reported", blocker, "unchanged agent-reported prerequisite", BLOCKERS[blocker]))
        rows.append({"feature": identifier, "status": status, "issues": issues,
                     "eligible": status == "pending" and not issues})
    return rows


BLOCKERS = {
    "dependency.unavailable": "Review declared dependencies and provision the selected toolchain. Resolve the reported prerequisite before clearing the blocker.",
    "decision.required": "Record the owner decision in the reviewed roadmap or approval registry before retrying.",
    "external.unavailable": "Review the integration guide and resolve the external prerequisite before retrying.",
    "isolation.unavailable": "Review the isolated run setup and verified runner capabilities before retrying.",
}
