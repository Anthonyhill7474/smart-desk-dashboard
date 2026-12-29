"""Harness-owned MCP server (stdio, newline-delimited JSON-RPC). Runs outside the coding sandbox.

Tools take no arguments. Each runs one fixed suite against the disposable checkout
inside the test sandbox described by the read-only testing.json beside this file.
"""

import json
import os
import re
import signal
import subprocess
import sys
import tempfile
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from observability import SENSITIVE_CONTENT
from verification import kill_process_tree, signal_quietly


MAX_LINE = 64 * 1024
MAX_OUTPUT = 20 * 1024 * 1024
MAX_TAIL = 400 * 1024
MAX_REPORT = 8000
ANSI = re.compile(r"\x1b\[[0-9;?]*[ -/]*[@-~]")
SUMMARY = re.compile(r"^\[STAGE\]|tests passed|^PASS:|^ℹ (?:tests|pass|fail) ")
FAILURE = re.compile(
    r"(?i)\berror\b|\bfail(?:ed|ure)?\b|exception|assert|traceback|timed? ?out|✖|^not ok|"
    r"expected|actual|^\[STAGE\]")


def configuration():
    return json.loads(Path(__file__).with_name("testing.json").read_text())


def count_call(config, name):
    """Persist the count beside the read-only policy so a server restart cannot reset it."""
    state = Path(__file__).with_name("testing-calls.json")
    calls = json.loads(state.read_text()) if state.is_file() else {}
    calls[name] = calls.get(name, 0) + 1
    if calls[name] <= config["max_calls"]:
        state.write_text(json.dumps(calls))
    return calls[name]


def process_table():
    listing = subprocess.run(["/bin/ps", "-A", "-o", "pid=,ppid=,lstart="],
                             capture_output=True, text=True, check=True, timeout=15).stdout
    table = {}
    for line in listing.splitlines():
        pid, parent, started = line.split(None, 2)
        table[int(pid)] = (int(parent), started)
    return table


def track_descendants(root, seen):
    table = process_table()
    found = {root, *seen}
    while True:
        more = {pid for pid, (parent, _) in table.items() if parent in found} - found
        if not more:
            break
        found |= more
    for pid in found - {root}:
        if pid in table:
            seen.setdefault(pid, table[pid][1])


def kill_survivors(seen):
    """Stop descendants that were re-parented after their parents exited."""
    if seen:
        table = process_table()
        for pid, started in seen.items():
            if table.get(pid, (None, None))[1] == started:
                signal_quietly(os.kill, pid, signal.SIGKILL)


def run_sandboxed(command, cwd, env, timeout, output):
    process = subprocess.Popen(command, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=output,
                               stderr=subprocess.STDOUT, start_new_session=True)
    seen = {}
    deadline = time.monotonic() + timeout
    try:
        while process.poll() is None:
            track_descendants(process.pid, seen)
            if time.monotonic() >= deadline:
                return "TIMED OUT"
            if os.fstat(output.fileno()).st_size > MAX_OUTPUT:
                return "FAILED (output limit exceeded)"
            time.sleep(0.5)
        return "PASSED" if process.returncode == 0 else "FAILED"
    finally:
        if process.returncode is None:
            kill_process_tree(process)
        signal_quietly(os.killpg, process.pid, signal.SIGKILL)
        process.wait()
        kill_survivors(seen)


def sanitize(text, replacements):
    for value, label in replacements:
        text = text.replace(value, label)
    return ["[withheld]" if SENSITIVE_CONTENT.search(line) else line[:400]
            for line in ANSI.sub("", text).splitlines() if line.strip()]


