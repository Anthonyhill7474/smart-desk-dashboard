"""Allowlisted Codex lifecycle telemetry.

Tool output and reasoning are never persisted. The only model text kept is a
short marked progress line or plan step that passes screening.
"""

import json
import os
import re
import hashlib
import time
from datetime import datetime
from pathlib import Path
from uuid import uuid4


EVENTS = {
    "thread.started": "session started",
    "turn.started": "turn started",
    "turn.completed": "turn completed",
    "turn.failed": "turn failed",
    "item.started": "activity started",
    "item.completed": "activity completed",
    "item.updated": "activity updated",
    "error": "agent error",
}
ITEMS = {
    "agent_message", "reasoning", "command_execution", "file_change",
    "mcp_tool_call", "web_search", "todo_list", "error",
}
SAFE_COMMANDS = {
    "git status --short", "git diff --check", "dotnet build",
    "dotnet test", "npm test", "npm run build", "npm run test:e2e",
}
SAFE_MESSAGES = {
    "Inspecting the repository.", "Running tests.", "Building the application.",
    "Checking the implementation.", "Reviewing the changes.",
}
SAFE_OUTPUT = re.compile(
    r"(?:Build succeeded\.|Build FAILED\.|\[PASS\] Verification succeeded\.|[0-9]+ (?:Warning|Error)\(s\)|"
    r"(?:Tests?|Test Suites?):\s*[0-9]+ (?:passed|failed)(?:, [0-9]+ (?:passed|failed))*\.?)"
)
STAGE_OUTPUT = re.compile(
    r"\[STAGE\] (backend-build|backend-tests|backend-startup|frontend-build|frontend-tests|"
    r"browser-tests|production-host|linux-arm64-publish) (passed|failed|timed out)"
)


SENSITIVE_CONTENT = re.compile(
    r"(?i)(?:-----BEGIN [A-Z ]*PRIVATE KEY-----|"
    r"\bBearer\s+[A-Za-z0-9._~+/\-=]{8,}|"
    r"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}|"
    r"sk-[A-Za-z0-9_-]{20,}|ya29\.[A-Za-z0-9_-]{20,}|xox[baprs]-[A-Za-z0-9-]{20,})\b|"
    r"[?&](?:code|access_token|refresh_token|client_secret|code_verifier)=[^&\s]+|"
    r"(?:access[_-]?token|refresh[_-]?token|client[_-]?secret|api[_-]?key|"
    r"password|code[_-]?verifier|authorization[_-]?code)"
    r"['\"]?\s*[:=]\s*(?:['\"][^'\"\r\n]{4,}['\"]|[A-Za-z0-9._~+/\-]{8,}))",
)

SENSITIVE_CONTENT = re.compile(
    r"(?i)(?:-----BEGIN [A-Z ]*PRIVATE KEY-----|"
    r"\bBearer\s+[A-Za-z0-9._~+/\-=]{8,}|"
    r"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}|"
    r"sk-[A-Za-z0-9_-]{20,}|ya29\.[A-Za-z0-9_-]{20,}|xox[baprs]-[A-Za-z0-9-]{20,})\b|"
    r"[?&](?:code|access_token|refresh_token|client_secret|code_verifier)=[^&\s]+|"
    r"(?:access[_-]?token|refresh[_-]?token|client[_-]?secret|api[_-]?key|"
    r"password|code[_-]?verifier|authorization[_-]?code)"
    r"['\"]?\s*[:=]\s*(?:['\"][^'\"\r\n]{4,}['\"]|[A-Za-z0-9._~+/\-]{8,}))",
)

PROGRESS_MARKER = "PROGRESS:"
TEST_TOOLS = ("test_backend", "test_frontend", "test_browser")
TOOL_OUTCOME = re.compile(r"test_[a-z]+: (PASSED|FAILED|TIMED OUT)")


def tool_text(item):
    result = item.get("result")
    content = result.get("content") if isinstance(result, dict) else None
    if isinstance(content, list) and content and isinstance(content[0], dict):
        text = content[0].get("text")
        if isinstance(text, str):
            return text[:100]
    return ""
