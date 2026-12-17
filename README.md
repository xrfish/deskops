# 云枢桌面运维 DeskOps v0.8.4

**开发者 / Author：xrfish** ｜ **版权 / Copyright：Copyright (c) 2026 xrfish** ｜ **协议 / License：MIT License**

> 版权保留要求：任何使用、复制、修改、分发（含商业使用）均须保留 `LICENSE`、`NOTICE` 及源码版权声明，不得删除版权信息。
> Copyright notice MUST be retained in all copies, modifications and distributions. See [LICENSE](LICENSE) and [NOTICE](NOTICE).

---

## 中文说明

### 1. 这是什么

**云枢桌面运维（DeskOps）** 是一套面向企业 IT 部门的 **AI 桌面运维与远程协助平台**，不是无感远控或木马程序。它把下面几件事组合成一套可部署、可白标、可审计的系统：

- 员工 Windows 电脑运行托盘客户端，可主动「申请协助」或由 AI 发起协助请求；
- IT 的 AI（支持 MCP 的客户端，如 WorkBuddy / Claude / 其他 Agent）通过受控的 MCP 接口读取申请、发起会话、执行白名单诊断动作、下发处理结果；
- IT 管理员通过 Web 管理后台和 Windows 管理端实时接收提醒、审核设备、授权/吊销/拉黑 MCP 设备、查看审计日志；
- 管理员或 AI 可以按规范编写「能力包（规则集）」，后台下发到指定电脑，**员工确认接收后才生效**，并能持续更新、随时撤销。

核心原则：**员工知情、显式同意、最小权限、白名单执行、全程审计、可随时断开。**

### 2. 组件与架构

| 组件 | 技术 / 形态 | 作用 |
| --- | --- | --- |
| 服务端控制面 | Python 3 + FastAPI + uvicorn + SQLite | REST API、WebSocket `/agent/ws`（员工端长连接）、Streamable HTTP MCP `/mcp`、品牌与客户端生成、通知渠道、能力包与审计 |
| Web 管理后台 | `/admin` 单页 Web | 节点、协助申请、会话、员工电脑注册审核、MCP 授权/吊销/拉黑、问题类型、通知渠道、品牌 Logo 与客户端生成、能力包规则集、运行设置、审计日志 |
| MCP 接入端 | HTTP `/mcp`（Streamable HTTP） | 供支持 MCP 的 AI 接入；支持主 Token 与设备独立凭证；设备默认待授权，后台可吊销/拉黑/解除拉黑 |
| 员工端 | Windows C# WinForms 托盘程序 `DeskOpsAgent.exe` | 自动注册（托盘闪烁等待授权）、申请协助、确认弹窗、能力包接收确认与同步、白名单动作执行、远程桌面采集、处理结果展示、关于窗口（版本号/版权）、开机自启、自动更新 |
| 管理端 | Windows C# WinForms 程序 `DeskOpsAdmin.exe` | 轮询提醒、弹窗/托盘气泡/提示音、复制协助说明、查看远程桌面、发送处理结果、节点直管、MCP 授权、设置（含开机自启） |
| 能力包引擎 | 服务端规则集 + 客户端本地规则执行 | 规则集只编排白名单基础动作；下发 → 员工确认 → 生效；拒绝/未确认/撤销/版本不一致均不可执行 |

### 3. 主要功能

**员工端与协助流程**

- 员工托盘右键可「申请协助」，问题类型与弹窗文案由管理后台配置；
- 管理端与 Web 后台实时显示待处理申请；所有已启用的通知渠道会收到提醒；
- AI 发起协助会话时，员工端弹窗由员工「允许协助 / 拒绝」；选中「直管（免确认）」的电脑可免弹窗确认（可在员工端托盘或后台随时切换）；
- 已允许的会话内只允许执行白名单动作：`sys_info`、`net_diag`、`port_test`、`installed_apps`、`dns_flush`、`dns_set_dhcp`、`dns_set_company`；DNS 修改类动作默认还会二次确认；
- 支持人工远程桌面：员工端顶部有悬浮条「断开协助」，员工随时可断开；
- 处理完成后，管理端/AI 以「问题是什么 / 怎么出现的 / 怎么解决的」三段式结果推送回员工端；
- 员工端支持查看节点信息、同步能力包、查看已接收能力包、直管开关、断开当前协助；
- 员工端托盘菜单「关于」展示客户端版本号、节点与服务器信息、功能说明及开源版权声明（Copyright (c) 2026 xrfish，MIT License）。

