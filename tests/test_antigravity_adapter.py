#!/usr/bin/env python3
"""Antigravity's documented camelCase hooks, run from a standalone plugin copy."""

import contextlib
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from unittest.mock import patch

from adapter_proxy_cases import ProxyRoutingCases

PLUGIN = Path(__file__).resolve().parents[1] / "plugins" / "antigravity"
sys.path.insert(0, str(PLUGIN / "scripts"))
import agentbeacon_antigravity_hook as adapter  # noqa: E402


def event(name, conversation="conversation-1", **extra):
    return {"conversationId": conversation, "hookEventName": name, **extra}


def stop(**extra):
    return event("Stop", terminationReason="NO_TOOL_CALL", fullyIdle=True, **extra)


class TestMapping(unittest.TestCase):
    def test_start_is_green_and_model_invocation_is_blue(self):
        self.assertEqual(adapter.map_event(event("SessionStart"))[0], "completed")
        self.assertEqual(adapter.map_event(event("PreInvocation"))[0], "running")

    def test_prompt_preview_is_bounded(self):
        result = adapter.map_event(event("PreInvocation", lastUserInput="文" * 200))
        self.assertEqual(result, ("running", "文" * 100))

    def test_tools_remain_blue_even_after_recoverable_error(self):
        for name in ("PreToolUse", "PostToolUse"):
            with self.subTest(name=name):
                self.assertEqual(adapter.map_event(event(
                    name, toolCall={"name": "run_command"}, error="exit status 1"))[0], "running")

    def test_question_is_yellow_only_until_tool_returns(self):
        tool = {"name": "ask_question", "args": {"questions": [{"question": "选哪一个？"}]}}
        self.assertEqual(adapter.map_event(event("PreToolUse", toolCall=tool)),
                         ("approval", "选哪一个？"))
        self.assertEqual(adapter.map_event(event("PostToolUse", toolCall=tool))[0], "running")

    def test_question_without_text_has_safe_fallback(self):
        for args in (None, {}, {"questions": []}, {"questions": ["unexpected"]}):
            with self.subTest(args=args):
                self.assertEqual(adapter.map_event(event(
                    "PreToolUse", toolCall={"name": "ask_question", "args": args})),
                    ("approval", "waiting for user input"))

    def test_only_idle_success_becomes_green(self):
        for reason in adapter.SUCCESS_REASONS:
            with self.subTest(reason=reason):
                self.assertEqual(adapter.map_event(event(
                    "Stop", terminationReason=reason, fullyIdle=True))[0], "completed")
                self.assertEqual(adapter.map_event(event(
                    "Stop", terminationReason=reason, fullyIdle=False))[0], "running")

    def test_every_abnormal_termination_is_red(self):
        for reason in adapter.FAILURE_REASONS:
            with self.subTest(reason=reason):
                self.assertEqual(adapter.map_event(event(
                    "Stop", terminationReason=reason, fullyIdle=True))[0], "failed")

    def test_error_takes_precedence_over_background_tasks(self):
        self.assertEqual(adapter.map_event(event("Stop", fullyIdle=False,
                         terminationReason="ERROR", error="model unavailable")),
                         ("failed", "model unavailable"))

    def test_incomplete_stop_never_claims_success(self):
        for extra in ({}, {"terminationReason": "NEW_REASON", "fullyIdle": True},
                      {"terminationReason": "NO_TOOL_CALL"},
                      {"terminationReason": "NO_TOOL_CALL", "fullyIdle": "true"}):
            with self.subTest(extra=extra):
                self.assertIsNone(adapter.map_event(event("Stop", **extra)))

    def test_unknown_and_model_completion_hooks_do_not_finish_turn(self):
        for name in ("PostInvocation", "PermissionRequest", "SessionEnd", "unknown"):
            self.assertIsNone(adapter.map_event(event(name)), name)


