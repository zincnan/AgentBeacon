# AgentBeacon for Antigravity CLI

Report each Antigravity conversation to the existing AgentBeacon Windows
Receiver and Indicator. Requires Python 3.10+ available as `python3` on PATH.
No Python packages or Windows updates are required.

## First installation

Run these steps on the computer where you use Antigravity, such as your Linux
host or WSL environment. The Windows Receiver and Indicator must already be
running. The commands here are for a Bash terminal; `/hooks` is entered inside
the Antigravity chat only after installation.

1. Check the prerequisites in a terminal:

```bash
agy --version
python3 --version
```

Both commands must work; Python must be 3.10 or newer. If either command is
missing, install that program before continuing.

2. Open a terminal in the downloaded **AgentBeacon repository folder**, where
   `README.md` and `plugins` are visible. If you have not downloaded it yet,
   run the following from the directory where you want to keep the project
   (requires Git):

```bash
git clone https://github.com/zincnan/AgentBeacon.git
cd AgentBeacon
```

If you already have the repository, use that folder; do not clone another copy
or run installation commands inside the `plugins/antigravity` subfolder.

3. Open or create `~/.agentbeacon.json` **on the Antigravity computer**. In
   Linux/WSL, `~` means your home directory. For example, open it with:

```bash
nano ~/.agentbeacon.json
```

If the file is already configured for Claude Code or Codex, reuse it. Do not
replace working values. For a new file, use this example and replace
`192.168.1.100` with the reachable IP of your Windows computer:

```json
{ "url": "http://192.168.1.100:8765", "token": "" }
```

Use the port configured in the Windows installation's `agentbeacon.json`
(default `8765`). If that file has a nonempty `token`, copy the same token
here. An empty token is correct only when the Receiver has authentication
disabled. Do not use `127.0.0.1` for a different computer; in WSL, use a
Windows address you have verified is reachable. On a shared LAN, run
`ipconfig` in Windows PowerShell and find the IPv4 address of the active
Ethernet or Wi-Fi adapter, rather than a WSL virtual adapter.
In nano, save with Ctrl+O,
Enter, then exit with Ctrl+X.

4. Back in the terminal in the **AgentBeacon repository folder**, paste:

```bash
agy plugin validate --strict ./plugins/antigravity &&
agy plugin install ./plugins/antigravity &&
agy plugin list
```

The list must contain `agentbeacon-antigravity`. A note about a missing logo
is harmless if validation passed. If a command fails, resolve that error
before continuing; `&&` prevents the next commands from running on failure.

5. Exit any old `agy` session, then run `agy` from the terminal to start it
   again. Inside its chat, enter `/hooks`. Confirm the `agentbeacon` hooks
   are loaded. Send a normal task: expect a blue lamp while the agent works
   and a green lamp after it completes. Very short tasks may finish before
   you notice blue. Permission prompts are subject to the limitations below.

## Updating an installed plugin

Pulling this repository only changes the source files. You must also replace
the installed plugin copy and restart Antigravity.

1. Exit the old `agy` session and open a terminal in the same AgentBeacon
   repository folder used for installation.
2. Paste the following. This validates the new files before removing the old
   plugin; your separate `~/.agentbeacon.json` is preserved:

```bash
git pull --ff-only &&
agy plugin validate --strict ./plugins/antigravity &&
agy plugin uninstall agentbeacon-antigravity &&
agy plugin install ./plugins/antigravity &&
agy plugin list
```

3. Confirm `agentbeacon-antigravity` appears, then launch `agy` again and check
   `/hooks` inside its chat. No Windows reinstall is needed for this adapter
   update.

If the plugin is not installed yet, skip uninstall and use step 4 of the
first-installation instructions. If Git reports local changes or a failed
pull, stop and resolve that message before replacing the plugin. If the
repository was downloaded as a ZIP, download and extract a fresh copy instead
of running `git pull`, then run the validate, uninstall, install, and list
commands from that extracted AgentBeacon folder.

## Troubleshooting

| Symptom | What to do |
| --- | --- |
| `agy` or `python3`: command not found | Install the missing program and open a new terminal; repeat the version check. |
| `plugins/antigravity` cannot be found | Open the repository root containing `README.md` and `plugins`, and get the latest source. |
| Plugin is already installed | Use the update instructions to uninstall the old copy and install the new one. |
| Plugin is not installed / list is empty | Run the first-installation command block; updating source alone does not install it. |
| Plugin is disabled | Run `agy plugin enable agentbeacon-antigravity`, then restart `agy`. |
| `/hooks` has no `agentbeacon` entry | Check the plugin list, restart the old session, and enter `/hooks` inside `agy`, not in Bash. |
| Hooks load but no lamp appears | Check both Windows processes are running, the configured Windows address/port is reachable, and the token matches. |
| Configuration edits seem ignored | Check for overriding `AGENTBEACON_URL`, `AGENTBEACON_TOKEN`, or `AGENTBEACON_CONFIG` variables. Do not post token values when asking for help. |
| No yellow lamp on a permission prompt | Currently expected: only the explicit `ask_question` tool is mapped to yellow. |

## Configuration overrides and proxies

`AGENTBEACON_URL` and `AGENTBEACON_TOKEN` override file values;
`AGENTBEACON_CONFIG` selects an alternate config file. Proxy settings,
including IPv4/IPv6 CIDR rules in `no_proxy` / `NO_PROXY`, are supported.
After changing exported environment variables, restart `agy` in the terminal
containing those variables.

## Event mapping and limitations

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