**MCP 安全管理**

- 设备注册获得 `client_id` / `secret`，初始为 `pending`，必须由管理员「授权通过」才能调用 `/mcp`；
- 支持吊销、重新授权、按设备/机器指纹拉黑与解除拉黑；同机器指纹重新注册会被黑名单拦截；
- 支持主 MCP Token 轮换、按设备/按 IP 限流、关键操作审计；
- MCP 工具：`desktop_list_nodes`、`desktop_get_help_request`、`desktop_request_session`、`desktop_session_status`、`desktop_list_actions`、`desktop_list_capabilities`、`desktop_run_action`、`desktop_submit_result`、`desktop_close_session`。

**能力包 / 功能规则集（可配置、可更新、需确认）**

- 管理员或 AI 在 Web 后台「能力包」中按 JSON 规范编写规则集（也可通过后台 HTTP API 创建/更新/下发）；
- 服务端校验动作白名单与参数，不允许任意脚本或命令；
- 下发后保存在 `node_capabilities`，状态为「待员工确认」；在线客户端立即收到确认弹窗，离线客户端重连后自动同步或由员工在托盘点「同步能力包」主动拉取；
- 员工点击「接收并使用」后，规则集才保存到本机 `%LOCALAPPDATA%\DeskOpsAgent\capabilities.json` 并上报 `accepted`；点「暂不接收」或关闭窗口则为 `rejected`，不落盘、不生效；
- 服务端执行能力包动作前再次检查该节点 `accepted` 且版本一致；员工端执行前也会校验本地已接收版本与规则；任一侧不满足都拒绝；
- 能力包更新版本或重新下发时，必须重新由员工确认；管理员「撤销」或「删除」后会通知在线客户端立即移除；
- MCP 可用动作名为 `cap:<能力包ID>:<规则ID>`，需在会话已允许后通过 `desktop_run_action` 调用。

规则集 JSON 规范（`schema: 1`）：

```json
{
  "schema": 1,
  "description": "办公网络与软件环境一键体检",
  "author": "信息部 / AI",
  "requires_confirm": true,
  "rules": [
    {
      "id": "office_net_check",
      "name": "办公网络一键体检",
      "description": "采集系统信息并诊断内网域名解析",
      "steps": [
        { "action": "sys_info", "label": "系统信息" },
        {
          "action": "net_diag",
          "label": "网络诊断",
          "params": { "domains": ["oa.example.com", "portal.example.com"] }
        }
      ]
    },
    {
      "id": "software_list",
      "name": "软件与系统清单",
      "description": "读取已安装软件清单和系统信息",
      "steps": [
        { "action": "installed_apps", "label": "软件清单" },
        { "action": "sys_info", "label": "系统信息", "continue_on_error": true }
      ]
    }
  ]
}
```

- 每条规则 `id`：小写字母开头，仅限小写字母/数字/下划线，长度 2-40；
- 每步 `action` 仅允许：`sys_info`、`net_diag`、`port_test`、`installed_apps`、`dns_flush`、`dns_set_dhcp`、`dns_set_company`；
- `net_diag.params.domains` 最多 5 个域名；`port_test.params` 需 `host`、`port`（可选 `timeout_ms` 500-5000）；`dns_set_company` 使用服务端 `config.json` 的 `dns_servers`；
- 包含 `dns_set_dhcp` / `dns_set_company` 时自动强制 `requires_confirm=true`；
- 规则最多 20 条、每条最多 8 步；可设置 `continue_on_error` 决定某步失败后是否继续。

**通知渠道（全部配置化，不内置任何厂商）**