PROGRESS_PROMPT = (
    "\n\nThe owner watches this session live. At meaningful milestones only (approach chosen, "
    "a significant decision, a part implemented, a test result, a blocker), send a message of one line "
    f"starting '{PROGRESS_MARKER} ' with a plain-English summary under 160 characters. Usually 3 to 8 "
    "per session, never one per tool call. State conclusions, not your reasoning. Do not include "
    "commands, code, tool output, URLs, absolute paths, data values or anything credential-like."
)
MAX_UPDATES = 40
# Free text is screened by rejection: anything resembling code, data, locations or credentials is dropped whole.
UNSAFE_UPDATE = re.compile(
    r"(?i)(?:[^ -~]|[{}<>=$\\|@]|://|~/|"
    r"/(?:users|home|private|var|etc|tmp|opt|volumes|root)/|"
    r"\b(?:password|passwd|passphrase|secret|cookie|bearer|credential|token|api[ _-]?key|verifier)s?"
    r"['\"]?\s*(?::|\bis\b)\s*\S|"
    r"\b(?:eyJ|AKIA|AIza|sk-|gh[pousr]_|github_pat_|ya29\.|xox[baprs]-)[A-Za-z0-9_.-]{8,}|"
    r"\b[0-9a-f]{16,}\b|"
    r"\b(?=[a-z0-9_+-]*[0-9])(?=[a-z0-9_+-]*[a-z])[a-z0-9_+-]{20,}|"
    r"[a-z0-9_+-]{48,})"
)
PUNCTUATION = str.maketrans({"\u2018": "'", "\u2019": "'", "\u201c": '"', "\u201d": '"',
                             "\u2013": "-", "\u2014": "-"})


def screened_update(text):
    text = text.translate(PUNCTUATION).strip()
    if not text or len(text) > 200 or UNSAFE_UPDATE.search(text) or SENSITIVE_CONTENT.search(text):
        return None
    return text


def display_text(text):
    return "".join(char if char.isprintable() and char not in "\x1b\r\n" else "?" for char in text)[:200]


def permitted_command(value):
    return value if isinstance(value, str) and value in SAFE_COMMANDS else None


class JsonTerminal:
    """Keep legacy harness summaries and structured events on one JSONL stream."""

    def __init__(self, stream):
        self.stream = stream
        self.pending = ""

    def write(self, text):
        self.pending += text
        while "\n" in self.pending:
            line, self.pending = self.pending.split("\n", 1)
            self.write_line(line)
        return len(text)

    def write_line(self, line):
        try:
            value = json.loads(line)
        except ValueError:
            value = None
        if not (isinstance(value, dict) and {"timestamp", "feature", "stage"} <= value.keys()):
            value = {"type": "harness", "message": display_text(line)}
        self.stream.write(json.dumps(value, ensure_ascii=True) + "\n")
        self.stream.flush()

    def flush(self):
        self.stream.flush()

    def finish(self):
        if self.pending:
            self.write_line(self.pending)
            self.pending = ""
        self.flush()