def report(header, passed, lines):
    if passed:
        body = [line for line in lines if SUMMARY.search(line)][-30:]
    else:
        highlights = list(dict.fromkeys(line for line in lines if FAILURE.search(line)))[:30]
        body = ["Key lines:", *highlights, "", "Output tail:", *lines[-60:]]
    text = "\n".join(body)
    if len(text) > MAX_REPORT:
        text = text[:MAX_REPORT // 3] + "\n[...]\n" + text[-2 * MAX_REPORT // 3:]
    return header + "\n" + text


def run_suite(name):
    """Return (text, is_error). A failing suite is a normal result, not a tool error."""
    config = configuration()
    call = count_call(config, name)
    if call > config["max_calls"]:
        return f"{name}: call limit of {config['max_calls']} reached. Report remaining failures.", True
    workspace = config["workspace"]
    with tempfile.TemporaryDirectory(prefix="sdt-", dir="/private/tmp", ignore_cleanup_errors=True) as scratch:
        (Path(scratch) / "NuGet.Config").write_text(
            "<configuration><packageSources><clear /></packageSources></configuration>\n")
        command = [item.replace("{scratch}", scratch) for item in config["command"]]
        command += [config["python"], "-I", str(Path(__file__).with_name("isolated_checks.py")),
                    "--native", workspace, workspace, name]
        env = {key: value.replace("{scratch}", scratch) for key, value in config["env"].items()}
        started = time.monotonic()
        with tempfile.TemporaryFile() as output:
            status = run_sandboxed(command, workspace, env, config["timeouts"][name], output)
            output.seek(max(0, os.fstat(output.fileno()).st_size - MAX_TAIL))
            text = output.read().decode(errors="replace")
        replacements = [(workspace, "."), (str(Path(workspace).parent), "<run>"),
                        (scratch, "<tmp>"), (str(Path.home()), "~")]
        lines = sanitize(text, replacements)
    header = (f"{name}: {status} ({int(time.monotonic() - started)}s, "
              f"call {call} of {config['max_calls']})")
    return report(header, status == "PASSED", lines), False


def suite_tool(name, description):
    return {"description": description + " Takes no arguments.", "handler": lambda: run_suite(name)}


TOOLS = {
    "test_backend": suite_tool("test_backend",
                               "Build the backend, run all backend tests and check that it starts."),
    "test_frontend": suite_tool("test_frontend", "Build the frontend and run its unit tests."),
    "test_browser": suite_tool("test_browser",
                               "Run the full headless Chromium browser suite against local hosts."),
}


def respond(request):
    method = request.get("method")
    if "id" not in request:
        return None
    reply = {"jsonrpc": "2.0", "id": request["id"]}
    params = request.get("params") if isinstance(request.get("params"), dict) else {}
    if method == "initialize":
        reply["result"] = {
            "protocolVersion": params.get("protocolVersion", "2025-06-18"),
            "capabilities": {"tools": {}},
            "serverInfo": {"name": "smartdesk-harness", "version": "1"},
        }
    elif method == "ping":
        reply["result"] = {}
    elif method == "tools/list":
        reply["result"] = {"tools": [
            {"name": name, "description": tool["description"],
             "inputSchema": {"type": "object", "properties": {}, "additionalProperties": False}}
            for name, tool in TOOLS.items()
        ]}
    elif method == "tools/call":
        tool = TOOLS.get(params.get("name"))
        if tool is None or params.get("arguments") not in (None, {}):
            reply["error"] = {"code": -32602, "message": "Unknown tool or unexpected arguments."}
        else:
            try:
                text, is_error = tool["handler"]()
            except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
                text, is_error = f"The test tool is unavailable ({type(error).__name__}).", True
            reply["result"] = {"content": [{"type": "text", "text": text}], "isError": is_error}
    else:
        reply["error"] = {"code": -32601, "message": "Method not supported."}
    return reply


def main(source=sys.stdin, sink=sys.stdout):
    for line in source:
        if len(line) > MAX_LINE:
            continue
        try:
            request = json.loads(line)
        except ValueError:
            continue
        if not isinstance(request, dict):
            continue
        reply = respond(request)
        if reply is not None:
            sink.write(json.dumps(reply) + "\n")
            sink.flush()


def stop(signum, frame):
    # Unwind run_sandboxed so its process tree is collected before exiting.
    raise SystemExit(128 + signum)


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, stop)
    signal.signal(signal.SIGINT, stop)
    main()