- 支持钉钉、企业微信、飞书、邮件（SMTP）四类渠道，在 Web 后台「通知渠道配置」中分别勾选启用、填写参数、保存并「发送测试」；
- 钉钉支持「群机器人 Webhook（可选加签密钥）」和「企业内部机器人单聊（AppKey/AppSecret/RobotCode/接收人 UserId）」两种模式；
- 企业微信：群机器人 Webhook；
- 飞书：自定义机器人 Webhook（可选签名密钥）；
- 邮件：SMTP 服务器、端口、SSL / STARTTLS / 不加密、账号密码、发件人、收件人（逗号分隔）、主题前缀；
- 员工提交协助申请时，按已启用渠道逐个发送；某个渠道失败不影响其它渠道，并记录审计；
- 接口返回时密钥/密码脱敏，编辑时留空表示保持已保存值不变（输入 `__CLEAR__` 可清除）；
- 管理端桌面程序自身的弹窗/托盘气泡/提示音提醒仍然保留，与服务端通知渠道互为兜底。

**品牌白标与 Logo**

- 后台可配置品牌名称、简称、公司名称、支持部门、主色、页脚、复制协助说明模板、是否允许管理端/员工端开机自启；
- 支持**上传品牌 Logo**（PNG / JPG / GIF / ICO / WEBP，≤ 2MB），服务端保存并通过 `/brand/logo` 提供访问，Web 后台与 Windows 员工端/管理端会加载该 Logo 作为品牌标识/托盘图标；也可以手动填写 Logo URL 或一键清除；
- 保存品牌后可在后台一键生成员工端/管理端 exe：在模板末尾写入服务器地址与品牌引导数据（`DSKBOOT1`），无需重新编译。

**管理端桌面程序**

- 实时轮询待处理协助、自动注册审核、MCP 授权申请；
- 支持复制带品牌名称与节点 ID 的「协助说明」，弹窗提醒与提示音；
- 可打开会话远程桌面、发送三段式处理结果、设置/取消节点「直管（免确认）」、审核/授权/拉黑 MCP 设备、查看审计；
- **开机自启在「设置」页配置**：勾选「随 Windows 登录自动启动管理端」并保存，即同步服务端运行设置并写入当前用户启动项（`--minimized` 托盘启动）；网页后台首页「运行设置」也可切换并同步。

### 4. Linux 一键部署（推荐）

目标环境：Linux 服务器（root / sudo），已安装 `python3`、`python3-venv`、`systemd`。默认端口 `8095`，安装目录 `/opt/deskops-agent`。

```bash
sudo bash deploy/install.sh
```

可选参数：

```bash
sudo bash deploy/install.sh \
  --server-url http://YOUR_SERVER_IP:8095 \
  --port 8095 \
  --dns-servers "10.0.0.10" \
  --test-domains "portal.example.com,oa.example.com" \
  --admin-password "请改成强密码" \
  --mcp-token "可选自定义Token"
```

脚本自动完成：创建虚拟环境安装依赖、写入配置、生成管理员密码与 MCP Token、注册并启动 `deskops-agent` systemd 服务、收紧权限、健康检查。升级时再次执行脚本并保留现有配置和数据库即可；详细人工步骤见 `人工一键安装说明.md`。

安装后访问 `http://服务器IP:8095/admin` 登录，按顺序配置：品牌与 Logo → 通知渠道 → 问题类型 → 运行设置 → 生成员工端/管理端 → 员工运行客户端并审核接入 → AI 通过设备凭证接入 MCP。Windows 服务器也可使用 `deploy/install-windows.ps1`，但生产推荐 Linux。

### 5. 从源码编译客户端（.NET Framework 4.8）

```powershell
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /optimize+ /win32icon:brand\icon.ico /out:server\templates\DeskOpsAgent.exe `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Management.dll /r:System.Core.dll client\DeskOpsAgent.cs
& $csc /nologo /target:winexe /optimize+ /win32icon:brand\icon.ico /out:server\templates\DeskOpsAdmin.exe `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll admin-client\DeskOpsAdmin.cs
```

仓库内中性模板以 `server/templates/*.exe.b64` 保存，`deploy/install.sh` 会还原为 exe。修改源码后重新编译并把 exe 转成对应的 base64 文件即可。

### 6. 自动化测试

