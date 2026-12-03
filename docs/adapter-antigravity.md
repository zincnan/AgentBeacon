# Antigravity CLI Adapter

`plugins/antigravity/` 是独立的 Antigravity 插件，通过官方 hooks 上报
Protocol v1，无须改动 Receiver 或 Windows Indicator。适配按
[官方插件格式](https://antigravity.google/docs/build-plugins/) 和
[hooks 文档](https://antigravity.google/docs/hooks) 实现，并用本机
Antigravity CLI 1.5.22 验证插件格式。

## 首次安装

以下步骤在**运行 Antigravity 的电脑**上操作，例如 Linux 或 WSL。
Windows 端的 Receiver（接收状态）和 Indicator（显示灯）需要已经启动。
代码块中的命令在 **Bash 终端**执行；只有后面提到的 `/hooks` 是在 `agy` 聊天框输入。

### 1. 检查软件是否安装

```bash
agy --version
python3 --version
```

两条命令都应显示版本，Python 需要 3.10 或更新版本，不需要安装额外 Python 包。
如果出现 `command not found`，先安装对应软件，再继续。

### 2. 打开项目文件夹的终端

已经下载项目：在 **AgentBeacon 文件夹**打开终端，文件夹中应能看到
`README.md` 和 `plugins`。不要进入 `plugins/antigravity` 子文件夹执行后面的安装命令。

还没有下载项目：在你想保存项目的位置打开终端，执行（需要先安装 Git）：

```bash
git clone https://github.com/zincnan/AgentBeacon.git
cd AgentBeacon
```

### 3. 配置 Receiver 地址和 token

配置文件是**运行 Antigravity 的电脑**上的 `~/.agentbeacon.json`，
`~` 表示当前用户的主目录。它与 Windows 安装目录中的 `agentbeacon.json`
是两个不同文件，前者填写接收端地址，后者配置 Windows 接收服务。

如果已经给 Codex / Claude Code 配置过 `~/.agentbeacon.json`，直接共用，
**不必覆盖或重新创建**。

第一次配置可在终端执行：

```bash
nano ~/.agentbeacon.json
```

写入以下内容，**把示例 `192.168.1.100` 换成你实际能连到的 Windows IP**：

```json
{ "url": "http://192.168.1.100:8765", "token": "" }
```

端口默认 `8765`，如果 Windows 配置改过端口，这里也要对应修改。
查看 Windows 安装目录里的 `agentbeacon.json`：如果它的 `token` 非空，
这里填写完全相同的值；Windows 免鉴权时才保留示例中的空字符串。
其它电脑不能用 `127.0.0.1` 指向 Windows；WSL 也请填写已经确认可达的 Windows 地址。
同一局域网内，可在 Windows 的 PowerShell 执行 `ipconfig`，查找当前正在使用的
有线或无线网卡的「IPv4 地址」；不要把 WSL 等虚拟网卡地址当成局域网地址。
在 nano 中按 Ctrl+O、回车保存，再按 Ctrl+X 退出。

### 4. 安装插件

回到 **AgentBeacon 项目文件夹**的终端，粘贴执行：

```bash
agy plugin validate --strict ./plugins/antigravity &&
agy plugin install ./plugins/antigravity &&
agy plugin list
```

最后的列表中应出现 **`agentbeacon-antigravity`**。
校验成功时，提示没有 logo 只是使用默认图标，不影响功能。
`&&` 表示上一条命令成功后才执行下一条；如果报错，先处理报错再继续。
如果提示已安装，按下面「更新已有插件」操作。

### 5. 重启并确认生效

1. 退出旧的 Antigravity 会话。
2. 在终端执行 `agy`，重新启动 Antigravity。
3. **在 `agy` 聊天框里输入 `/hooks`**，确认能看到 `agentbeacon` hooks。
4. 发一个正常任务：处理时应亮蓝灯，完成后应变绿。任务很短时，蓝灯可能一闪而过。

`agy plugin list` 只能确认插件已安装，还需要检查配置和实际灯的变化。
普通权限审批暂不能可靠触发黄灯，具体见下面的能力边界。

## 更新已有插件

**只执行 `git pull` 不会替换已经安装的插件副本。**
需要先更新源码，再重新安装，最后重启 Antigravity。
此次 CLI 适配更新无需重新安装 Windows 程序。

1. 退出旧的 `agy` 会话，在原来下载的 **AgentBeacon 文件夹**打开终端。
2. 粘贴以下命令。命令会先拉取并验证新文件，再卸载旧插件、安装新副本，
   **不会删除独立保存的 `~/.agentbeacon.json` 配置**：

```bash
git pull --ff-only &&
agy plugin validate --strict ./plugins/antigravity &&
agy plugin uninstall agentbeacon-antigravity &&
agy plugin install ./plugins/antigravity &&
agy plugin list
```

3. 列表出现 `agentbeacon-antigravity` 后，在终端执行 `agy` 重新启动，
   再在聊天框里输入 `/hooks` 检查。

如果还没有安装过插件，跳过卸载，直接执行「首次安装」第 4 步的命令。
如果 `git pull` 提示本地改动或更新失败，先处理提示，后面的命令会停止执行。
如果之前下载的是 ZIP 压缩包而非 Git 仓库，重新下载并解压最新源码，
在新解压的 AgentBeacon 文件夹打开终端，跳过 `git pull`，
执行校验、卸载、安装和列出插件这四条命令。

## 常见问题

| 现象 | 怎么处理 |
| --- | --- |
| `agy` 或 `python3` 提示找不到命令 | 先安装对应软件，重新打开终端，再检查版本。 |
| 找不到 `plugins/antigravity` | 回到包含 `README.md` 和 `plugins` 的项目根目录，并确认源码已更新。 |
| 提示插件已经安装 | 按「更新已有插件」先卸载旧副本，再安装新副本。 |
| 提示插件未安装，或插件列表为空 | 执行「首次安装」第 4 步；拉取代码本身不会安装插件。 |
| 插件处于禁用状态 | 终端执行 `agy plugin enable agentbeacon-antigravity`，然后重启 `agy`。 |
| `/hooks` 中没有 `agentbeacon` | 先检查插件列表并重启旧会话；`/hooks` 要在 `agy` 内输入，不是在 Bash 输入。 |
| hooks 已加载，但没有灯 | 确认 Windows Receiver 和 Indicator 都在运行，再检查 Windows IP、端口、网络和两端 token 是否一致。 |
| 修改配置后似乎无效 | 检查 `AGENTBEACON_URL`、`AGENTBEACON_TOKEN`、`AGENTBEACON_CONFIG` 是否覆盖了文件配置；求助时不要公开 token。 |
| 权限审批时没有黄灯 | 当前能力限制；黄色只覆盖 `ask_question` 工具等待回答。 |

## 环境变量与代理

环境变量 `AGENTBEACON_URL` / `AGENTBEACON_TOKEN` 优先于配置文件，
`AGENTBEACON_CONFIG` 可选择其它文件。继承终端的代理配置，支持
`no_proxy` / `NO_PROXY` 中的 IPv4、IPv6 CIDR 网段。
修改导出的环境变量后，在设置了新变量的终端里重新启动 `agy`。

临时停用：`agy plugin disable agentbeacon-antigravity`。
卸载：`agy plugin uninstall agentbeacon-antigravity`。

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
