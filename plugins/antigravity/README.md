# AgentBeacon for Antigravity CLI

Report each Antigravity conversation to the existing AgentBeacon Windows
Receiver and Indicator. Requires Python 3.10+ available as `python3` on PATH.
No Python packages or Windows updates are required.

From the AgentBeacon repository root:

```bash
agy plugin validate --strict ./plugins/antigravity
agy plugin install ./plugins/antigravity
agy plugin list
```

Configure `~/.agentbeacon.json` on the machine running Antigravity:

```json
{ "url": "http://<Windows-IP>:8765", "token": "<Receiver-token>" }
```

Use `null` or an empty token if the Receiver has authentication disabled.
`AGENTBEACON_URL` and `AGENTBEACON_TOKEN` override file values;
`AGENTBEACON_CONFIG` selects an alternate config file. Existing Claude Code
and Codex adapters use the same file. For WSL/remote hosts, use a reachable
Windows address. Proxy settings, including IPv4/IPv6 CIDR rules in
`no_proxy` / `NO_PROXY`, are supported.

Start a new `agy` session after installation and inspect `/hooks` to confirm
the `agentbeacon` hooks are loaded. Re-run the install command after updating
the adapter; an already running session may need to be restarted.

| Event | Lamp |
| --- | --- |
| `SessionStart` | Green: session ready |
| `PreInvocation`, ordinary tool calls | Blue: working |
| `PreToolUse` for `ask_question` | Yellow: waiting for your answer |
| `PostToolUse` for `ask_question` | Blue: continuing |
| Successful `Stop` with `fullyIdle: true` | Green: completed |
| Successful `Stop` with `fullyIdle: false` | Blue: background work remains |
| `Stop` with an error, cancellation, execution limit, or custom-hook termination | Red: interrupted/failed |

Limitations:

- Antigravity currently documents no `PermissionRequest` event. Permission
  approval prompts cannot reliably light yellow; `ask_question` covers only
  the explicit question tool. Ordinary tool calls are never assumed to be
  awaiting approval.
- Individual tool failures remain blue because the agent can recover. Red
  requires a turn-level abnormal `Stop`. Process kills, host shutdowns, and
  network failures without a delivered hook are not detected.
- Unknown Stop reasons or missing/non-boolean `fullyIdle` on successful Stop
  do not produce a completion report. Model invocation completion alone does
  not imply that the turn is finished.
- Reporting is one HTTP POST with a 3-second timeout and no retry. Failures
  are reported on stderr and never change permissions or force continuation.

Disable or remove:

```bash
agy plugin disable agentbeacon-antigravity
agy plugin uninstall agentbeacon-antigravity
```

Format and event references: [Antigravity plugins](https://antigravity.google/docs/build-plugins/),
[Antigravity hooks](https://antigravity.google/docs/hooks).