```bash
python tests/test_v070_api.py http://127.0.0.1:18095 admin Test@12345   # 接口/白标/授权拉黑/Token 轮换
python tests/test_v070_ws_flow.py                                      # 员工端 WebSocket 协助流程闭环
python tests/test_v080_features.py 18095 deskops_testtoken             # 通知渠道/Logo/能力包下发确认执行撤销
```

测试默认连接本机临时服务（`18095`，测试账号 `admin` / `Test@12345`，主 Token `deskops_testtoken`），请使用独立测试库运行，勿指向生产数据。

### 7. 安全建议

- 首次部署立即修改默认管理员密码，妥善保管 `config.json`（权限 600）；
- 跨网段或公网访问请前置 Nginx/Caddy HTTPS 反向代理（客户端自动使用 `wss://`，Cookie 带 Secure）；
- 限制 `/health`、`/metrics` 仅监控网段访问；
- 定期备份 `/opt/deskops-agent/data/opsagent.db` 与 `config.json`，按需归档审计日志；
- 不要把真实 `config.json`、数据库、日志、带品牌的生成客户端提交进仓库；
- 能力包只编排白名单动作，且必须员工确认后才生效；不要为了让员工“省事”而绕过确认流程。

### 8. 开源协议与版权

- 开发者：**xrfish**
- 版权：**Copyright (c) 2026 xrfish. All rights reserved.**
- 协议：**MIT License**
- 使用、复制、修改、分发本项目或衍生作品时，必须保留 `LICENSE`、`NOTICE` 及源码版权声明，**不得删除版权信息**。

### 9. 生态接入与未来方向

**多 AI 工作平台接入**

DeskOps 不自建大模型，而是通过受控的 MCP 端点把桌面运维能力开放给 AI。任何支持 MCP 的 AI 客户端或办公工作平台都可以接入，例如 **OpenClaw、WorkBuddy、豆包工作、千问办公** 等；平台只负责理解和编排，真正的执行仍受设备凭证、管理员授权、员工确认、动作白名单和审计日志约束。设备未授权、被吊销或被拉黑时无法调用 `/mcp`。

**从 AI 辅助到 AI 自主运维的演进路线**

- **问题库 / 知识库沉淀**：把每次协助申请、诊断结果、执行动作、处理结论结构化为可检索的案例，逐步形成企业自己的桌面运维知识库；
- **自动诊断与处置建议**：AI 结合问题库与能力包，对常见问题自动给出根因判断、处置步骤和风险提示，先在白名单内执行只读诊断，再按策略推进变更；
- **常用能力包模板库**：沉淀网络体检、软件清单、DNS 修复、打印机排查等可复用规则集，由人工或 AI 按规范生成并持续迭代；
- **自动巡检与主动运维**：定时拉取终端健康信息、发现异常趋势并提前提醒，把“员工报修”变成“系统先发现”；
- **受控自动处置闭环**：在员工确认或管理员直管策略允许的前提下，由 AI 执行低风险自愈动作，高风险动作保留人工审批与回滚路径；
- **多平台协同与开放生态**：同一套 MCP 权限、能力包和审计体系服务多个 AI 平台与工作入口，避免被单一厂商锁定。

核心底线不变：**AI 可以越来越自主，但权限边界、员工知情、可撤销和全程审计必须始终保留。**

---

## English Documentation

### 1. What is DeskOps?

**DeskOps** is an enterprise **AI-assisted desktop operations and remote support platform** for IT teams. It is **not** a stealth RAT or backdoor: every support session, action and capability pack is consent-based, whitelisted, auditable and revocable.

It combines:

- a **control plane server** (REST APIs, WebSocket `/agent/ws`, Streamable HTTP MCP `/mcp`, SQLite, audit log);
- a **Web admin console** at `/admin` for nodes, help requests, sessions, device enrollment, MCP authorization/revocation/blacklisting, problem types, notification channels, branding/logo, generated Windows clients, capability packs (rule sets), runtime settings and audits;
- an **MCP endpoint** for MCP-capable AI clients (e.g. WorkBuddy / Claude / other agents), with per-device credentials and admin approval;
- a **Windows tray agent** (`DeskOpsAgent.exe`) for employees: request help, confirm sessions/actions, accept or reject capability packs, execute whitelisted diagnostic actions, opt-in remote desktop, receive case results;
- a **Windows desktop admin console** (`DeskOpsAdmin.exe`) for IT staff: live alerts, popup/tray/sound reminders, copy help text, remote desktop view, submit structured results, node direct-managed switch, MCP approvals and settings;
- a **capability pack / rule-set engine**: versioned rule sets authored by humans or AI, pushed to selected nodes, **effective only after the employee explicitly accepts them on the client**, with server-side and client-side enforcement.