class TestConfigAndSafety(unittest.TestCase):
    def test_file_config_and_environment_precedence(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "config.json"
            path.write_text(json.dumps({"url": "http://file:8765", "token": "file-token"}))
            env = {"AGENTBEACON_CONFIG": str(path)}
            self.assertEqual(adapter.resolve_config(env), ("http://file:8765", "file-token"))
            env["AGENTBEACON_URL"] = "http://env:8765"
            self.assertEqual(adapter.resolve_config(env), ("http://env:8765", "file-token"))
            env["AGENTBEACON_TOKEN"] = "env-token"
            self.assertEqual(adapter.resolve_config(env), ("http://env:8765", "env-token"))

    def test_missing_and_invalid_config_do_not_fail(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "config.json"
            env = {"AGENTBEACON_CONFIG": str(path)}
            self.assertEqual(adapter.resolve_config(env), (None, None))
            for content in ("{", "[]", "null"):
                path.write_text(content)
                self.assertEqual(adapter.resolve_config(env), (None, None))

    def test_default_config_path_is_shared_with_other_adapters(self):
        with patch.object(adapter.os.path, "expanduser", return_value="/missing/agentbeacon.json") as expand:
            self.assertEqual(adapter.resolve_config({}), (None, None))
            expand.assert_called_once_with("~/.agentbeacon.json")

    def test_envelope_namespaces_identity_and_truncates_only_message(self):
        result = adapter.build_envelope("one-id", "failed", "文" * 1000, "host-a")
        self.assertEqual(result, {"session_id": "antigravity:one-id", "agent": "antigravity",
                                  "status": "failed", "message": "文" * 512, "host": "host-a"})

    def test_transport_has_short_timeout(self):
        with patch.object(adapter.urllib.request, "build_opener") as build:
            adapter.post_status("http://receiver:8765", None,
                                adapter.build_envelope("one", "running", "", "host"))
            self.assertEqual(build.return_value.open.call_args.kwargs["timeout"], 3.0)

    def test_reporting_exception_is_nonfatal_and_redacts_details(self):
        for name, output in (("PreToolUse", {"decision": "allow"}),
                             ("Stop", {"decision": "stop"})):
            with self.subTest(name=name), patch.object(adapter.sys, "stdin", io.StringIO(
                    json.dumps(event(name, terminationReason="ERROR")))), \
                    patch.object(adapter, "resolve_config", return_value=("http://receiver", "secret")), \
                    patch.object(adapter, "post_status", side_effect=RuntimeError("secret")), \
                    contextlib.redirect_stdout(io.StringIO()) as stdout, \
                    contextlib.redirect_stderr(io.StringIO()) as stderr:
                self.assertEqual(adapter.main(), 0)
                self.assertEqual(json.loads(stdout.getvalue()), output)
                self.assertIn("RuntimeError", stderr.getvalue())
                self.assertNotIn("secret", stderr.getvalue())


class RecordingReceiver(BaseHTTPRequestHandler):
    def do_POST(self):
        self.server.posts.append({
            "path": self.path,
            "auth": self.headers.get("Authorization"),
            "body": json.loads(self.rfile.read(int(self.headers["Content-Length"]))),
        })
        self.send_response(self.server.response_code)
        self.send_header("Content-Length", "2")
        self.end_headers()
        self.wfile.write(b"{}")

    def log_message(self, *args):
        pass


class TestPluginEndToEnd(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = ThreadingHTTPServer(("127.0.0.1", 0), RecordingReceiver)
        cls.worker = threading.Thread(target=cls.server.serve_forever, kwargs={"poll_interval": 0.01})
        cls.worker.start()
        cls.addClassCleanup(cls.server.server_close)
        cls.addClassCleanup(cls.worker.join)
        cls.addClassCleanup(cls.server.shutdown)

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.plugin = Path(self.tmp.name) / "standalone plugin with spaces"
        shutil.copytree(PLUGIN, self.plugin, ignore=shutil.ignore_patterns("__pycache__"))
        self.server.posts = []
        self.server.response_code = 200
        self.env = {k: v for k, v in os.environ.items()
                    if not k.lower().endswith("_proxy") and not k.startswith("AGENTBEACON_")}
        self.env.update({"AGENTBEACON_URL": f"http://127.0.0.1:{self.server.server_port}",
                         "AGENTBEACON_TOKEN": "test-token", "no_proxy": "*",
                         "AGENTBEACON_CONFIG": str(Path(self.tmp.name) / "config.json")})

    def run_hook(self, payload, command=None):
        result = subprocess.run(
            command or [sys.executable, "./scripts/agentbeacon_antigravity_hook.py"],
            input=payload if isinstance(payload, str) else json.dumps(payload), text=True,
            capture_output=True, cwd=self.plugin, env=self.env, timeout=8)
        self.assertEqual(result.returncode, 0, result.stderr)
        json.loads(result.stdout)  # All paths return one valid passive hook response.
        return result

    def test_full_lifecycle_and_stable_identity(self):
        events = [event("SessionStart"), event("PreInvocation", lastUserInput="帮我检查"),
                  event("PreToolUse", toolCall={"name": "ask_question"}),
                  event("PostToolUse", toolCall={"name": "ask_question"}), stop()]
        for payload in events:
            self.assertEqual(self.run_hook(payload).stderr, "")
        self.assertEqual([p["body"]["status"] for p in self.server.posts],
                         ["completed", "running", "approval", "running", "completed"])
        for post in self.server.posts:
            self.assertEqual(post["path"], "/api/v1/status")
            self.assertEqual(post["auth"], "Bearer test-token")
            self.assertEqual(post["body"]["session_id"], "antigravity:conversation-1")
            self.assertEqual(post["body"]["agent"], "antigravity")
            self.assertTrue(post["body"]["host"])

    def test_failure_can_recover_in_same_conversation(self):
        self.run_hook(event("Stop", terminationReason="ERROR", error="失败" * 1000))
        self.run_hook(event("PreInvocation"))
        self.run_hook(stop())
        self.assertEqual([p["body"]["status"] for p in self.server.posts],
                         ["failed", "running", "completed"])
        self.assertEqual(len(self.server.posts[0]["body"]["message"]), 512)

    def test_background_work_does_not_finish_early(self):
        self.run_hook(event("Stop", terminationReason="NO_TOOL_CALL", fullyIdle=False))
        self.run_hook(stop())
        self.assertEqual([p["body"]["status"] for p in self.server.posts], ["running", "completed"])

    def test_multiple_conversations_keep_independent_lamps(self):
        self.run_hook(event("PreInvocation", "first"))
        self.run_hook(event("PreInvocation", "second"))
        self.assertEqual([p["body"]["session_id"] for p in self.server.posts],
                         ["antigravity:first", "antigravity:second"])

    def test_config_file_without_token_omits_auth(self):
        url = self.env.pop("AGENTBEACON_URL")
        self.env.pop("AGENTBEACON_TOKEN")
        Path(self.env["AGENTBEACON_CONFIG"]).write_text(json.dumps({"url": url, "token": None}))
        self.run_hook(event("PreInvocation"))
        self.assertEqual(len(self.server.posts), 1)
        self.assertIsNone(self.server.posts[0]["auth"])

    def test_missing_config_does_not_report_or_fail(self):
        self.env.pop("AGENTBEACON_URL")
        result = self.run_hook(event("PreInvocation"))
        self.assertEqual(result.stderr, "")
        self.assertEqual(self.server.posts, [])

    def test_invalid_or_unsupported_input_never_sends_status(self):
        for payload in ("", "{", "[]", "null", "5", {},
                        event("PreInvocation", None), event("PreInvocation", " "),
                        event("PreInvocation", "x" * 256),
                        event("PostInvocation"), event("Stop"),
                        {"session_id": "claude", "hook_event_name": "SessionStart"}):
            with self.subTest(payload=payload):
                self.run_hook(payload)
        self.assertEqual(self.server.posts, [])

    def test_http_failure_is_single_attempt_and_does_not_override_policy(self):
        self.server.response_code = 503
        for payload, expected in ((event("PreToolUse"), {"decision": "allow"}),
                                  (stop(), {"decision": "stop"})):
            result = self.run_hook(payload)
            self.assertEqual(json.loads(result.stdout), expected)
            self.assertIn("HTTPError", result.stderr)
            self.assertNotIn("test-token", result.stderr)
        self.assertEqual(len(self.server.posts), 2)

    def test_bundled_hook_commands_run_from_plugin_root(self):
        hooks = json.loads((self.plugin / "hooks.json").read_text())["agentbeacon"]
        payloads = {"SessionStart": event("SessionStart"),
                    "PreInvocation": event("PreInvocation"),
                    "PreToolUse": event("PreToolUse"),
                    "PostToolUse": event("PostToolUse"), "Stop": stop()}
        for name, definitions in hooks.items():
            with self.subTest(name=name):
                handler = definitions[0]
                if "hooks" in handler:
                    handler = handler["hooks"][0]
                result = self.run_hook(payloads[name], command=["/bin/sh", "-c", handler["command"]])
                self.assertEqual(result.stderr, "")
        self.assertEqual(len(self.server.posts), 5)


class TestProxyRouting(ProxyRoutingCases, unittest.TestCase):
    adapter = adapter
    hook = str(PLUGIN / "scripts" / "agentbeacon_antigravity_hook.py")

    def hook_payload(self):
        return event("PreToolUse", "proxy-routing-test")


if __name__ == "__main__":
    unittest.main(verbosity=2)
