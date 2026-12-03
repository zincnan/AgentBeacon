#!/usr/bin/env python3
"""Passive Antigravity CLI hooks: stdin JSON -> one Protocol v1 POST.

Self-contained so installing this plugin does not depend on sibling adapters.
No retry, state files, permission overrides, or changes to the execution loop.
See docs/adapter-antigravity.md for the event mapping and capability limits.
"""

import ipaddress
import json
import os
import socket
import sys
import urllib.parse
import urllib.request

AGENT = "antigravity"
SESSION_PREFIX = "antigravity:"
POST_TIMEOUT_S = 3.0
SUCCESS_REASONS = {"NO_TOOL_CALL", "TERMINAL_STEP_TYPE", "INJECTED_RESPONSE"}
FAILURE_REASONS = {
    "ERROR", "USER_CANCELED", "MAX_INVOCATIONS", "MAX_FORCED_INVOCATIONS",
    "MAX_TOKEN_BUDGET_EXCEEDED", "TERMINAL_CUSTOM_HOOK",
}


def map_event(event):
    """Return (status, message), or None for unsupported/incomplete events.

    A failed tool call is recoverable; only a terminated turn becomes red.
    A Stop with active background work must not prematurely become green.
    """
    name = event.get("hookEventName")
    if name == "SessionStart":
        return "completed", "session started — idle"
    if name == "PreInvocation":
        prompt = event.get("lastUserInput")
        return "running", prompt[:100] if isinstance(prompt, str) and prompt else "model invoked"
    if name in ("PreToolUse", "PostToolUse"):
        tool = event.get("toolCall")
        tool = tool if isinstance(tool, dict) else {}
        if name == "PreToolUse" and tool.get("name") == "ask_question":
            args = tool.get("args")
            questions = args.get("questions") if isinstance(args, dict) else None
            question = questions[0] if isinstance(questions, list) and questions else None
            text = question.get("question") if isinstance(question, dict) else None
            return "approval", text if isinstance(text, str) and text else "waiting for user input"
        return "running", "tool started" if name == "PreToolUse" else "tool finished"
    if name == "Stop":
        reason = event.get("terminationReason")
        error = event.get("error")
        if (isinstance(error, str) and error) or reason in FAILURE_REASONS:
            return "failed", error if isinstance(error, str) and error else "turn stopped: " + reason
        if reason not in SUCCESS_REASONS:
            return None
        if event.get("fullyIdle") is False:
            return "running", "background tasks still running"
        if event.get("fullyIdle") is True:
            return "completed", "turn completed"
    return None


def build_envelope(conversation_id, status, message, host):
    envelope = {
        "session_id": SESSION_PREFIX + conversation_id,
        "agent": AGENT,
        "status": status,
        "host": host,
    }
    if message:
        envelope["message"] = message[:512]
    return envelope


def resolve_config(env=None):
    """Use the same env > ~/.agentbeacon.json precedence as other adapters."""
    env = env if env is not None else os.environ
    path = env.get("AGENTBEACON_CONFIG") or os.path.expanduser("~/.agentbeacon.json")
    try:
        with open(path, encoding="utf-8") as stream:
            config = json.load(stream)
        if not isinstance(config, dict):
            config = {}
    except (OSError, ValueError):
        config = {}
    return (env.get("AGENTBEACON_URL") or config.get("url"),
            env.get("AGENTBEACON_TOKEN") or config.get("token"))


class CidrProxyHandler(urllib.request.ProxyHandler):
    """Extend urllib's proxy bypass rules with literal-IP CIDR matching."""

    def proxy_open(self, req, proxy, type):
        try:
            address = ipaddress.ip_address(urllib.parse.urlsplit(req.full_url).hostname)
        except ValueError:
            return super().proxy_open(req, proxy, type)
        for entry in self.proxies.get("no", "").split(","):
            entry = entry.strip()
            if "/" not in entry:
                continue
            try:
                network = ipaddress.ip_network(entry, strict=False)
            except ValueError:
                continue
            if address in network:
                return None
        return super().proxy_open(req, proxy, type)


def post_status(url, token, envelope):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    request = urllib.request.Request(
        url.rstrip("/") + "/api/v1/status",
        data=json.dumps(envelope).encode("utf-8"), headers=headers, method="POST")
    opener = urllib.request.build_opener(CidrProxyHandler())
    with opener.open(request, timeout=POST_TIMEOUT_S) as response:
        response.read()


def main():
    event = {}
    try:
        raw = sys.stdin.read()
        event = json.loads(raw) if raw.strip() else {}
        if not isinstance(event, dict):
            event = {}
        conversation_id = event.get("conversationId")
        if (isinstance(conversation_id, str) and conversation_id.strip()
                and len(SESSION_PREFIX + conversation_id) <= 256):
            mapped = map_event(event)
            if mapped is not None:
                url, token = resolve_config()
                if url:
                    post_status(url, token, build_envelope(
                        conversation_id, *mapped, socket.gethostname()))
    except Exception as error:
        # Never fail an agent hook because monitoring is unavailable. Keep
        # diagnostics on stderr and don't print config, URLs, or bearer tokens.
        print("agentbeacon: hook report failed (" + type(error).__name__ + ")", file=sys.stderr)
    finally:
        # 'allow' delegates to subsequent hooks and the normal permission
        # policy; it does NOT auto-approve. Stop must never force continuation.
        name = event.get("hookEventName")
        output = {"decision": "allow"} if name == "PreToolUse" else (
            {"decision": "stop"} if name == "Stop" else {})
        print(json.dumps(output))
    return 0


if __name__ == "__main__":
    sys.exit(main())