### 2. Core components

| Component | Technology | Purpose |
| --- | --- | --- |
| Control plane | Python 3 + FastAPI + uvicorn + SQLite | API, WebSocket agent channel, MCP server, branding, notification channels, capability packs, audit |
| Web admin console | `/admin` single-page app | Nodes, help requests, sessions, enrollment review, MCP clients, problem types, notifications, brand & logo, client builder, capability packs, runtime settings, audit logs |
| MCP endpoint | Streamable HTTP `/mcp` | AI integration with main token or per-device credentials; pending devices require admin approval; revocable/blacklistable |
| Employee agent | Windows C# WinForms tray app `DeskOpsAgent.exe` | Auto enrollment, help request, consent dialogs, capability pack confirmation/sync, whitelisted actions, remote desktop capture, case result UI, auto-start |
| Admin console | Windows C# WinForms app `DeskOpsAdmin.exe` | Polling alerts, toast/tray/sound reminders, copy help text, remote desktop, three-part case result, direct-managed toggle, MCP approvals, settings including auto-start |
| Capability engine | Server-validated JSON rule sets + local client execution | Composes whitelisted primitives only; push → employee accept → active; pending/rejected/revoked/outdated never execute |

### 3. Features in detail

**Employee & session workflow**

- The agent registers itself with a node ID and access token; auto-enrollment requires admin approval before the node goes online.
- Employees can submit a help request from the tray with admin-configurable problem types and form copy.
- AI requests a support session; the employee sees an **Allow / Deny** dialog. For nodes marked **Direct Managed (免确认)** by the admin or toggled in the tray, session and sensitive-action dialogs are skipped (still visible and revocable).
- Inside an accepted, non-expired session, only whitelisted built-in actions are allowed: `sys_info`, `net_diag`, `port_test`, `installed_apps`, `dns_flush`, `dns_set_dhcp`, `dns_set_company`. DNS changes require an additional confirmation unless direct-managed.
- Opt-in remote desktop shows a top banner with **Disconnect** so the employee can end sharing instantly.
- Completion results use a three-part structure (**what the problem was / how it happened / how it was solved**) and are pushed to the employee client.
- Tray menu: request help, disconnect session, node info, sync capability packs, view accepted capability packs, direct-managed toggle, exit.

**MCP security**

- Each device registers with a `client_id` and `secret`, starts in `pending`, and cannot call `/mcp` until an admin approves it.
- Devices can be revoked, re-authorized, blacklisted by device or machine fingerprint (re-registration blocked while blacklisted) and unblacklisted.
- Main MCP token rotation, rate limiting, audit logging, and session-bound action execution.
- MCP tools: `desktop_list_nodes`, `desktop_get_help_request`, `desktop_request_session`, `desktop_session_status`, `desktop_list_actions`, `desktop_list_capabilities`, `desktop_run_action`, `desktop_submit_result`, `desktop_close_session`.

**Capability packs / configurable rule sets (human- or AI-authored)**

- Authored as JSON (`schema: 1`) in the Web admin **Capability Packs** panel or via admin HTTP API; validated server-side; arbitrary commands/scripts are rejected.
- Admin pushes a pack to one or more nodes; the server stores a per-node snapshot with status `pending`.
- Online clients receive a confirmation dialog immediately; offline clients receive it on reconnect or via tray **Sync Capability Packs** (active pull). The client also syncs on connect.
- If the employee clicks **Accept & Use**, the pack is stored locally at `%LOCALAPPDATA%\DeskOpsAgent\capabilities.json` and reported `accepted`. **Decline** or closing the dialog marks it `rejected`: nothing is persisted or activated.
- Before dispatching a capability action, the server verifies the node has `accepted` the exact pack version and that the pack is still enabled; the client verifies its locally accepted copy and rule before executing. Either side failing rejects the action.
- Updating a pack or re-pushing forces re-confirmation by the employee. Revoking or deleting a pack sends a `capability_revoke` message to online clients and removes the local copy.
- MCP action name format: `cap:<pack_id>:<rule_id>`, callable through `desktop_run_action` inside an accepted session.