class SessionLog:
    def __init__(self, directory, feature, timeout, *, clock=time.monotonic, phase="coding", path=None,
                 output="readable", record=None, checkpoints=frozenset()):
        self.checkpoints = checkpoints
        self.failed_stage = self.last_checkpoint = None
        self.timed_out = False
        self.feature = feature
        self.timeout = timeout
        self.phase = phase
        self.clock = clock
        self.output = output
        self.record = record
        self.seen = set()
        self.started_items = {}
        self.changed_paths = set()
        self.item_events = 0
        self.updates = 0
        self.last_update = None
        self.started = self.last_heartbeat = clock()
        directory = Path(directory) / "session-logs"
        directory.mkdir(mode=0o700, parents=True, exist_ok=True)
        path = Path(path) if path else directory / (uuid4().hex + ".jsonl")
        if path.parent != directory:
            raise RuntimeError("Unsafe session log path.")
        flags = os.O_WRONLY | getattr(os, "O_NOFOLLOW", 0)
        flags |= os.O_APPEND if path.exists() else os.O_CREAT | os.O_EXCL
        fd = os.open(path, flags, 0o600)
        self.file = os.fdopen(fd, "w", encoding="utf-8")
        self.path = path
        self.emit("session log", log_path=str(path))
        self.emit("started")

    def emit(self, stage, *, console=True, **details):
        event = {"timestamp": datetime.now().astimezone().isoformat(timespec="seconds"),
                 "feature": self.feature, "stage": f"{self.phase}: {stage}",
                 "elapsed_seconds": int(self.clock() - self.started),
                 "timeout_seconds": self.timeout,
                 "remaining_seconds": max(0, self.timeout - int(self.clock() - self.started)), **details}
        line = json.dumps(event, sort_keys=True)
        self.file.write(line + "\n")
        self.file.flush()
        if self.output == "json":
            print(line, flush=True)
        elif self.output == "readable" and not console:
            return
        elif self.output != "quiet" or stage in {
            "session", "started", "finished", "failed", "failed or interrupted", "interrupted or timed out", "session log",
        }:
            parts = [f"[{event['timestamp']}]", self.feature, event["stage"]]
            if stage == "heartbeat":
                parts.append(f"{event['elapsed_seconds']}s elapsed, {event['remaining_seconds']}s remaining")
            for key, label in (("activity", ""), ("message", ""), ("command", "$"),
                               ("output", ""), ("tool", "test tool"), ("outcome", ""),
                               ("file_changes", ""), ("exit_code", "exit"),
                               ("duration_ms", "ms"), ("changed_files", "observed changed files"),
                               ("usage", "tokens"), ("feature_name", ""), ("iteration", "iteration"),
                               ("execution_mode", "mode"), ("model", "model"), ("effort", "effort"),
                               ("session_timeout", "timeout seconds"), ("retention", "retention"),
                               ("workspace", "workspace"), ("log_path", "log")):
                if key in details:
                    value = details[key]
                    parts.append(f"{label} {value}".strip())
            if self.output == "verbose" and "verbose_output" in details:
                parts.append(details["verbose_output"])
            print(" | ".join(parts), flush=True)

    def progress(self, text):
        text = screened_update(text) or "[update withheld]"
        if text == self.last_update or self.updates > MAX_UPDATES:
            return
        self.last_update = text
        self.updates += 1
        self.emit("progress", message=text if self.updates <= MAX_UPDATES else "further updates suppressed")

    def agent_updates(self, event_type, item):
        """Report marked messages and plan steps; true when the event needs no other handling."""
        if item["type"] == "agent_message" and event_type == "item.completed" and isinstance(item.get("text"), str):
            marked = [line.strip()[len(PROGRESS_MARKER):] for line in item["text"][:8192].splitlines()
                      if line.strip().startswith(PROGRESS_MARKER)]
            for line in marked[:3]:
                self.progress(line)
            return bool(marked)
        if item["type"] == "todo_list" and isinstance(item.get("items"), list):
            steps = [step for step in item["items"][:100] if isinstance(step, dict)]
            waiting = [step.get("text") for step in steps if step.get("completed") is not True]
            if steps:
                summary = f"Plan {len(steps) - len(waiting)}/{len(steps)} done"
                if waiting and isinstance(waiting[0], str) and screened_update(waiting[0]):
                    summary += f"; next: {waiting[0][:150]}"
                self.progress(summary)
        return False

    def heartbeat(self):
        now = self.clock()
        if now - self.last_heartbeat >= 30:
            self.last_heartbeat = now
            self.emit("heartbeat", **({"changed_files": len(self.changed_paths)} if self.changed_paths else {}))

    def set_phase(self, phase, timeout):
        self.phase = phase
        self.timeout = timeout
        self.started = self.last_heartbeat = self.clock()
        self.emit("started")

    def line(self, data):
        if self.phase != "coding":
            try:
                text = data.decode("utf-8").strip()
            except UnicodeDecodeError:
                return
            stage = STAGE_OUTPUT.fullmatch(text)
            if stage and stage.group(2) != "passed":
                self.failed_stage = stage.group(1)
                self.timed_out = stage.group(2) == "timed out"
            if text in self.checkpoints:
                self.last_checkpoint = text
            if (stage or text in self.checkpoints or SAFE_OUTPUT.fullmatch(text)) and len(self.seen) < 100:
                self.seen.add(("verification", len(self.seen)))
                self.emit("reported output", output=text)
            return
        try:
            value = json.loads(data)
        except (ValueError, UnicodeDecodeError, RecursionError):
            return
        if not isinstance(value, dict) or not isinstance(value.get("type"), str) or value["type"] not in EVENTS:
            return
        details = {}
        item = value.get("item")
        event_type = value["type"]
        if isinstance(item, dict) and isinstance(item.get("type"), str) and item["type"] in ITEMS:
            kind = item["type"]
            if kind == "reasoning" or self.agent_updates(event_type, item):
                return
            if self.item_events >= 500:
                if self.item_events == 500:
                    self.emit("further activity suppressed")
                    self.item_events += 1
                return
            identifier = item.get("id")
            if isinstance(identifier, str) and len(identifier) <= 128:
                key = (event_type, identifier)
                if key in self.seen:
                    return
                if len(self.seen) < 10000:
                    self.seen.add(key)
                if event_type == "item.started":
                    self.started_items[identifier] = self.clock()
                elif event_type == "item.completed" and identifier in self.started_items:
                    details["duration_ms"] = max(0, int((self.clock() - self.started_items.pop(identifier)) * 1000))
            if event_type == "item.updated":
                return
            self.item_events += 1
            details["activity"] = kind
            if kind == "agent_message":
                message = item.get("text")
                details["message"] = message if isinstance(message, str) and message in SAFE_MESSAGES else "[message withheld]"
            if kind == "command_execution":
                command = permitted_command(item.get("command"))
                details["command"] = command or "[command withheld]"
                exit_code = item.get("exit_code")
                if type(exit_code) is int and -255 <= exit_code <= 255:
                    details["exit_code"] = exit_code
                text = item.get("aggregated_output")
                if command and isinstance(text, str) and len(text) <= 8192:
                    lines = [line for line in text.splitlines() if SAFE_OUTPUT.fullmatch(line)]
                    if lines:
                        details["output"] = lines[0]
                        if len(lines) > 1:
                            details["verbose_output"] = " / ".join(lines[1:4])
            if kind == "mcp_tool_call" and item.get("server") == "smartdesk" and item.get("tool") in TEST_TOOLS:
                details["tool"] = item["tool"]
                outcome = TOOL_OUTCOME.match(tool_text(item))
                if outcome:
                    details["outcome"] = outcome.group(1)
            if kind == "file_change" and isinstance(item.get("changes"), list):
                counts = {}
                for change in item["changes"][:1000]:
                    if not isinstance(change, dict):
                        continue
                    kind_name = change.get("kind")
                    if kind_name in ("add", "update", "delete"):
                        counts[kind_name] = counts.get(kind_name, 0) + 1
                    path = change.get("path")
                    if isinstance(path, str) and len(path) <= 1024 and len(self.changed_paths) < 10000:
                        self.changed_paths.add(hashlib.sha256(path.encode("utf-8", "surrogatepass")).digest())
                if counts:
                    details["file_changes"] = ", ".join(f"{key}: {value}" for key, value in sorted(counts.items()))
        usage = value.get("usage")
        if isinstance(usage, dict):
            counts = {key: usage[key] for key in ("input_tokens", "cached_input_tokens", "output_tokens")
                      if type(usage.get(key)) is int and 0 <= usage[key] <= 10**12}
            if counts:
                details["usage"] = counts
                if self.record is not None:
                    self.record.setdefault("token_usage", {})[self.feature] = counts
        # The default view omits per-tool noise; the log, JSON and verbose modes keep every event.
        console = (not event_type.startswith("item.")
                   or details.get("activity") == "error"
                   or details.get("command") in SAFE_COMMANDS
                   or details.get("message") in SAFE_MESSAGES
                   or "tool" in details
                   or (event_type == "item.completed" and "file_changes" in details))
        self.emit(EVENTS[event_type], console=console, **details)

    def close(self):
        self.emit("session log", log_path=str(self.path))
        self.file.close()
