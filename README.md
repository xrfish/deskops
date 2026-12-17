# 云枢桌面运维（DeskOps）v0.7.0

> 企业级 AI 桌面运维平台：服务端控制面 + Web 管理后台 + MCP 接入 + 员工端 + 管理端。
> 支持中性商业白标，后台可改成任意客户品牌，并可一键生成内置服务器地址与品牌的客户端 exe。

**开发者：xrfish** ｜ **版权：Copyright (c) 2026 xrfish** ｜ **开源协议：MIT License**

> 版权声明：任何使用、复制、修改、分发（含商业使用）均须保留 `LICENSE`、`NOTICE` 与源码版权声明，不得删除版权信息。详见 [LICENSE](LICENSE) 与 [NOTICE](NOTICE)。

---

## 1. 功能组成

| 组件 | 说明 |
| --- | --- |
| 服务端控制面 | FastAPI + WebSocket `/agent/ws` + Streamable HTTP MCP `/mcp` + SQLite |
| Web 管理后台 | `/admin`：节点、协助会话、问题类型、品牌与客户端生成、MCP 授权/拉黑、审计、Token 轮换 |
| MCP 接入端 | 供支持 MCP 的 AI 客户端接入；设备独立凭证，默认未授权不可用，可吊销/拉黑 |
| 员工端 `DeskOpsAgent.exe` | 系统托盘程序：申请协助、确认弹窗、远程桌面采集、处理结果弹窗、开机自启 |
| 管理端 `DeskOpsAdmin.exe` | 待处理协助提醒、打开员工远程桌面、发送处理结果、MCP 授权管理、开机自启 |

技术栈：服务端 Python 3 + FastAPI + uvicorn + SQLite；Windows 客户端 C#（.NET Framework 4.8 WinForms）。

---

## 2. Linux 一键部署（默认）

目标环境：Linux 服务器（root / sudo），已安装 `python3`、`python3-venv`、`systemd`。

```bash
# 解压后进入部署包目录
sudo bash deploy/install.sh
```

脚本会自动完成：

1. 安装服务端到 `/opt/deskops-agent`，创建 Python 虚拟环境并安装依赖；
2. 自动探测本机 IP 生成 `public_base_url`（`http://本机IP:8095`）；
3. 自动生成管理员密码与主 MCP Token 并打印；
4. 注册并启动 `deskops-agent` systemd 服务（开机自启）；
5. 收紧数据、配置与日志权限；
6. 健康检查并输出管理后台地址。

常用可选参数：

```bash
sudo bash deploy/install.sh \
  --server-url http://YOUR_SERVER_IP:8095 \
  --port 8095 \
  --dns-servers "8.8.8.8" \
  --test-domains "portal.example.com,oa.example.com"
```

- `--server-url`：对外访问地址（反向代理 HTTPS 时填 `https://你的域名`）；
- `--admin-password` / `--mcp-token`：指定初始密码/Token（不传则随机生成，升级时保留旧值）；
- `--migrate-from /old/dir`：从旧目录迁移数据库与配置；
- 防火墙放行 TCP 8095（或仅放行 HTTPS 反向代理）。

部署后访问 `http://服务器IP:8095/admin` 登录，进入「品牌与客户端生成」修改品牌、上传/保留模板并生成员工端与管理端 exe。

管理端开机自启：登录管理端后，主界面顶部有「开机自启：已开启/已关闭」按钮，托盘右键菜单和「设置」页也可切换；网页后台首页「运行设置」可统一开关，保存后在线的管理端 2 秒内自动同步并写入 Windows 当前用户启动项（以 `--minimized` 托盘启动）。

> 也可在 Windows 服务端使用 `deploy/install-windows.ps1`（管理员 PowerShell），但生产推荐 Linux。

---

## 3. MCP 接入

1. 在员工/IT 电脑执行后台「AI 接入」给出的 PowerShell 命令，脚本自动生成设备凭证并等待管理员审批；
2. 管理员在 Web 后台或桌面管理端「MCP 授权」中「授权通过」；
3. 脚本将 MCP 地址写入本机 AI 客户端的 `mcp.json`（自动备份旧文件）；
4. 重启 AI 客户端即可使用。

安全控制：未授权/拒绝/吊销/拉黑设备调用 `/mcp` 一律 401/403；支持按设备/机器指纹拉黑、解除拉黑、主 Token 轮换；关键操作写入审计日志。

---

## 4. 安全建议

- 首次部署后立即修改默认管理员密码，妥善保管 `config.json`（权限 600）；
- 跨网段或公网访问请前置 Nginx/Caddy HTTPS 反向代理（客户端支持 `wss://`，HTTPS 下 Cookie 自动带 Secure）；
- 限制 `/health`、`/metrics` 仅运维/监控网段访问；
- 定期备份 `/opt/deskops-agent/data/opsagent.db` 与 `config.json`，并按需归档审计日志；
- 不要将真实生产配置（`config.json`、数据库、日志、带品牌的生成客户端）提交进仓库。

---

## 5. 从源码编译 Windows 客户端（.NET Framework 4.8）

```powershell
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /optimize+ /win32icon:brand\icon.ico /out:server\templates\DeskOpsAgent.exe `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Management.dll /r:System.Core.dll client\DeskOpsAgent.cs
& $csc /nologo /target:winexe /optimize+ /win32icon:brand\icon.ico /out:server\templates\DeskOpsAdmin.exe `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll admin-client\DeskOpsAdmin.cs
```

生成带服务器地址与品牌的客户端无需重新编译：后台在模板 exe 尾部追加引导数据（JSON + 长度 + `DSKBOOT1` 魔数），客户端启动时自动读取。仓库内的中性模板以 `server/templates/*.exe.b64` 文本保存，`deploy/install.sh` 部署时会自动还原为 exe；重新编译后可覆盖生成。

---

## 6. 自动化测试

测试脚本位于 `tests/`，默认连接本地测试服务 `http://127.0.0.1:18095`（需先按脚本内约定配置测试 `config.json` 启动服务端）：

```bash
python tests/test_v070_api.py        # 接口、白标、授权/拉黑、Token 轮换
python tests/test_v070_audit.py      # 认证、限流、安全头、参数校验（需全新测试库）
python tests/test_v070_ws_flow.py    # WebSocket 协助流程闭环（需全新测试库）
```

---

## 7. 开源协议与版权

- 开发者：**xrfish**
- 版权：**Copyright (c) 2026 xrfish. All rights reserved.**
- 协议：**MIT License**
- 版权保留要求：使用、复制、修改、分发本项目或衍生作品时，必须保留 `LICENSE`、`NOTICE` 及源码版权声明，**不得删除版权信息**。