Rule-set JSON schema (`schema: 1`):

```json
{
  "schema": 1,
  "description": "Office network & software environment check",
  "author": "IT / AI",
  "requires_confirm": true,
  "rules": [
    {
      "id": "office_net_check",
      "name": "Office network check",
      "description": "Collect system info and test DNS resolution",
      "steps": [
        { "action": "sys_info", "label": "System info" },
        {
          "action": "net_diag",
          "label": "Network diagnostics",
          "params": { "domains": ["oa.example.com", "portal.example.com"] }
        }
      ]
    }
  ]
}
```

- Allowed step actions: `sys_info`, `net_diag`, `port_test`, `installed_apps`, `dns_flush`, `dns_set_dhcp`, `dns_set_company`.
- `net_diag` accepts up to 5 domains; `port_test` requires `host` and `port` (optional `timeout_ms` 500–5000); `dns_set_company` uses `dns_servers` from server `config.json`.
- Packs containing DNS-changing actions are forced to `requires_confirm: true`.
- Limits: up to 20 rules per pack, 2–40 char lower-case IDs, up to 8 steps per rule; `continue_on_error` controls whether subsequent steps run after a failure.

**Configurable notifications (no built-in vendor)**

- Four independently configurable channels in the Web admin: **DingTalk**, **WeCom (企业微信)**, **Feishu (飞书)**, **Email (SMTP)**.
- DingTalk supports group robot Webhook (with optional HMAC sign secret) and enterprise internal robot direct message (AppKey / AppSecret / RobotCode / receiver UserIds).
- WeCom uses a group robot Webhook; Feishu uses a custom bot Webhook with optional signature secret.
- Email supports SMTP host/port, SSL / STARTTLS / plain, username/password, from, comma-separated recipients, subject prefix.
- Each channel has an enable switch and **Send test** button. On help requests, all enabled channels are attempted independently; failures are audited and do not block others.
- Secrets/passwords are masked in API responses; leaving a secret blank while saving preserves the existing value (`__CLEAR__` clears it).
- Desktop admin local reminders (popup/tray balloon/sound) remain as an independent fallback.

**White-label branding & logo**

- Configure brand name, short name, company name, support department, primary color, footer, copy-help template, and server-side auto-start preferences for admin/agent clients.
- Upload a brand logo (PNG / JPG / GIF / ICO / WEBP, ≤ 2 MB). It is stored server-side, served at `/brand/logo`, shown in the Web console, and loaded by Windows agent/admin as the tray/window icon. A logo URL can also be entered manually or cleared.
- Client builder appends server URL + brand boot data (`DSKBOOT1`) to the template exe, so branded employee/admin installers can be generated without recompiling.

**Desktop admin console**

- Polls for help requests, enrollment requests and MCP authorization requests; popup, tray balloon and sound alerts.
- Copy-help text includes brand name and node ID.
- Remote desktop viewer, three-part case result submission, node direct-managed toggle, MCP device approval/blacklist, audit view.
- **Auto-start lives in the Settings tab**: check “Start admin console automatically on Windows logon”, then Save. This syncs the server runtime setting and writes the current-user startup entry (`--minimized`, tray mode). The Web admin “Runtime Settings” card can also toggle it and sync back.

### 4. Quick start (Linux, recommended)

Requirements: Linux with `python3`, `python3-venv`, `systemd`, root/sudo. Default port `8095`, install directory `/opt/deskops-agent`.

```bash
sudo bash deploy/install.sh
```

Optional flags:

```bash
sudo bash deploy/install.sh \
  --server-url http://YOUR_SERVER_IP:8095 \
  --port 8095 \
  --dns-servers "10.0.0.10" \
  --test-domains "portal.example.com,oa.example.com" \
  --admin-password "Use-A-Strong-Password" \
  --mcp-token "optional-custom-token"
```

