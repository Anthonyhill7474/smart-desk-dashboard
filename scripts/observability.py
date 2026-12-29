"""Allowlisted Codex lifecycle telemetry; never persist model or tool text."""

import json
import os
import time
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


class SessionLog:
    def __init__(self, directory, feature, timeout, *, clock=time.monotonic, phase="coding", path=None):
        self.feature = feature
        self.timeout = timeout
        self.phase = phase
        self.clock = clock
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
        self.emit("started")

    def emit(self, stage, **details):
        event = {"feature": self.feature, "stage": f"{self.phase}: {stage}",
                 "elapsed_seconds": int(self.clock() - self.started),
                 "timeout_seconds": self.timeout, **details}
        line = json.dumps(event, sort_keys=True)
        self.file.write(line + "\n")
        self.file.flush()
        print(line, flush=True)

    def heartbeat(self):
        now = self.clock()
        if now - self.last_heartbeat >= 30:
            self.last_heartbeat = now
            self.emit("heartbeat")

    def set_phase(self, phase, timeout):
        self.phase = phase
        self.timeout = timeout
        self.started = self.last_heartbeat = self.clock()
        self.emit("started")

    def line(self, data):
        if self.phase != "coding":
            return
        try:
            value = json.loads(data)
        except (ValueError, UnicodeDecodeError, RecursionError):
            return
        if not isinstance(value, dict) or not isinstance(value.get("type"), str) or value["type"] not in EVENTS:
            return
        details = {}
        item = value.get("item")
        if isinstance(item, dict) and isinstance(item.get("type"), str) and item["type"] in ITEMS:
            details["activity"] = item["type"]
        usage = value.get("usage")
        if isinstance(usage, dict):
            counts = {key: usage[key] for key in ("input_tokens", "cached_input_tokens", "output_tokens")
                      if type(usage.get(key)) is int and 0 <= usage[key] <= 10**12}
            if counts:
                details["usage"] = counts
        self.emit(EVENTS[value["type"]], **details)

    def close(self):
        self.file.close()
