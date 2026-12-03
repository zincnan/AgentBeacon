# Antigravity CLI Adapter

`plugins/antigravity/` 是独立的 Antigravity 插件，通过官方 hooks 上报
Protocol v1，无须改动 Receiver 或 Windows Indicator。适配按
[官方插件格式](https://antigravity.google/docs/build-plugins/) 和
[hooks 文档](https://antigravity.google/docs/hooks) 实现，并用本机
Antigravity CLI 1.5.22 验证插件格式。

## 安装与配置

需要 PATH 中有 `python3`（Python 3.10+，仅标准库），在仓库根目录执行：

```bash
agy plugin validate --strict ./plugins/antigravity
agy plugin install ./plugins/antigravity
agy plugin list
```

在运行 Antigravity 的主机上配置已有的 `~/.agentbeacon.json`：

```json
{ "url": "http://<Windows-IP>:8765", "token": "<Receiver-token>" }
```

Receiver 免鉴权时 `token` 用 `null` 或空字符串。环境变量
`AGENTBEACON_URL` / `AGENTBEACON_TOKEN` 优先于配置文件，
`AGENTBEACON_CONFIG` 可选择其它文件。此配置与 Codex / Claude Code 共用。
WSL 或局域网主机必须使用可达的 Windows 地址。

安装后重新启动 `agy`，进入 `/hooks` 检查 `agentbeacon` 是否加载。
更新插件后重新执行 install，已有会话需重新启动以加载更新。
临时停用使用 `agy plugin disable agentbeacon-antigravity`；
卸载使用 `agy plugin uninstall agentbeacon-antigravity`。

## 身份与状态

输入使用 Antigravity 的 camelCase 字段。`conversationId` 对应
`session_id = "antigravity:" + conversationId`，同一对话保持同一盏灯，
`agent` 为 `antigravity`，`host` 为本机主机名。不截断会话身份；
超出协议 256 字符限制的身份跳过上报。消息最多 512 字符。

| Hook / 条件 | 状态 |
| --- | --- |
| `SessionStart` | `completed`：启动就绪 |
| `PreInvocation` | `running`，可带用户输入前 100 字符 |
| 普通 `PreToolUse` / `PostToolUse` | `running` |
| `ask_question` 的 `PreToolUse` | `approval`，展示第一个问题 |
| `ask_question` 的 `PostToolUse` | `running` |
| 正常 `Stop` 且 `fullyIdle == true` | `completed` |
| 正常 `Stop` 且 `fullyIdle == false` | `running`：仍有后台任务 |
| `Stop.error` 非空，或下述异常终止原因 | `failed` |

正常原因：`NO_TOOL_CALL`、`TERMINAL_STEP_TYPE`、`INJECTED_RESPONSE`。
异常原因：`ERROR`、`USER_CANCELED`、`MAX_INVOCATIONS`、
`MAX_FORCED_INVOCATIONS`、`MAX_TOKEN_BUDGET_EXCEEDED`、
`TERMINAL_CUSTOM_HOOK`。取消和自定义 hook 终止表示本轮中断，不代表程序崩溃。
异常 Stop 优先于 `fullyIdle`，未知原因以及正常 Stop 缺少有效布尔
`fullyIdle` 时不猜测完成状态。单次工具失败仍然是 running；
`PostInvocation` 不用于判断整轮完成。

## 能力边界与传输

- 官方当前没有 `PermissionRequest` hook，**无法可靠感知普通权限审批**。
  黄色只覆盖明确的 `ask_question` 等待回答，不把所有工具调用误报为审批。
- 不轮询 transcript，不猜进程名，不增加 watchdog。进程强杀、主机掉电、
  网络中断且未送达 Stop 的情况不保证报红。
- 每事件单次 POST，3 秒超时、不重试，不做本地状态节流；多个会话无共享
  sidecar，也不修改 Antigravity 的配置、执行策略或工具参数。
- `PreToolUse` 输出 `{"decision":"allow"}`，按官方语义继续后续 hook 和默认
  权限策略，**不是自动批准**；`Stop` 输出 `{"decision":"stop"}`，允许正常停止；
  其余输出 `{}`。上报失败也返回相同结果、exit 0，stderr 只记录异常类型，
  不输出 token 或 URL。
- 支持继承的代理配置以及 `no_proxy` / `NO_PROXY` 的 IPv4、IPv6 CIDR；
  小写优先，CIDR 只匹配 URL 的字面 IP，域名不额外做 DNS 网段推断。

## 验证

```bash
python3 tests/test_antigravity_adapter.py
agy plugin validate --strict ./plugins/antigravity
```

回归覆盖状态语义、后台任务、可恢复工具错误、同一对话失败后恢复、多对话身份、
配置优先级、鉴权、代理及 CIDR；端到端测试将插件完整复制到含空格的临时目录，
从插件根运行打包的 hooks 命令，向本地 HTTP 假 Receiver 实际 POST。
自动测试不调用真实模型；安装后的真人 CLI 会话仍需验收。