The script installs dependencies in a virtualenv, writes config, generates random admin password and MCP token, registers the `deskops-agent` systemd service, tightens permissions and runs a health check. Re-running upgrades while keeping existing config/database. See `人工一键安装说明.md` for the manual/one-click package steps. Windows server deployment is available via `deploy/install-windows.ps1`, but Linux is recommended for production.

After install, open `http://SERVER_IP:8095/admin`, then configure in order: brand & logo → notification channels → problem types → runtime settings → generate employee/admin clients → approve enrolled employee computers → authorize MCP devices via the PowerShell registration command.

### 5. Build Windows clients (.NET Framework 4.8)

```powershell
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /optimize+ /win32icon:brand\icon.ico /out:server\templates\DeskOpsAgent.exe `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Management.dll /r:System.Core.dll client\DeskOpsAgent.cs
& $csc /nologo /target:winexe /optimize+ /win32icon:brand\icon.ico /out:server\templates\DeskOpsAdmin.exe `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll admin-client\DeskOpsAdmin.cs
```

Neutral template binaries are stored as `server/templates/*.exe.b64` and restored to `.exe` by `deploy/install.sh`.

### 6. Tests

```bash
python tests/test_v070_api.py http://127.0.0.1:18095 admin Test@12345
python tests/test_v070_ws_flow.py
python tests/test_v080_features.py 18095 deskops_testtoken
```

Tests target a local temporary server on port 18095 with test credentials; use an isolated test database, never production data.

### 7. Security notes

- Change the default admin password immediately; protect `config.json` (mode 600).
- Use an HTTPS reverse proxy (Nginx/Caddy) for untrusted networks; clients switch to `wss://` and secure cookies automatically.
- Restrict `/health` and `/metrics` to monitoring networks.
- Back up `/opt/deskops-agent/data/opsagent.db` and `config.json`; archive audit logs as needed.
- Never commit real `config.json`, databases, logs or branded generated clients.
- Capability packs only compose whitelisted actions and must be accepted by the employee; do not bypass the confirmation flow.

### 8. License & copyright

- **Author / Developer:** xrfish
- **Copyright:** Copyright (c) 2026 xrfish. All rights reserved.
- **License:** MIT License
- The `LICENSE`, `NOTICE` and source copyright notices **must be retained** in all copies, modifications and distributions.

### 9. Ecosystem integration & roadmap

**Bring your own AI platform**

DeskOps does not bundle an LLM. It exposes desktop operations capabilities to AI through a governed MCP endpoint. Any MCP-capable AI client or workplace platform can connect, for example **OpenClaw, WorkBuddy, Doubao Work, Qianwen Office** and others. The platform handles understanding and orchestration; execution remains constrained by device credentials, admin authorization, employee consent, whitelisted actions and audit logs. Pending, revoked or blacklisted devices cannot call `/mcp`.

**Roadmap: from AI-assisted to supervised autonomous operations**

- **Case library / knowledge base:** structure every help request, diagnostic result, action and resolution into searchable cases, building an enterprise-specific desktop operations knowledge base;
- **Automated diagnosis & remediation guidance:** combine the case library and capability packs to suggest root causes, remediation steps and risk notes; start with whitelisted read-only diagnostics, then advance to changes under policy;
- **Capability pack template library:** reusable rule sets for network checks, software inventory, DNS repair, printer troubleshooting and more, authored by humans or AI and continuously versioned;
- **Scheduled inspection & proactive operations:** periodically collect endpoint health signals, detect anomalies early and shift from “employee reports a ticket” to “the system finds it first”;
- **Controlled remediation loop:** AI executes low-risk self-healing actions when employee consent or a direct-managed policy allows it; high-risk changes keep human approval and rollback paths;
- **Multi-platform collaboration & open ecosystem:** one MCP authorization model, capability pack format and audit trail serving multiple AI platforms and entry points, avoiding single-vendor lock-in.

The bottom line stays unchanged: **AI can become more autonomous, but permission boundaries, employee awareness, revocability and full auditability must always remain.**