#!/usr/bin/env python3
# DeskOps (云枢桌面运维)
# Copyright (c) 2026 xrfish. All rights reserved.
# Licensed under the MIT License. The copyright notice and this permission notice must be retained.
# -*- coding: utf-8 -*-
"""云枢桌面运维（DeskOps）· 控制面 + MCP 服务

商业化白标桌面运维控制面：员工端 Windows 代理通过 WebSocket 主动连入本服务；
运维 AI 通过 Streamable HTTP MCP（POST /mcp）调用工具发起协助会话并执行白名单动作。
品牌名称、Logo、支持部门等均可在管理后台配置，默认品牌为「云枢桌面运维」。
"""
from __future__ import annotations

import asyncio
import hashlib
import hmac
import json
import os
import re
import secrets
import sqlite3
import struct
import subprocess
import threading
import time
import uuid
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple
from urllib.parse import urlencode

from fastapi import FastAPI, Request, WebSocket, WebSocketDisconnect
from fastapi.responses import FileResponse, HTMLResponse, JSONResponse, Response
import uvicorn

VERSION = "0.7.0"
BASE = Path(
    os.environ.get("DESKOPS_HOME")
    or os.environ.get("HKOPS_HOME")
    or ("/opt/hkops-agent" if Path("/opt/hkops-agent/app.py").exists() else "/opt/deskops-agent")
)
CFG_PATH = Path(os.environ.get("DESKOPS_CONFIG") or os.environ.get("HKOPS_CONFIG") or str(BASE / "config.json"))
DATA_DIR = BASE / "data"
DB_PATH = DATA_DIR / "opsagent.db"
TEMPLATES_DIR = BASE / "templates"
BUILDS_DIR = BASE / "builds"
STATIC_BRAND_DIR = BASE / "brand"


def load_cfg() -> Dict[str, Any]:
    default = {
        "host": "0.0.0.0",
        "port": 8095,
        "mcp_token": "",
        "public_base_url": "",
        "public_host": "",
        "admin_user": "admin",
        "admin_password": "ChangeMe@2026",
        "dns_servers": [],
        "test_domains": [],
        "trusted_proxies": ["127.0.0.1", "::1"],
        "session_request_ttl": 300,
        "session_ttl": 900,
        "action_timeout": 45,
        "help_request_ttl": 1800,
        "deployment_name": "",
    }
    try:
        if CFG_PATH.exists():
            with open(CFG_PATH, "r", encoding="utf-8") as fh:
                default.update(json.load(fh))
    except Exception:
        pass
    return default


CFG = load_cfg()


def save_cfg() -> None:
    tmp = CFG_PATH.with_name(CFG_PATH.name + ".tmp")
    tmp.write_text(json.dumps(CFG, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(str(tmp), str(CFG_PATH))
    try:
        os.chmod(str(CFG_PATH), 0o600)
    except Exception:
        pass


DNS_SERVERS = [str(x) for x in (CFG.get("dns_servers") or []) if str(x).strip()]
TEST_DOMAINS = [str(x).strip() for x in (CFG.get("test_domains") or []) if str(x).strip()][:5]

DATA_DIR.mkdir(parents=True, exist_ok=True)
DB_LOCK = threading.RLock()
DB = sqlite3.connect(str(DB_PATH), check_same_thread=False, timeout=15)
try:
    os.chmod(str(DB_PATH), 0o600)
except Exception:
    pass
DB.row_factory = sqlite3.Row
DB.execute("PRAGMA journal_mode=WAL")
DB.execute("PRAGMA synchronous=NORMAL")

DEFAULT_HELP_PROBLEM_TYPES = [
    ("网络打不开 / 网页无法访问", 0),
    ("DNS / 内网域名解析异常", 0),
    ("打印机问题（无法打印 / 乱打印）", 0),
    ("软件安装或卸载", 0),
    ("OA / 业务系统打不开", 0),
    ("电脑卡顿 / 系统异常", 0),
    ("其他问题（请在下方补充）", 1),
]
DEFAULT_HELP_FORM_SETTINGS = {
    "help_form_title": "申请远程协助",
    "help_form_prompt": "请选择遇到的问题类型，并补充说明（选填）：",
    "help_form_desc_label": "问题描述：",
    "help_form_desc_enabled": "1",
    "help_form_desc_required": "0",
    "help_form_other_require_desc": "1",
    "help_form_tip": "提示：提交后运维中心会收到提醒；请保持本客户端在线，运维 AI 会主动接入协助。",
    "help_form_consent_required": "1",
    "help_form_consent_text": "我同意运维中心在本次协助期间临时查看并操作我的电脑桌面，直到我点击断开协助。",
}

# 商业化白标默认配置：默认中性品牌「云枢桌面运维」，部署后可在管理后台改成客户品牌
DEFAULT_BRAND_SETTINGS = {
    "brand_name": "云枢桌面运维",
    "brand_short": "云枢",
    "company_name": "",
    "support_dept": "运维中心",
    "brand_primary": "#1D4ED8",
    "brand_logo_url": "",
    "brand_footer": "企业级 AI 桌面运维平台",
    "copy_help_text": "请通过{brand_name} MCP 查看节点 ID：{node_id} 的远程协助申请并接入协助。",
    "admin_autostart": "1",
    "agent_autostart": "1",
}

BRAND_SETTING_LIMITS = {
    "brand_name": 40,
    "brand_short": 12,
    "company_name": 80,
    "support_dept": 20,
    "brand_primary": 20,
    "brand_logo_url": 500,
    "brand_footer": 120,
    "copy_help_text": 300,
}
BOOTSTRAP_MAGIC = b"DSKBOOT1"
BUILD_KINDS = {
    "agent": {"template": "DeskOpsAgent.exe", "filename": "DeskOpsAgent", "label": "员工端"},
    "admin": {"template": "DeskOpsAdmin.exe", "filename": "DeskOpsAdmin", "label": "管理端"},
}


def init_db() -> None:
    with DB_LOCK:
        DB.executescript(
            """
            CREATE TABLE IF NOT EXISTS nodes (
                node_id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                employee_name TEXT NOT NULL DEFAULT '',
                department TEXT NOT NULL DEFAULT '',
                token_hash TEXT NOT NULL,
                created_at REAL NOT NULL,
                last_seen REAL,
                online INTEGER NOT NULL DEFAULT 0,
                help_requested INTEGER NOT NULL DEFAULT 0,
                help_requested_at REAL,
                help_problem_type TEXT,
                help_note TEXT,
                direct_managed INTEGER NOT NULL DEFAULT 0,
                last_info TEXT
            );
            CREATE TABLE IF NOT EXISTS sessions (
                id TEXT PRIMARY KEY,
                node_id TEXT NOT NULL,
                requester TEXT NOT NULL DEFAULT '',
                reason TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'pending',
                created_at REAL NOT NULL,
                expires_at REAL NOT NULL,
                accepted_at REAL,
                closed_at REAL,
                result_problem TEXT NOT NULL DEFAULT '',
                result_cause TEXT NOT NULL DEFAULT '',
                result_solution TEXT NOT NULL DEFAULT '',
                result_at REAL,
                result_by TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS actions (
                id TEXT PRIMARY KEY,
                session_id TEXT NOT NULL,
                node_id TEXT NOT NULL,
                operator TEXT NOT NULL DEFAULT '',
                action TEXT NOT NULL,
                params_json TEXT NOT NULL DEFAULT '{}',
                requires_confirm INTEGER NOT NULL DEFAULT 0,
                confirm_text TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'pending',
                result_json TEXT,
                error TEXT,
                created_at REAL NOT NULL,
                finished_at REAL
            );
            CREATE TABLE IF NOT EXISTS audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts REAL NOT NULL,
                event TEXT NOT NULL,
                node_id TEXT,
                session_id TEXT,
                action_id TEXT,
                operator TEXT,
                detail TEXT
            );
            CREATE TABLE IF NOT EXISTS mcp_clients (
                client_id TEXT PRIMARY KEY,
                secret_hash TEXT NOT NULL,
                machine_id TEXT NOT NULL DEFAULT '',
                hostname TEXT NOT NULL DEFAULT '',
                username TEXT NOT NULL DEFAULT '',
                os TEXT NOT NULL DEFAULT '',
                label TEXT NOT NULL DEFAULT '',
                ip TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'pending',
                created_at REAL NOT NULL,
                authorized_at REAL,
                last_seen REAL,
                note TEXT NOT NULL DEFAULT '',
                blacklisted_at REAL,
                blacklist_reason TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS blacklist (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                kind TEXT NOT NULL,
                value TEXT NOT NULL,
                reason TEXT NOT NULL DEFAULT '',
                created_by TEXT NOT NULL DEFAULT '',
                created_at REAL NOT NULL,
                UNIQUE(kind, value)
            );
            CREATE TABLE IF NOT EXISTS client_builds (
                id TEXT PRIMARY KEY,
                kind TEXT NOT NULL,
                filename TEXT NOT NULL,
                size INTEGER NOT NULL DEFAULT 0,
                sha256 TEXT NOT NULL DEFAULT '',
                server_url TEXT NOT NULL DEFAULT '',
                brand_name TEXT NOT NULL DEFAULT '',
                created_at REAL NOT NULL,
                created_by TEXT NOT NULL DEFAULT '',
                path TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS help_requests (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                node_id TEXT NOT NULL,
                problem_type TEXT NOT NULL DEFAULT '',
                note TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'pending',
                created_at REAL NOT NULL,
                handled_at REAL,
                handled_by TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE IF NOT EXISTS agent_enrollments (
                reg_id TEXT PRIMARY KEY,
                node_id TEXT NOT NULL UNIQUE,
                secret_hash TEXT NOT NULL,
                hostname TEXT NOT NULL DEFAULT '',
                username TEXT NOT NULL DEFAULT '',
                os TEXT NOT NULL DEFAULT '',
                ip TEXT NOT NULL DEFAULT '',
                agent_version TEXT NOT NULL DEFAULT '',
                status TEXT NOT NULL DEFAULT 'pending',
                created_at REAL NOT NULL,
                decided_at REAL,
                last_seen REAL
            );
            CREATE INDEX IF NOT EXISTS idx_sessions_node ON sessions(node_id, created_at);
            CREATE INDEX IF NOT EXISTS idx_actions_session ON actions(session_id, created_at);
            CREATE INDEX IF NOT EXISTS idx_mcp_clients_status ON mcp_clients(status);
            CREATE INDEX IF NOT EXISTS idx_help_requests_node ON help_requests(node_id, status, created_at);
            CREATE INDEX IF NOT EXISTS idx_agent_enrollments_status ON agent_enrollments(status, created_at);
            CREATE TABLE IF NOT EXISTS help_problem_types (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                enabled INTEGER NOT NULL DEFAULT 1,
                requires_desc INTEGER NOT NULL DEFAULT 0,
                sort_order INTEGER NOT NULL DEFAULT 0,
                created_at REAL NOT NULL
            );
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL DEFAULT ''
            );
            """
        )
        # 兼容旧库自动补列
        cols = [r[1] for r in DB.execute("PRAGMA table_info(nodes)").fetchall()]
        if "help_requested_at" not in cols:
            DB.execute("ALTER TABLE nodes ADD COLUMN help_requested_at REAL")
        if "help_problem_type" not in cols:
            DB.execute("ALTER TABLE nodes ADD COLUMN help_problem_type TEXT")
        if "direct_managed" not in cols:
            DB.execute("ALTER TABLE nodes ADD COLUMN direct_managed INTEGER NOT NULL DEFAULT 0")
        mcols = [r[1] for r in DB.execute("PRAGMA table_info(mcp_clients)").fetchall()]
        for colname, coltype in (
            ("machine_id", "TEXT NOT NULL DEFAULT ''"),
            ("blacklisted_at", "REAL"),
            ("blacklist_reason", "TEXT NOT NULL DEFAULT ''"),
        ):
            if colname not in mcols:
                DB.execute("ALTER TABLE mcp_clients ADD COLUMN %s %s" % (colname, coltype))
        hcols = [r[1] for r in DB.execute("PRAGMA table_info(help_requests)").fetchall()]
        if "problem_type" not in hcols:
            DB.execute("ALTER TABLE help_requests ADD COLUMN problem_type TEXT NOT NULL DEFAULT ''")
        scols = [r[1] for r in DB.execute("PRAGMA table_info(sessions)").fetchall()]
        for colname, coltype in (
            ("result_problem", "TEXT NOT NULL DEFAULT ''"),
            ("result_cause", "TEXT NOT NULL DEFAULT ''"),
            ("result_solution", "TEXT NOT NULL DEFAULT ''"),
            ("result_at", "REAL"),
            ("result_by", "TEXT NOT NULL DEFAULT ''"),
        ):
            if colname not in scols:
                DB.execute("ALTER TABLE sessions ADD COLUMN %s %s" % (colname, coltype))
        # 初始化默认问题类型与前端表单配置（仅首次为空时写入，之后以后台配置为准）
        cnt = DB.execute("SELECT COUNT(*) AS n FROM help_problem_types").fetchone()["n"]
        if cnt == 0:
            ts = time.time()
            for i, (nm, req_desc) in enumerate(DEFAULT_HELP_PROBLEM_TYPES):
                DB.execute(
                    "INSERT INTO help_problem_types(name,enabled,requires_desc,sort_order,created_at) VALUES (?,1,?,?,?)",
                    (nm, req_desc, (i + 1) * 10, ts),
                )
        for k, v in DEFAULT_HELP_FORM_SETTINGS.items():
            DB.execute("INSERT OR IGNORE INTO settings(key,value) VALUES (?,?)", (k, v))
        for k, v in DEFAULT_BRAND_SETTINGS.items():
            DB.execute("INSERT OR IGNORE INTO settings(key,value) VALUES (?,?)", (k, v))
        DB.commit()


init_db()


def get_setting(key: str, default: str = "") -> str:
    with DB_LOCK:
        r = DB.execute("SELECT value FROM settings WHERE key=?", (key,)).fetchone()
    return str(r["value"]) if r is not None else default


def get_settings() -> Dict[str, str]:
    with DB_LOCK:
        rows = DB.execute("SELECT key,value FROM settings").fetchall()
    return {r["key"]: str(r["value"]) for r in rows}


def get_brand() -> Dict[str, Any]:
    s = get_settings()
    b: Dict[str, Any] = {}
    for k, v in DEFAULT_BRAND_SETTINGS.items():
        b[k] = s.get(k, v)
    return b


def brand_name() -> str:
    return str(get_brand().get("brand_name") or "云枢桌面运维")


def brand_dept() -> str:
    return str(get_brand().get("support_dept") or "运维中心")


def brand_footer_text() -> str:
    b = get_brand()
    company = str(b.get("company_name") or "").strip()
    return ("%s · %s" % (company, b.get("brand_name", ""))).strip(" ·") or str(b.get("brand_name") or "")


def public_brand() -> Dict[str, Any]:
    b = get_brand()
    return {
        "name": b["brand_name"],
        "short_name": b["brand_short"] or b["brand_name"],
        "company_name": b["company_name"],
        "support_dept": b["support_dept"],
        "primary_color": b["brand_primary"],
        "logo_url": b["brand_logo_url"],
        "footer": b["brand_footer"],
        "copy_help_text": b["copy_help_text"],
        "admin_autostart": b["admin_autostart"] == "1",
        "agent_autostart": b["agent_autostart"] == "1",
        "version": VERSION,
    }


def build_templates_status() -> Dict[str, Any]:
    out: Dict[str, Any] = {}
    for kind, meta in BUILD_KINDS.items():
        p = TEMPLATES_DIR / meta["template"]
        out[kind] = {
            "available": p.exists() and p.stat().st_size > 10000,
            "filename": meta["template"],
            "size": p.stat().st_size if p.exists() else 0,
            "mtime": p.stat().st_mtime if p.exists() else 0,
            "label": meta["label"],
        }
    return out


def build_public(row: Any) -> Dict[str, Any]:
    r = dict(row)
    bid = r["id"]
    r["download_path"] = "/download/build/" + bid
    r["download_url"] = public_base_url() + "/download/build/" + bid
    return r


def create_client_build(kind: str) -> Dict[str, Any]:
    if kind not in BUILD_KINDS:
        raise ValueError("不支持的客户端类型：%s" % kind)
    meta = BUILD_KINDS[kind]
    tpl = TEMPLATES_DIR / meta["template"]
    if not tpl.exists():
        raise FileNotFoundError("服务端未上传 %s 模板（templates/%s），请使用完整部署包部署或联系管理员" % (meta["label"], meta["template"]))
    raw = tpl.read_bytes()
    if len(raw) < 10000:
        raise ValueError("%s 模板文件异常（过小）" % meta["label"])
    brand = public_brand()
    server_base = public_base_url()
    ws_url = server_base.replace("https://", "wss://").replace("http://", "ws://") + "/agent/ws"
    payload = {
        "v": 1,
        "kind": kind,
        "server_base": server_base,
        "server_url": ws_url,
        "brand": brand,
        "created_at": int(now()),
        "product": "DeskOps",
    }
    blob = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    # PE 尾部附加引导配置：JSON + uint32 长度 + 8 字节魔数，客户端启动时读取自身 exe 末尾
    exe = raw + blob + struct.pack("<I", len(blob)) + BOOTSTRAP_MAGIC
    bid = "bld_" + secrets.token_hex(8)
    filename = "%s_%s.exe" % (meta["filename"], bid[-6:])
    out_dir = BUILDS_DIR / bid
    out_dir.mkdir(parents=True, exist_ok=True)
    out_path = out_dir / filename
    out_path.write_bytes(exe)
    os.chmod(str(out_path), 0o644)
    sha = hashlib.sha256(exe).hexdigest().upper()
    actor = str(CFG.get("admin_user") or "admin")
    with DB_LOCK:
        DB.execute(
            "INSERT INTO client_builds(id,kind,filename,size,sha256,server_url,brand_name,created_at,created_by,path) VALUES (?,?,?,?,?,?,?,?,?,?)",
            (bid, kind, filename, len(exe), sha, server_base, brand.get("name") or "", now(), actor, str(out_path)),
        )
        # 只保留最近 30 个构建
        old = DB.execute(
            "SELECT id,path FROM client_builds WHERE kind=? ORDER BY created_at DESC LIMIT -1 OFFSET 30", (kind,)
        ).fetchall()
        for r in old:
            try:
                p = Path(r["path"])
                if p.exists():
                    p.unlink()
                if p.parent.exists():
                    p.parent.rmdir()
            except Exception:
                pass
            DB.execute("DELETE FROM client_builds WHERE id=?", (r["id"],))
        DB.commit()
        brow = DB.execute("SELECT * FROM client_builds WHERE id=?", (bid,)).fetchone()
    audit("client_build", operator=actor, build_id=bid, kind=kind, filename=filename, size=len(exe), brand=brand.get("name"), server_base=server_base)
    return build_public(brow)


def render_register_script() -> str:
    p = BASE / "Register-DeskOpsMcp.ps1"
    if not p.exists():
        p = BASE / "Register-HkOpsMcp.ps1"
    if not p.exists():
        return ""
    txt = p.read_text(encoding="utf-8")
    b = get_brand()
    brand_name = str(b.get("brand_name") or "云枢桌面运维")
    dept = str(b.get("support_dept") or "运维中心")
    # 旧版脚本内嵌默认值兜底，新版使用占位符
    if "__SERVER_BASE__" in txt:
        txt = txt.replace("__SERVER_BASE__", public_base_url())
    else:
        txt = re.sub(r"\$ServerBase\s*=\s*'[^']*'", "$ServerBase = '%s'" % public_base_url().replace("'", "''"), txt, count=1)
    txt = txt.replace("__BRAND_NAME__", brand_name).replace("__SUPPORT_DEPT__", dept)
    return txt


def ai_guide_markdown() -> str:
    b = get_brand()
    base = public_base_url()
    brand_name = b.get("brand_name") or "云枢桌面运维"
    dept = b.get("support_dept") or "运维中心"
    script_url = base + "/download/Register-DeskOpsMcp.ps1"
    cmd = (
        'powershell -NoProfile -ExecutionPolicy Bypass -Command "'
        "iwr %s -UseBasicParsing -OutFile $env:TEMP\\Register-Mcp.ps1; "
        '& $env:TEMP\\Register-Mcp.ps1"'
    ) % script_url
    return """# %(brand)s · AI 接入与管理指南

## 1. 服务组成
- 控制面服务（server）：FastAPI + WebSocket + Streamable HTTP MCP，端口默认 8095。
- Web 管理后台：%(base)s/admin（管理员登录）。
- MCP 接入端：%(base)s/mcp（Streamable HTTP）。
- 员工端客户端：DeskOpsAgent.exe（托盘程序，员工电脑自动注册/申请协助/远程桌面画面采集）。
- 管理端客户端：DeskOpsAdmin.exe（协助申请提醒、远程桌面人工协助、处理结果发送）。

## 2. 电脑首次接入 MCP（需要后台授权）
在需要接入的电脑上，对 AI 助手（WorkBuddy / 豆包工作版）说一句话即可：

`%(cmd)s`

脚本会：生成电脑机器指纹 → 向服务端提交认证申请 → 轮询等待管理员审批 → 管理员在「电脑 MCP 授权」点击「授权通过」→ 自动写入 WorkBuddy 的 MCP 配置。

- 一台电脑一个设备凭证（device_id + device_token），需要管理员在后台授权后才可调用 MCP。
- 重装系统后重新运行上面这句话即可重新申请认证。
- 也可在后台下载脚本：%(script_url)s

## 3. 授权、吊销与拉黑（防滥用）
- 管理员可在 Web 后台或桌面管理端对每台电脑执行：授权通过、拒绝、吊销、拉黑、解除拉黑、删除。
- 吊销：立即失效，但该电脑仍可重新申请并由管理员再次授权。
- 拉黑：当前凭证及该电脑机器指纹立即进入黑名单，重新运行脚本也会被拒绝，必须管理员「解除拉黑」后才能重新授权。
- 服务端 MCP 主 Token 可在后台一键轮换，旧 Token 立即失效，不影响已授权设备。
- 所有授权/吊销/拉黑/会话/动作均写入操作审计。

## 4. 员工申请协助
- 员工在员工端托盘右键「申请%(brand)s AI 协助」，选择问题类型并填写描述后提交。
- 管理端/网页后台出现待处理卡片，可点「复制协助说明」，得到带服务名称与节点 ID 的一句话，例如：
  `请通过%(brand)s MCP 查看节点 ID：it-test-01 的远程协助申请并接入协助。`
- 把这句话发给 AI 助手，AI 会通过 MCP 拉取申请详情并发起协助；员工端会弹出确认框，点击「允许协助」后接通。
- 接通后管理员可在管理端打开员工桌面进行人工远程协助；AI 可执行白名单动作（网络诊断、DNS 修复、软件清单等）。
- 处理完成后发送「问题是什么 / 怎么出现的 / 怎么解决的」，员工端弹窗展示。

## 5. 直管模式（免确认）
- 后台可在桌面节点上「设为直管」，员工端托盘也会出现「%(dept)s直管（免确认）」勾选项；直管电脑发起协助与敏感动作自动放行，仍可在员工端随时断开。

## 6. 品牌与客户端生成
- 后台「品牌与客户端生成（商业化白标）」可修改品牌名称、公司名称、支持部门、主色、Logo、复制协助说明模板、管理端/员工端开机启动开关，保存后可自动生成带当前服务器地址和品牌的员工端/管理端 exe。
- 默认品牌为中性商业品牌「云枢桌面运维」，可在后台改成「%(brand)s」等客户品牌。
- 管理端开机启动可在后台勾选「管理端随 Windows 登录自动启动」。
""" % {"brand": brand_name, "dept": dept, "base": base, "cmd": cmd, "script_url": script_url}


def now() -> float:
    return time.time()


def audit(event: str, **fields: Any) -> None:
    detail = json.dumps(fields, ensure_ascii=False)[:4000]
    with DB_LOCK:
        DB.execute(
            "INSERT INTO audit_log(ts,event,node_id,session_id,action_id,operator,detail) VALUES (?,?,?,?,?,?,?)",
            (
                now(),
                event,
                fields.get("node_id"),
                fields.get("session_id"),
                fields.get("action_id"),
                fields.get("operator"),
                detail,
            ),
        )
        DB.commit()


def hash_token(token: str) -> str:
    return hashlib.sha256(token.encode("utf-8")).hexdigest()


ADMIN_COOKIE_NAME = "deskops_admin"
ADMIN_SESSIONS: Dict[str, float] = {}


def public_base_url() -> str:
    base = str(CFG.get("public_base_url") or "").strip().rstrip("/")
    if base:
        return base
    host = str(CFG.get("public_host") or "127.0.0.1")
    return "http://%s:%s" % (host, CFG.get("port", 8095))


def client_ip(request: Request) -> str:
    peer = (request.client.host if request.client else "")[:80]
    # 仅信任受控反向代理传来的 X-Forwarded-For，防止公网直连伪造来源 IP
    proxies = CFG.get("trusted_proxies") or ["127.0.0.1", "::1"]
    if peer in proxies:
        xff = (request.headers.get("x-forwarded-for") or "").split(",")[0].strip()
        if xff:
            return xff[:80]
    return peer


def admin_logged_in(request: Request) -> bool:
    tok = request.cookies.get(ADMIN_COOKIE_NAME) or ""
    exp = ADMIN_SESSIONS.get(tok)
    if exp is not None and exp > now():
        return True
    if tok:
        ADMIN_SESSIONS.pop(tok, None)
    return False


def admin_guard(request: Request) -> Optional[JSONResponse]:
    if not admin_logged_in(request):
        return JSONResponse(status_code=401, content={"ok": False, "error": "未登录或登录已过期"})
    return None


def mcp_client_public(row: Any) -> Dict[str, Any]:
    if row is None:
        return {}
    r = dict(row)
    r.pop("secret_hash", None)
    r["active"] = bool(r.get("status") == "authorized" and (r.get("last_seen") or 0) > now() - 180)
    r["machine_id"] = r.get("machine_id") or ""
    return r


def is_blacklisted(machine_id: str = "", client_id: str = "") -> bool:
    vals: List[Tuple[str, str]] = []
    if machine_id:
        vals.append(("machine", machine_id))
    if client_id:
        vals.append(("client", client_id))
    if not vals:
        return False
    with DB_LOCK:
        for kind, val in vals:
            if DB.execute("SELECT 1 FROM blacklist WHERE kind=? AND value=?", (kind, val)).fetchone():
                return True
    return False


def add_blacklist(kind: str, value: str, reason: str, actor: str) -> None:
    value = (value or "").strip()
    if not value:
        return
    with DB_LOCK:
        DB.execute(
            "INSERT OR REPLACE INTO blacklist(kind,value,reason,created_by,created_at) VALUES (?,?,?,?,?)",
            (kind, value, reason, actor, now()),
        )
        DB.commit()


def remove_blacklist(kind: str, value: str) -> None:
    value = (value or "").strip()
    if not value:
        return
    with DB_LOCK:
        DB.execute("DELETE FROM blacklist WHERE kind=? AND value=?", (kind, value))
        DB.commit()


HELP_NOTIFY_LAST: Dict[str, float] = {}


def expire_help_requests() -> None:
    ttl = int(CFG.get("help_request_ttl", 1800))
    cutoff = now() - ttl
    with DB_LOCK:
        DB.execute(
            "UPDATE help_requests SET status='expired',handled_at=? WHERE status='pending' AND created_at<?",
            (now(), cutoff),
        )
        DB.execute(
            "UPDATE nodes SET help_requested=0,help_requested_at=NULL,help_problem_type=NULL,help_note=NULL WHERE help_requested=1 AND (help_requested_at IS NULL OR help_requested_at<?)",
            (cutoff,),
        )
        DB.commit()


def get_help_form(include_disabled: bool = False) -> Dict[str, Any]:
    with DB_LOCK:
        if include_disabled:
            rows = DB.execute("SELECT id,name,enabled,requires_desc,sort_order FROM help_problem_types ORDER BY sort_order, id").fetchall()
        else:
            rows = DB.execute("SELECT id,name,enabled,requires_desc,sort_order FROM help_problem_types WHERE enabled=1 ORDER BY sort_order, id").fetchall()
        srows = DB.execute("SELECT key,value FROM settings WHERE key LIKE 'help_form_%'").fetchall()
    s = {r["key"]: r["value"] for r in srows}
    types = [
        {
            "id": r["id"],
            "name": r["name"],
            "enabled": bool(r["enabled"]),
            "requires_desc": bool(r["requires_desc"]),
            "sort_order": r["sort_order"],
        }
        for r in rows
    ]
    return {
        "title": s.get("help_form_title", DEFAULT_HELP_FORM_SETTINGS["help_form_title"]),
        "prompt": s.get("help_form_prompt", DEFAULT_HELP_FORM_SETTINGS["help_form_prompt"]),
        "desc_label": s.get("help_form_desc_label", DEFAULT_HELP_FORM_SETTINGS["help_form_desc_label"]),
        "desc_enabled": s.get("help_form_desc_enabled", "1") == "1",
        "desc_required": s.get("help_form_desc_required", "0") == "1",
        "other_require_desc": s.get("help_form_other_require_desc", "1") == "1",
        "tip": s.get("help_form_tip", DEFAULT_HELP_FORM_SETTINGS["help_form_tip"]),
        "consent_required": s.get("help_form_consent_required", "1") == "1",
        "consent_text": s.get("help_form_consent_text", DEFAULT_HELP_FORM_SETTINGS["help_form_consent_text"]),
        "types": types,
        "brand": public_brand(),
    }


# 远程桌面：内存中保存每个协助会话的最新一帧（员工端 WebSocket 上报，管理端轮询读取）
RD_FRAMES: Dict[str, Dict[str, Any]] = {}
RD_LOCK = threading.Lock()
RD_LAST_START: Dict[str, float] = {}


def _send_dingtalk_admin(text: str) -> None:
    sender = "/opt/dbmon/bin/dingtalk_robot_msg.py"
    try:
        if os.path.exists(sender):
            subprocess.run(
                ["python3", sender, "--admin", text],
                timeout=30,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
    except Exception:
        pass


def notify_help_request(node_row: Any, info: Dict[str, Any], note: str, problem_type: str = "") -> None:
    """员工端主动申请协助时，立即钉钉私信管理员（同一节点 2 分钟内不重复刷屏）。"""
    node_id = str(node_row["node_id"])
    t = now()
    if t - HELP_NOTIFY_LAST.get(node_id, 0) < 120:
        return
    HELP_NOTIFY_LAST[node_id] = t
    hostname = str(info.get("hostname") or node_row["name"] or node_id)
    employee = str(node_row["employee_name"] or info.get("user") or "-")
    dept = str(node_row["department"] or "-")
    ip = str(info.get("ip") or "-")
    ts = time.strftime("%m-%d %H:%M", time.localtime(t))
    b = get_brand()
    brand_name = b.get("brand_name") or "云枢桌面运维"
    dept = b.get("support_dept") or "运维中心"
    copy_tpl = b.get("copy_help_text") or "请通过{brand_name} MCP 查看节点 ID：{node_id} 的远程协助申请并接入协助。"
    copy_text = copy_tpl.replace("{brand_name}", brand_name).replace("{support_dept}", dept).replace("{node_id}", node_id)
    text = (
        "【{brand}·员工申请协助】\n"
        "节点ID：{node_id}（电脑 {hostname}）\n"
        "员工：{employee} / {dept}\n"
        "IP：{ip}\n"
        "时间：{ts}\n"
        "问题类型：{problem_type}\n"
        "问题描述：{note}\n"
        "请打开管理后台 {base}/admin →「待处理协助」点击「复制协助说明」，把说明发给 WorkBuddy；{dept} AI 会自动从后台拉取申请详情并接入。\n"
        "可直接发送：{copy_text}"
    ).format(
        brand=brand_name,
        node_id=node_id,
        hostname=hostname,
        employee=employee,
        dept=dept,
        ip=ip,
        ts=ts,
        problem_type=problem_type or "未选择",
        note=note or "-",
        base=public_base_url(),
        copy_text=copy_text,
    )
    threading.Thread(target=_send_dingtalk_admin, args=(text,), daemon=True).start()


# ---------------------------------------------------------------------------
# 白名单动作目录
# ---------------------------------------------------------------------------
ACTIONS: Dict[str, Dict[str, Any]] = {
    "sys_info": {
        "name": "sys_info",
        "description": "读取员工电脑基本信息：主机名、登录用户、系统版本、IP、是否管理员。",
        "requires_confirm": False,
        "timeout": 20,
        "params_schema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    "net_diag": {
        "name": "net_diag",
        "description": "网络/DNS 诊断：网卡 IP/网关/DNS、代理、hosts、公司域名解析测试、网关与 190 控制面连通性。",
        "requires_confirm": False,
        "timeout": 45,
        "params_schema": {
            "type": "object",
            "properties": {
                "domains": {
                    "type": "array",
                    "items": {"type": "string"},
                    "description": "可选，最多 5 个要测试解析的域名；不填则测试默认公司域名",
                }
            },
            "additionalProperties": False,
        },
    },
    "port_test": {
        "name": "port_test",
        "description": "测试本机到目标主机端口的 TCP 连通性，例如 192.168.1.100:8085。",
        "requires_confirm": False,
        "timeout": 20,
        "params_schema": {
            "type": "object",
            "properties": {
                "host": {"type": "string", "description": "主机名或 IP"},
                "port": {"type": "integer", "description": "端口 1-65535"},
                "timeout_ms": {"type": "integer", "description": "超时毫秒，默认 2500，最大 5000"},
            },
            "required": ["host", "port"],
            "additionalProperties": False,
        },
    },
    "installed_apps": {
        "name": "installed_apps",
        "description": "读取本机已安装软件清单（名称、版本、发布者）。",
        "requires_confirm": False,
        "timeout": 30,
        "params_schema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    "dns_flush": {
        "name": "dns_flush",
        "description": "清空本机 DNS 缓存（Clear-DnsClientCache），不会修改网卡配置，无需管理员权限。",
        "requires_confirm": False,
        "timeout": 20,
        "params_schema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    "dns_set_dhcp": {
        "name": "dns_set_dhcp",
        "description": "把当前活动网卡的 DNS 恢复为自动获取（DHCP），并清空 DNS 缓存。需员工确认；非管理员时会弹 UAC 提权。",
        "requires_confirm": True,
        "confirm_text": "把当前活动网卡的 DNS 恢复为自动获取（DHCP），并清空 DNS 缓存",
        "timeout": 35,
        "params_schema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
    "dns_set_company": {
        "name": "dns_set_company",
        "description": "把当前活动网卡的 DNS 设置为公司 DNS（%s），并清空 DNS 缓存。需员工确认；非管理员时会弹 UAC 提权。" % (",".join(DNS_SERVERS) or "未配置，请管理员在 config.json 配置 dns_servers"),
        "requires_confirm": True,
        "confirm_text": "把当前活动网卡的 DNS 改为公司 DNS（%s）并清空 DNS 缓存" % (",".join(DNS_SERVERS) or "未配置"),
        "timeout": 35,
        "params_schema": {"type": "object", "properties": {}, "additionalProperties": False},
    },
}


# ---------------------------------------------------------------------------
# 连接管理
# ---------------------------------------------------------------------------
CONNECTIONS: Dict[str, WebSocket] = {}
SEND_LOCKS: Dict[str, asyncio.Lock] = {}
ACTION_WAITERS: Dict[str, asyncio.Future] = {}
APP_LOOP: Optional[asyncio.AbstractEventLoop] = None

app = FastAPI(
    title="DeskOps Control Plane (MCP + WebSocket)",
    version=VERSION,
    docs_url=None,
    redoc_url=None,
    openapi_url=None,
)


@app.middleware("http")
async def security_headers(request: Request, call_next):
    resp = await call_next(request)
    resp.headers.setdefault("X-Content-Type-Options", "nosniff")
    resp.headers.setdefault("X-Frame-Options", "DENY")
    resp.headers.setdefault("Referrer-Policy", "no-referrer")
    return resp


@app.on_event("startup")
async def _startup() -> None:
    global APP_LOOP
    APP_LOOP = asyncio.get_running_loop()


def row_to_dict(row: Optional[sqlite3.Row]) -> Optional[Dict[str, Any]]:
    return dict(row) if row is not None else None


def get_node(node_id: str) -> Optional[Dict[str, Any]]:
    with DB_LOCK:
        r = DB.execute("SELECT * FROM nodes WHERE node_id=?", (node_id,)).fetchone()
    return row_to_dict(r)


def get_session(session_id: str) -> Optional[Dict[str, Any]]:
    with DB_LOCK:
        r = DB.execute("SELECT * FROM sessions WHERE id=?", (session_id,)).fetchone()
    return row_to_dict(r)


async def send_node(node_id: str, payload: Dict[str, Any]) -> bool:
    ws = CONNECTIONS.get(node_id)
    if ws is None:
        return False
    lock = SEND_LOCKS.get(node_id)
    text = json.dumps(payload, ensure_ascii=False)
    try:
        if lock is not None:
            async with lock:
                await ws.send_text(text)
        else:
            await ws.send_text(text)
        return True
    except Exception:
        return False


def finish_action(action_id: str, payload: Dict[str, Any]) -> None:
    ok = bool(payload.get("ok"))
    denied = bool(payload.get("denied"))
    status = "ok" if ok else ("denied" if denied else "error")
    error = "" if ok else str(payload.get("error") or "执行失败")
    with DB_LOCK:
        arow = DB.execute("SELECT node_id, session_id, action FROM actions WHERE id=?", (action_id,)).fetchone()
        DB.execute(
            "UPDATE actions SET status=?, result_json=?, error=?, finished_at=? WHERE id=?",
            (status, json.dumps(payload, ensure_ascii=False)[:200000], error if not ok else "", now(), action_id),
        )
        DB.commit()
    audit(
        "action_result",
        node_id=arow["node_id"] if arow else None,
        session_id=arow["session_id"] if arow else None,
        action_id=action_id,
        action=arow["action"] if arow else None,
        status=status,
        error=error[:300],
    )
    fut = ACTION_WAITERS.pop(action_id, None)
    if fut is not None and not fut.done():
        fut.set_result(payload)


def expire_pending_sessions() -> None:
    t = now()
    with DB_LOCK:
        DB.execute(
            "UPDATE sessions SET status='expired', closed_at=? WHERE status='pending' AND expires_at<?",
            (t, t),
        )
        DB.execute(
            "UPDATE sessions SET status='expired', closed_at=? WHERE status='accepted' AND expires_at<?",
            (t, t),
        )
        DB.commit()


@app.websocket("/agent/ws")
async def agent_ws(websocket: WebSocket) -> None:
    await websocket.accept()
    node_id = ""
    try:
        raw = await asyncio.wait_for(websocket.receive_text(), timeout=15)
        hello = json.loads(raw)
        if hello.get("type") != "hello":
            await websocket.close(code=1008)
            return
        node_id = str(hello.get("node_id") or "").strip()
        token = str(hello.get("token") or "")
        row = get_node(node_id) if node_id else None
        if not row or not hmac.compare_digest(row["token_hash"], hash_token(token)):
            await websocket.send_text(json.dumps({"type": "hello_err", "error": "节点ID或接入码错误"}, ensure_ascii=False))
            await websocket.close(code=1008)
            return

        old = CONNECTIONS.get(node_id)
        if old is not None:
            try:
                await old.close(code=4001)
            except Exception:
                pass
        CONNECTIONS[node_id] = websocket
        SEND_LOCKS[node_id] = asyncio.Lock()
        info = hello.get("info") or {}
        with DB_LOCK:
            DB.execute(
                "UPDATE nodes SET online=1,last_seen=?,last_info=? WHERE node_id=?",
                (now(), json.dumps(info, ensure_ascii=False)[:8000], node_id),
            )
            DB.commit()
        audit("agent_online", node_id=node_id, name=row["name"])
        await websocket.send_text(
            json.dumps(
                {
                    "type": "hello_ok",
                    "node_id": node_id,
                    "name": row["name"],
                    "employee_name": row["employee_name"],
                    "heartbeat_interval": 15,
                    "direct_managed": bool(row.get("direct_managed")),
                    "server_time": now(),
                    "brand": public_brand(),
                },
                ensure_ascii=False,
            )
        )
        # 若节点断线重连时仍有等待员工确认的会话，重新弹出确认请求，避免会话“静默卡住”
        with DB_LOCK:
            pend = DB.execute(
                "SELECT * FROM sessions WHERE node_id=? AND status='pending' AND expires_at>? ORDER BY created_at DESC LIMIT 1",
                (node_id, now()),
            ).fetchone()
        if pend:
            try:
                await websocket.send_text(json.dumps({
                    "type": "session_request",
                    "session_id": pend["id"],
                    "requester": pend["requester"] or "运维 AI",
                    "reason": pend["reason"] or "远程协助排查",
                    "expires_in": max(0, int(pend["expires_at"] - now())),
                }, ensure_ascii=False))
            except Exception:
                pass

        while True:
            raw = await websocket.receive_text()
            try:
                msg = json.loads(raw)
            except Exception:
                continue
            mtype = msg.get("type")
            if mtype == "heartbeat":
                info = msg.get("info") or {}
                with DB_LOCK:
                    DB.execute(
                        "UPDATE nodes SET online=1,last_seen=?,last_info=? WHERE node_id=?",
                        (now(), json.dumps(info, ensure_ascii=False)[:8000], node_id),
                    )
                    DB.commit()
            elif mtype == "help_request":
                problem_type = str(msg.get("problem_type") or "").strip()[:80]
                note = str(msg.get("note") or "").strip()[:500]
                consent = bool(msg.get("consent", True))
                if not note:
                    note = problem_type or ("员工申请%s AI 协助" % brand_dept())
                t = now()
                expire_help_requests()
                with DB_LOCK:
                    existing = DB.execute(
                        "SELECT id FROM help_requests WHERE node_id=? AND status='pending' ORDER BY id DESC LIMIT 1",
                        (node_id,),
                    ).fetchone()
                    if existing:
                        req_id = existing["id"]
                        DB.execute(
                            "UPDATE help_requests SET problem_type=?, note=?, created_at=? WHERE id=?",
                            (problem_type, note, t, req_id),
                        )
                    else:
                        cur = DB.execute(
                            "INSERT INTO help_requests(node_id,problem_type,note,status,created_at) VALUES (?,?,?, 'pending', ?)",
                            (node_id, problem_type, note, t),
                        )
                        req_id = cur.lastrowid
                    DB.execute(
                        "UPDATE nodes SET help_requested=1,help_requested_at=?,help_problem_type=?,help_note=? WHERE node_id=?",
                        (t, problem_type, note, node_id),
                    )
                    DB.commit()
                    fresh_row = dict(DB.execute("SELECT * FROM nodes WHERE node_id=?", (node_id,)).fetchone())
                audit("help_request", node_id=node_id, problem_type=problem_type, note=note, request_id=req_id, consent=consent)
                notify_help_request(fresh_row, _parse_info(fresh_row), note, problem_type)
                await send_node(node_id, {"type": "help_ack", "message": "已收到协助申请，%s会收到提醒，请保持客户端在线" % brand_dept()})
            elif mtype == "set_direct_managed":
                enabled = bool(msg.get("enabled"))
                with DB_LOCK:
                    DB.execute("UPDATE nodes SET direct_managed=? WHERE node_id=?", (1 if enabled else 0, node_id))
                    DB.commit()
                audit(
                    "node_direct_managed",
                    node_id=node_id,
                    enabled=enabled,
                    source="agent",
                )
                try:
                    await websocket.send_text(json.dumps({
                        "type": "direct_managed_ack",
                        "enabled": enabled,
                    }, ensure_ascii=False))
                except Exception:
                    pass
            elif mtype == "session_accept":
                sid = str(msg.get("session_id") or "")
                row = get_session(sid)
                if row and row["node_id"] == node_id and row["status"] == "pending":
                    t = now()
                    if row["expires_at"] < t:
                        with DB_LOCK:
                            DB.execute("UPDATE sessions SET status='expired',closed_at=? WHERE id=?", (t, sid))
                            DB.commit()
                        await send_node(node_id, {"type": "session_expired", "session_id": sid, "reason": "协助请求已超时，请重新发起申请"})
                    else:
                        ttl = int(CFG.get("session_ttl", 900))
                        with DB_LOCK:
                            DB.execute(
                                "UPDATE sessions SET status='accepted',accepted_at=?,expires_at=? WHERE id=?",
                                (t, t + ttl, sid),
                            )
                            DB.commit()
                        audit("session_accept", node_id=node_id, session_id=sid)
                        # 关键：员工允许后必须回发 session_started，客户端据此进入协助中状态
                        await send_node(node_id, {
                            "type": "session_started",
                            "session_id": sid,
                            "requester": row.get("requester") or "",
                            "reason": row.get("reason") or "",
                            "expires_in": ttl,
                        })
                elif row and row["node_id"] == node_id and row["status"] not in ("pending",):
                    await send_node(node_id, {"type": "session_expired", "session_id": sid, "reason": "本次协助请求已结束"})
            elif mtype == "session_deny":
                sid = str(msg.get("session_id") or "")
                row = get_session(sid)
                if row and row["node_id"] == node_id and row["status"] == "pending":
                    with DB_LOCK:
                        DB.execute(
                            "UPDATE sessions SET status='denied',closed_at=? WHERE id=?",
                            (now(), sid),
                        )
                        DB.commit()
                    audit("session_deny", node_id=node_id, session_id=sid)
            elif mtype == "session_end_by_employee":
                sid = str(msg.get("session_id") or "")
                row = get_session(sid)
                if row and row["node_id"] == node_id and row["status"] in ("pending", "accepted"):
                    with DB_LOCK:
                        DB.execute(
                            "UPDATE sessions SET status='closed',closed_at=? WHERE id=?",
                            (now(), sid),
                        )
                        DB.commit()
                    audit("session_end_by_employee", node_id=node_id, session_id=sid)
                    with RD_LOCK:
                        RD_FRAMES.pop(sid, None)
                    await send_node(node_id, {"type": "session_closed", "session_id": sid, "reason": "员工已手动断开本次协助"})
            elif mtype == "action_result":
                aid = str(msg.get("action_id") or "")
                # 只接受当前节点自己的 action
                with DB_LOCK:
                    ar = DB.execute("SELECT node_id FROM actions WHERE id=?", (aid,)).fetchone()
                if ar and ar["node_id"] == node_id:
                    finish_action(aid, msg)
            elif mtype == "rd_frame":
                sid = str(msg.get("session_id") or "")
                row = get_session(sid)
                if row and row["node_id"] == node_id and row["status"] == "accepted":
                    jpeg = str(msg.get("jpeg") or "")
                    if jpeg and len(jpeg) <= 3000000:
                        seq = 0
                        try: seq = int(msg.get("seq") or 0)
                        except Exception: pass
                        w = 0; h = 0
                        try: w = int(msg.get("w") or 0); h = int(msg.get("h") or 0)
                        except Exception: pass
                        with RD_LOCK:
                            RD_FRAMES[sid] = {"seq": seq, "w": w, "h": h, "ts": now(), "jpeg": jpeg}
            elif mtype == "rd_status":
                sid = str(msg.get("session_id") or "")
                if sid:
                    audit("rd_status", node_id=node_id, session_id=sid, active=bool(msg.get("active")))
            elif mtype == "ping":
                await send_node(node_id, {"type": "pong"})
    except (WebSocketDisconnect, asyncio.CancelledError):
        pass
    except Exception as exc:
        audit("agent_error", node_id=node_id, error="%s: %s" % (type(exc).__name__, exc))
    finally:
        if node_id:
            if CONNECTIONS.get(node_id) is websocket:
                CONNECTIONS.pop(node_id, None)
                SEND_LOCKS.pop(node_id, None)
                with DB_LOCK:
                    DB.execute("UPDATE nodes SET online=0,last_seen=? WHERE node_id=?", (now(), node_id))
                    DB.commit()
                # 断开时终结该节点所有在途动作
                with DB_LOCK:
                    rows = DB.execute(
                        "SELECT id FROM actions WHERE node_id=? AND status IN ('pending','sent')", (node_id,)
                    ).fetchall()
                for r in rows:
                    finish_action(r["id"], {"ok": False, "error": "员工端连接已断开"})
                audit("agent_offline", node_id=node_id)


# ---------------------------------------------------------------------------
# MCP 工具实现
# ---------------------------------------------------------------------------
def _parse_info(row: Dict[str, Any]) -> Dict[str, Any]:
    try:
        info = json.loads(row.get("last_info") or "{}")
    except Exception:
        info = {}
    return info if isinstance(info, dict) else {}


def _node_public(row: Dict[str, Any]) -> Dict[str, Any]:
    online = row["node_id"] in CONNECTIONS
    info = _parse_info(row)
    help_fresh = bool(row.get("help_requested")) and (
        (row.get("help_requested_at") or 0) + int(CFG.get("help_request_ttl", 1800)) > now()
    )
    return {
        "node_id": row["node_id"],
        "name": row["name"],
        "employee_name": row["employee_name"],
        "department": row["department"],
        "online": online,
        "last_seen": row.get("last_seen"),
        "last_seen_ago_sec": int(now() - row["last_seen"]) if row.get("last_seen") else None,
        "help_requested": bool(help_fresh) if online else False,
        "help_problem_type": (row.get("help_problem_type") or "") if help_fresh else "",
        "help_note": row.get("help_note") if help_fresh else "",
        "direct_managed": bool(row.get("direct_managed")),
        "hostname": info.get("hostname", ""),
        "user": info.get("user", ""),
        "ip": info.get("ip", ""),
        "os": info.get("os", ""),
        "agent_version": info.get("agent_version", ""),
    }


def tool_list_nodes(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    kw = str(args.get("keyword") or "").strip().lower()
    only_online = bool(args.get("only_online", False))
    with DB_LOCK:
        rows = [dict(r) for r in DB.execute("SELECT * FROM nodes ORDER BY node_id").fetchall()]
    items = []
    for r in rows:
        item = _node_public(r)
        if only_online and not item["online"]:
            continue
        if kw:
            blob = " ".join(
                str(item.get(k) or "") for k in ("node_id", "name", "employee_name", "department", "hostname", "user", "ip")
            ).lower()
            if kw not in blob:
                continue
        items.append(item)
    items.sort(key=lambda x: (0 if x["online"] else 1, 0 if x["help_requested"] else 1, x["node_id"]))
    lines = ["共 %d 个节点（在线 %d 个）：" % (len(items), sum(1 for x in items if x["online"]))]
    for x in items:
        flag = "在线" if x["online"] else "离线"
        extra = ""
        if x["help_requested"]:
            extra += " [员工已申请协助：%s - %s]" % (
                x.get("help_problem_type") or "未选类型",
                x["help_note"] or ("需要" + brand_dept() + "AI"),
            )
        lines.append(
            "- %s | %s | %s | %s | %s | IP:%s%s"
            % (x["node_id"], x["name"], x["employee_name"], flag, x["department"], x["ip"] or "-", extra)
        )
    if not items:
        lines.append("没有找到节点，请确认员工端已启动并联网。")
    return "\n".join(lines), {"nodes": items, "online": sum(1 for x in items if x["online"])}


def tool_get_help_request(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    """按节点ID拉取员工最近一条待处理协助申请的完整详情（AI 只需知道节点ID）。"""
    node_id = str(args.get("node_id") or "").strip()
    if not node_id:
        raise RuntimeError("缺少 node_id")
    expire_help_requests()
    with DB_LOCK:
        node = DB.execute("SELECT * FROM nodes WHERE node_id=?", (node_id,)).fetchone()
        hrow = DB.execute(
            "SELECT * FROM help_requests WHERE node_id=? AND status='pending' ORDER BY id DESC LIMIT 1",
            (node_id,),
        ).fetchone()
    if not node:
        return "未找到节点 %s，请先调用 desktop_list_nodes 确认节点ID。" % node_id, {
            "found": False,
            "node_id": node_id,
            "error": "node_not_found",
        }
    node_d = dict(node)
    info = _parse_info(node_d)
    if not hrow:
        pub = _node_public(node_d)
        return "节点 %s 当前没有待处理的员工协助申请（在线：%s）。如需主动发起协助，可直接调用 desktop_request_session(node_id='%s', reason='...')。" % (
            node_id,
            "是" if pub["online"] else "否",
            node_id,
        ), {"found": False, "node_id": node_id, **pub}
    h = dict(hrow)
    online = node_id in CONNECTIONS
    problem_type = str(h.get("problem_type") or "").strip()
    note = str(h.get("note") or "").strip()
    created_text = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(float(h.get("created_at") or 0)))
    data = {
        "found": True,
        "request_id": h.get("id"),
        "node_id": node_id,
        "problem_type": problem_type,
        "note": note,
        "created_at": h.get("created_at"),
        "created_at_text": created_text,
        "name": node_d.get("name") or "",
        "employee_name": node_d.get("employee_name") or "",
        "department": node_d.get("department") or "",
        "hostname": info.get("hostname", ""),
        "user": info.get("user", ""),
        "ip": info.get("ip", ""),
        "os": info.get("os", ""),
        "online": online,
    }
    lines = [
        "节点 %s 有一条待处理员工协助申请：" % node_id,
        "- 申请编号：%s" % data["request_id"],
        "- 问题类型：%s" % (problem_type or "未选择"),
        "- 问题描述：%s" % (note or "无"),
        "- 申请时间：%s" % created_text,
        "- 员工：%s / %s" % (data["employee_name"] or "-", data["department"] or "-"),
        "- 电脑：%s（用户 %s，IP %s）" % (data["hostname"] or node_d.get("name") or "-", data["user"] or "-", data["ip"] or "-"),
        "- 当前状态：%s" % ("在线" if online else "离线"),
        "下一步：调用 desktop_request_session(node_id='%s', reason='%s') 发起协助；员工已主动申请，会话会自动接通，随后用 desktop_run_action 按白名单排查。" % (
            node_id,
            ("处理员工申请：" + (problem_type or note))[:60].replace("'", ""),
        ),
    ]
    return "\n".join(lines), data


def tool_list_actions(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    items = []
    for a in ACTIONS.values():
        items.append(
            {
                "action": a["name"],
                "description": a["description"],
                "requires_confirm": a["requires_confirm"],
                "params_schema": a["params_schema"],
            }
        )
    text = "\n".join(
        "- %s：%s%s" % (a["action"], a["description"], "（需员工确认）" if a["requires_confirm"] else "")
        for a in items
    )
    return text, {"actions": items}


def _wait_session(session_id: str, wait_seconds: int) -> Dict[str, Any]:
    deadline = now() + max(0, wait_seconds)
    while True:
        expire_pending_sessions()
        row = get_session(session_id)
        if not row:
            return {}
        if row["status"] != "pending" or now() >= deadline:
            return row
        time.sleep(0.5)


def tool_request_session(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    node_id = str(args.get("node_id") or "").strip()
    reason = str(args.get("reason") or (brand_name() + " 远程协助排查"))[:300]
    operator = str(args.get("operator") or (brand_dept() + "AI"))[:80]
    try:
        wait_seconds = int(args.get("wait_seconds", 15))
    except Exception:
        wait_seconds = 15
    wait_seconds = max(0, min(30, wait_seconds))
    row = get_node(node_id)
    if not row:
        raise RuntimeError("节点不存在：%s" % node_id)
    if node_id not in CONNECTIONS:
        raise RuntimeError("节点 %s 当前不在线，请让员工启动桌面代理程序后再试。" % node_id)

    # 优先复用已有进行中的会话
    with DB_LOCK:
        active = DB.execute(
            "SELECT * FROM sessions WHERE node_id=? AND status IN ('pending','accepted') AND expires_at>? ORDER BY created_at DESC LIMIT 1",
            (node_id, now()),
        ).fetchone()
    if active:
        if active["status"] == "pending":
            # 员工端可能重连丢过弹窗，这里重发确认请求（客户端按 session_id 去重）
            try:
                await_send_sync(node_id, {
                    "type": "session_request",
                    "session_id": active["id"],
                    "requester": active["requester"] or operator,
                    "reason": active["reason"] or reason,
                    "expires_in": max(0, int(active["expires_at"] - now())),
                })
            except Exception:
                pass
        cur = _wait_session(active["id"], wait_seconds)
        status = cur["status"]
        if status == "accepted":
            text = "已有进行中的协助会话：%s（已获员工允许，剩余约 %d 秒）。可直接用 desktop_run_action 执行动作。" % (
                cur["id"],
                max(0, int(cur["expires_at"] - now())),
            )
        elif status == "pending":
            text = "协助会话 %s 仍等待员工在电脑托盘点击『允许协助』。请让员工看电脑弹窗，然后调用 desktop_session_status 查询。" % cur["id"]
        else:
            text = "协助会话 %s 状态：%s。" % (cur["id"], status)
        return text, {
            "session_id": cur["id"],
            "node_id": node_id,
            "status": status,
            "expires_in": max(0, int(cur["expires_at"] - now())),
        }

    sid = "S-" + secrets.token_hex(4).upper()
    t = now()
    help_fresh = bool(row.get("help_requested")) and (
        (row.get("help_requested_at") or 0) + int(CFG.get("help_request_ttl", 1800)) > t
    )
    direct_managed = bool(row.get("direct_managed"))
    if help_fresh or direct_managed:
        # 员工自己发起了协助申请（视为同意），或该电脑已设为部门直管（免确认），直接接通
        status = "accepted"
        expires = t + int(CFG.get("session_ttl", 900))
        with DB_LOCK:
            DB.execute(
                "INSERT INTO sessions(id,node_id,requester,reason,status,created_at,expires_at,accepted_at) VALUES (?,?,?,?,?,?,?,?)",
                (sid, node_id, operator, reason, "accepted", t, expires, t),
            )
            if help_fresh:
                DB.execute(
                    "UPDATE nodes SET help_requested=0,help_requested_at=NULL,help_problem_type=NULL,help_note=NULL WHERE node_id=?",
                    (node_id,),
                )
                DB.execute(
                    "UPDATE help_requests SET status='handled', handled_at=?, handled_by=? WHERE node_id=? AND status='pending'",
                    (t, operator, node_id),
                )
            DB.commit()
        audit("session_auto_accept", node_id=node_id, session_id=sid, operator=operator, via="direct_managed" if direct_managed else "help_request")
        await_ok = await_send_sync(node_id, {
            "type": "session_started",
            "session_id": sid,
            "requester": operator,
            "reason": reason,
            "expires_in": int(CFG.get("session_ttl", 900)),
            "direct_managed": direct_managed,
        })
        if not await_ok:
            with DB_LOCK:
                DB.execute("UPDATE sessions SET status='expired',closed_at=? WHERE id=?", (now(), sid))
                DB.commit()
            raise RuntimeError("会话建立失败：节点连接已断开")
        text = "已接入员工 %s 的电脑（%s），会话 %s 已生效，剩余约 %d 分钟%s。可调用 desktop_run_action 执行白名单动作。" % (
            row["employee_name"] or row["name"],
            node_id,
            sid,
            int(CFG.get("session_ttl", 900)) // 60,
            "（" + brand_dept() + "直管电脑，免员工确认）" if direct_managed else "",
        )
        return text, {"session_id": sid, "node_id": node_id, "status": status, "expires_in": expires}

    expires = t + int(CFG.get("session_request_ttl", 300))
    with DB_LOCK:
        DB.execute(
            "INSERT INTO sessions(id,node_id,requester,reason,status,created_at,expires_at) VALUES (?,?,?,?,?,?,?)",
            (sid, node_id, operator, reason, "pending", t, expires),
        )
        DB.commit()
    audit("session_request", node_id=node_id, session_id=sid, operator=operator, reason=reason)
    sent = await_send_sync(node_id, {
        "type": "session_request",
        "session_id": sid,
        "requester": operator,
        "reason": reason,
        "expires_in": int(CFG.get("session_request_ttl", 300)),
    })
    if not sent:
        with DB_LOCK:
            DB.execute("UPDATE sessions SET status='expired',closed_at=? WHERE id=?", (now(), sid))
            DB.commit()
        raise RuntimeError("会话请求发送失败：节点连接已断开")
    cur = _wait_session(sid, wait_seconds)
    status = cur.get("status", "pending")
    if status == "accepted":
        text = "员工已在电脑托盘点击允许，协助会话 %s 生效，剩余约 %d 秒。可调用 desktop_run_action 执行白名单动作。" % (
            sid,
            max(0, int(cur["expires_at"] - now())),
        )
    elif status == "denied":
        text = "员工拒绝了本次协助请求（会话 %s）。" % sid
    elif status == "pending":
        text = "已向节点 %s 发出协助请求（会话 %s），正在等待员工在电脑托盘点击『允许协助』。请稍后调用 desktop_session_status 查询。" % (
            node_id,
            sid,
        )
    else:
        text = "协助请求未生效：状态 %s（会话 %s）。" % (status, sid)
    return text, {
        "session_id": sid,
        "node_id": node_id,
        "status": status,
        "expires_in": max(0, int(cur.get("expires_at", expires) - now())),
    }


def await_send_sync(node_id: str, payload: Dict[str, Any]) -> bool:
    """在同步工具函数里把发送任务投递到主事件循环执行。"""
    if APP_LOOP is None:
        return False
    try:
        fut = asyncio.run_coroutine_threadsafe(send_node(node_id, payload), APP_LOOP)
        return bool(fut.result(timeout=5))
    except Exception:
        return False


def tool_session_status(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    sid = str(args.get("session_id") or "").strip()
    expire_pending_sessions()
    row = get_session(sid)
    if not row:
        raise RuntimeError("会话不存在：%s" % sid)
    with DB_LOCK:
        acts = [
            dict(r)
            for r in DB.execute(
                "SELECT id,action,status,error,created_at,finished_at FROM actions WHERE session_id=? ORDER BY created_at DESC LIMIT 10",
                (sid,),
            ).fetchall()
        ]
    status = row["status"]
    remain = max(0, int(row["expires_at"] - now())) if status in ("pending", "accepted") else 0
    lines = ["会话 %s：%s，节点 %s，剩余 %d 秒。" % (sid, status, row["node_id"], remain)]
    if status == "pending":
        lines.append("等待员工在电脑托盘点击『允许协助』。")
    elif status == "accepted":
        lines.append("员工已允许，可执行白名单动作。")
    elif status == "denied":
        lines.append("员工已拒绝本次协助。")
    elif status == "closed":
        lines.append("会话已关闭。")
    elif status == "expired":
        lines.append("会话已过期，需要重新发起。")
    for a in acts:
        lines.append("- 动作 %s %s %s" % (a["action"], a["status"], (a.get("error") or "")[:160]))
    data = {
        "session_id": sid,
        "node_id": row["node_id"],
        "status": status,
        "expires_in": remain,
        "actions": acts,
    }
    return "\n".join(lines), data


def _validate_action_params(action: str, params: Dict[str, Any]) -> Dict[str, Any]:
    params = params if isinstance(params, dict) else {}
    if action == "port_test":
        host = str(params.get("host") or "").strip()
        if not host or len(host) > 253 or not re.match(r"^[A-Za-z0-9][A-Za-z0-9.\-:]*$", host):
            raise RuntimeError("port_test 参数 host 不合法")
        try:
            port = int(params.get("port"))
        except Exception:
            raise RuntimeError("port_test 参数 port 必须是 1-65535 的整数")
        if port < 1 or port > 65535:
            raise RuntimeError("port_test 参数 port 必须是 1-65535 的整数")
        out: Dict[str, Any] = {"host": host, "port": port}
        if "timeout_ms" in params:
            try:
                out["timeout_ms"] = max(500, min(5000, int(params.get("timeout_ms"))))
            except Exception:
                out["timeout_ms"] = 2500
        return out
    if action == "net_diag":
        if "domains" in params:
            doms = params.get("domains") or []
            if not isinstance(doms, list) or len(doms) > 5:
                raise RuntimeError("net_diag 的 domains 最多 5 个域名")
            clean = []
            for d in doms:
                s = str(d or "").strip()
                if not s or len(s) > 253 or not re.match(r"^[A-Za-z0-9][A-Za-z0-9.\-]{0,252}$", s):
                    raise RuntimeError("net_diag 的 domains 含非法域名")
                clean.append(s)
            return {"domains": clean}
        return {"domains": TEST_DOMAINS}
    if action in ("dns_set_company",):
        if not DNS_SERVERS:
            raise RuntimeError("服务端尚未配置 dns_servers，请管理员在 config.json 中配置公司 DNS 后再执行")
        return {"servers": DNS_SERVERS}
    if action in ("sys_info", "installed_apps", "dns_flush", "dns_set_dhcp"):
        return {}
    raise RuntimeError("不支持的动作：%s" % action)


def tool_run_action(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    sid = str(args.get("session_id") or "").strip()
    action = str(args.get("action") or "").strip()
    operator = str(args.get("operator") or (brand_dept() + "AI"))[:80]
    if action not in ACTIONS:
        raise RuntimeError("不在白名单内的动作：%s。可调用 desktop_list_actions 查看允许的动作。" % action)
    expire_pending_sessions()
    srow = get_session(sid)
    if not srow:
        raise RuntimeError("会话不存在：%s" % sid)
    if srow["status"] != "accepted":
        raise RuntimeError("会话 %s 当前状态为 %s，尚未获员工允许或已失效，不能执行动作。" % (sid, srow["status"]))
    if srow["expires_at"] < now():
        raise RuntimeError("会话 %s 已过期，请重新发起协助。" % sid)
    node_id = srow["node_id"]
    if node_id not in CONNECTIONS:
        raise RuntimeError("节点 %s 已离线，无法执行动作。" % node_id)
    params = _validate_action_params(action, args.get("params") or {})
    cat = ACTIONS[action]
    aid = "A-" + secrets.token_hex(4).upper()
    t = now()
    confirm = bool(cat.get("requires_confirm", False))
    confirm_text = str(cat.get("confirm_text") or cat.get("description") or action)
    with DB_LOCK:
        DB.execute(
            "INSERT INTO actions(id,session_id,node_id,operator,action,params_json,requires_confirm,confirm_text,status,created_at) VALUES (?,?,?,?,?,?,?,?,?,?)",
            (aid, sid, node_id, operator, action, json.dumps(params, ensure_ascii=False), 1 if confirm else 0, confirm_text, "sent", t),
        )
        DB.commit()
    audit("action_send", node_id=node_id, session_id=sid, action_id=aid, action=action, operator=operator, params=params)

    async def _send_and_wait() -> Dict[str, Any]:
        fut = asyncio.get_running_loop().create_future()
        ACTION_WAITERS[aid] = fut
        ok_send = await send_node(
            node_id,
            {
                "type": "action",
                "action_id": aid,
                "session_id": sid,
                "action": action,
                "params": params,
                "requires_confirm": confirm,
                "confirm_text": confirm_text,
            },
        )
        if not ok_send:
            ACTION_WAITERS.pop(aid, None)
            finish_action(aid, {"ok": False, "error": "动作下发失败：节点连接已断开"})
            return {"ok": False, "error": "动作下发失败：节点连接已断开"}
        try:
            return await asyncio.wait_for(fut, timeout=float(cat.get("timeout", 45)))
        except asyncio.TimeoutError:
            ACTION_WAITERS.pop(aid, None)
            payload = {"ok": False, "error": "执行超时（%s 秒），员工端可能未响应" % cat.get("timeout", 45)}
            finish_action(aid, payload)
            return payload

    try:
        payload = asyncio.run_coroutine_threadsafe(_send_and_wait(), APP_LOOP).result(timeout=float(cat.get("timeout", 45)) + 10)
    except Exception as exc:
        payload = {"ok": False, "error": "调度失败：%s" % exc}
        finish_action(aid, payload)

    ok = bool(payload.get("ok"))
    err = str(payload.get("error") or "")
    stdout = str(payload.get("stdout") or "")
    data = payload.get("data")
    if ok:
        text = "动作 %s 执行成功（%d ms）。" % (action, int(payload.get("duration_ms") or 0))
        if stdout:
            text += "\n" + stdout[:4000]
        if data is not None:
            text += "\n" + json.dumps(data, ensure_ascii=False)[:6000]
        return text, {"action_id": aid, "ok": True, "action": action, "data": data, "stdout": stdout, "duration_ms": payload.get("duration_ms")}
    text = "动作 %s 未完成：%s" % (action, err or "未知错误")
    if stdout:
        text += "\n" + stdout[:2000]
    return text, {"action_id": aid, "ok": False, "action": action, "error": err, "stdout": stdout, "data": data}


def tool_close_session(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    sid = str(args.get("session_id") or "").strip()
    row = get_session(sid)
    if not row:
        raise RuntimeError("会话不存在：%s" % sid)
    if row["status"] not in ("closed", "expired"):
        with DB_LOCK:
            DB.execute("UPDATE sessions SET status='closed',closed_at=? WHERE id=?", (now(), sid))
            DB.commit()
        await_send_sync(row["node_id"], {"type": "session_closed", "session_id": sid, "reason": brand_name() + " 已结束协助"})
        audit("session_close", node_id=row["node_id"], session_id=sid)
    return "已关闭协助会话 %s。" % sid, {"session_id": sid, "status": "closed"}


def tool_submit_result(args: Dict[str, Any]) -> Tuple[str, Dict[str, Any]]:
    sid = str(args.get("session_id") or "").strip()
    problem = str(args.get("problem") or "").strip()[:500]
    cause = str(args.get("cause") or "").strip()[:500]
    solution = str(args.get("solution") or "").strip()[:1000]
    if not sid:
        raise RuntimeError("缺少 session_id")
    if not problem or not cause or not solution:
        raise RuntimeError("problem（问题是什么）、cause（怎么出现的）、solution（怎么解决的）三项都需要填写")
    row = get_session(sid)
    if not row:
        raise RuntimeError("会话不存在：%s" % sid)
    operator = str(CFG.get("admin_user") or (brand_dept() + " AI"))
    t = now()
    with DB_LOCK:
        DB.execute(
            "UPDATE sessions SET result_problem=?,result_cause=?,result_solution=?,result_at=?,result_by=? WHERE id=?",
            (problem, cause, solution, t, operator, sid),
        )
        DB.commit()
    sent = await_send_sync(row["node_id"], {
        "type": "case_result",
        "session_id": sid,
        "problem": problem,
        "cause": cause,
        "solution": solution,
        "sender": brand_dept() + " AI",
    }) if row["node_id"] in CONNECTIONS else False
    audit("case_result", operator=operator, node_id=row["node_id"], session_id=sid, problem=problem, cause=cause, solution=solution, sent=sent)
    text = "处理结果已保存并%s员工端（会话 %s）：\n- 问题是什么：%s\n- 怎么出现的：%s\n- 怎么解决的：%s" % (
        "推送到" if sent else "保存，但员工端当前离线暂未送达",
        sid, problem, cause, solution,
    )
    return text, {"session_id": sid, "sent": sent, "problem": problem, "cause": cause, "solution": solution, "result_at": t}


TOOL_DEFS = [
    {
        "name": "desktop_list_nodes",
        "description": "列出已安装桌面运维客户端的员工电脑节点、在线状态、IP/主机名以及员工是否在托盘主动申请了远程协助。远程协助前先调用本工具确认节点。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "keyword": {"type": "string", "description": "按节点ID/姓名/部门/主机名/IP筛选"},
                "only_online": {"type": "boolean", "description": "只看在线节点"},
            },
        },
        "handler": tool_list_nodes,
    },
    {
        "name": "desktop_get_help_request",
        "description": "按节点ID拉取员工主动申请协助的详情（问题类型、问题描述、员工/部门、电脑/IP、申请时间、是否在线）。当用户给出一个节点ID或要求处理某员工的协助申请时，先调用本工具获取详情，再调用 desktop_request_session 发起协助。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "node_id": {"type": "string", "description": "节点ID，如 it-test-01"},
            },
            "required": ["node_id"],
        },
        "handler": tool_get_help_request,
    },
    {
        "name": "desktop_list_actions",
        "description": "列出当前允许在员工电脑上执行的运维动作目录（白名单）、每个动作是否需员工确认及参数要求。",
        "inputSchema": {"type": "object", "properties": {}},
        "handler": tool_list_actions,
    },
    {
        "name": "desktop_request_session",
        "description": "向指定员工电脑发起协助会话。若员工已在托盘提交协助申请会自动接入；否则员工电脑会弹出确认框，需员工点击允许。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "node_id": {"type": "string", "description": "节点ID，如 DS-PC-001"},
                "reason": {"type": "string", "description": "协助原因，展示给员工"},
                "wait_seconds": {"type": "integer", "description": "最多等待员工确认秒数，0-30，默认15"},
            },
            "required": ["node_id"],
        },
        "handler": tool_request_session,
    },
    {
        "name": "desktop_session_status",
        "description": "查询协助会话状态（pending/accepted/denied/expired/closed）及最近执行的动作。",
        "inputSchema": {
            "type": "object",
            "properties": {"session_id": {"type": "string"}},
            "required": ["session_id"],
        },
        "handler": tool_session_status,
    },
    {
        "name": "desktop_run_action",
        "description": "在员工已允许的协助会话里执行白名单动作。action 必须是 desktop_list_actions 返回的动作；如 net_diag、port_test、dns_flush、dns_set_dhcp、dns_set_company、sys_info、installed_apps。修改 DNS 类动作员工端还会二次确认。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "session_id": {"type": "string"},
                "action": {"type": "string"},
                "params": {"type": "object", "description": "动作参数，按动作 schema 传入"},
            },
            "required": ["session_id", "action"],
        },
        "handler": tool_run_action,
    },
    {
        "name": "desktop_submit_result",
        "description": "把最终处理结果通过员工端弹窗告知员工：问题是什么(problem)、怎么出现的(cause)、怎么解决的(solution)。排查完成、关闭会话前调用；三项均为必填中文说明，尽量用员工能听懂的话总结。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "session_id": {"type": "string"},
                "problem": {"type": "string", "description": "问题是什么（现象）"},
                "cause": {"type": "string", "description": "问题是怎么出现的（原因）"},
                "solution": {"type": "string", "description": "我们是怎么解决的（处理措施与结果）"},
            },
            "required": ["session_id", "problem", "cause", "solution"],
        },
        "handler": tool_submit_result,
    },
    {
        "name": "desktop_close_session",
        "description": "结束协助会话并通知员工端退出协助状态。",
        "inputSchema": {
            "type": "object",
            "properties": {"session_id": {"type": "string"}},
            "required": ["session_id"],
        },
        "handler": tool_close_session,
    },
]
TOOL_HANDLERS = {t["name"]: t["handler"] for t in TOOL_DEFS}
TOOL_SCHEMAS = [{k: v for k, v in t.items() if k != "handler"} for t in TOOL_DEFS]

def server_instructions() -> str:
    b = get_brand()
    return (
        "%s（%s）AI 助手使用说明：\n"
        "0. 如果用户只提供了一个节点ID（例如 it-test-01）或让你处理员工协助申请：先调用 desktop_get_help_request(node_id) 拉取申请详情（问题类型/描述/员工/电脑），不要要求用户再粘贴详情。\n"
        "1. 需要浏览所有节点时调用 desktop_list_nodes 查看在线状态与 help_requested=true 的节点。\n"
        "2. 调用 desktop_request_session(node_id, reason) 发起协助；如需员工确认，可等待十几秒后调用 desktop_session_status 查看状态。员工端确认后服务端会下发 session_started。\n"
        "3. 会话 accepted 后，先调用 desktop_list_actions 查看白名单动作，再调用 desktop_run_action 执行诊断；修改 DNS 等动作会由员工端二次确认。\n"
        "4. 常见排查顺序：desktop_run_action net_diag -> 若 DNS 异常，可依次尝试 dns_flush、dns_set_dhcp 或 dns_set_company，再执行 net_diag 验证。\n"
        "5. 若执行大结果动作中断/节点离线，先调用 desktop_session_status 查看会话，再调用 desktop_list_nodes 确认节点是否在线；不要重复卡在 pending 会话。\n"
        "6. 排查结束后，先调用 desktop_submit_result(session_id, problem, cause, solution)，用通俗中文向员工说明：问题是什么、怎么出现的、怎么解决的；员工端会弹出处理结果窗口。然后再调用 desktop_close_session。\n"
        "7. 不要要求员工提供密码；不要尝试执行白名单以外的命令。管理员人工远程桌面只在已接通的会话里由管理端开启，AI 不直接操作桌面。"
    ) % (b.get("brand_name") or "云枢桌面运维", b.get("support_dept") or "运维中心")


# ---------------------------------------------------------------------------
# Streamable HTTP MCP 实现（POST /mcp）
# ---------------------------------------------------------------------------
MCP_SESSIONS: Dict[str, float] = {}


def mcp_auth_ok(request: Request) -> bool:
    # 1) 电脑设备授权：每台电脑独立凭证，管理员在后台授权后生效
    device_id = (request.query_params.get("device_id") or "").strip()
    device_token = (request.query_params.get("device_token") or "").strip()
    if device_id and device_token:
        with DB_LOCK:
            row = DB.execute(
                "SELECT client_id, secret_hash, status, machine_id FROM mcp_clients WHERE client_id=?",
                (device_id,),
            ).fetchone()
        if not row or row["status"] != "authorized":
            return False
        if is_blacklisted(row["machine_id"] or "", device_id):
            with DB_LOCK:
                DB.execute("UPDATE mcp_clients SET status='blacklisted' WHERE client_id=?", (device_id,))
                DB.commit()
            return False
        if not hmac.compare_digest(row["secret_hash"], hash_token(device_token)):
            return False
        with DB_LOCK:
            DB.execute(
                "UPDATE mcp_clients SET last_seen=?, ip=? WHERE client_id=?",
                (now(), client_ip(request), device_id),
            )
            DB.commit()
        return True
    # 2) 管理员/服务器排障用的主 token（只接受请求头，不再接受 URL query 里的旧 token）
    expected = str(CFG.get("mcp_token") or "")
    if not expected:
        return False
    supplied = ""
    auth = request.headers.get("authorization") or ""
    if auth.lower().startswith("bearer "):
        supplied = auth[7:].strip()
    else:
        supplied = request.headers.get("x-ops-token") or ""
    return bool(supplied) and hmac.compare_digest(supplied, expected)


def mcp_rpc(req: Dict[str, Any]) -> Optional[Dict[str, Any]]:
    method = req.get("method") or ""
    msg_id = req.get("id")
    is_notification = "id" not in req
    if method == "initialize":
        res = {
            "protocolVersion": (req.get("params") or {}).get("protocolVersion") or "2024-11-05",
            "capabilities": {"tools": {"listChanged": False}},
            "serverInfo": {"name": "deskops", "title": get_brand().get("brand_name") or "云枢桌面运维", "version": VERSION},
            "instructions": server_instructions(),
        }
        return None if is_notification else {"jsonrpc": "2.0", "id": msg_id, "result": res}
    if method in ("notifications/initialized", "initialized", "notifications/cancelled"):
        return None
    if method == "ping":
        return None if is_notification else {"jsonrpc": "2.0", "id": msg_id, "result": {}}
    if method == "tools/list":
        return None if is_notification else {"jsonrpc": "2.0", "id": msg_id, "result": {"tools": TOOL_SCHEMAS}}
    if method == "tools/call":
        params = req.get("params") or {}
        name = params.get("name")
        args = params.get("arguments") or {}
        handler = TOOL_HANDLERS.get(name)
        if not handler:
            err = {"code": -32602, "message": "未知工具：%s" % name}
            return None if is_notification else {"jsonrpc": "2.0", "id": msg_id, "error": err}
        try:
            text, data = handler(args if isinstance(args, dict) else {})
            result = {
                "content": [{"type": "text", "text": text}],
                "structuredContent": data,
                "isError": False,
            }
        except Exception as exc:
            result = {
                "content": [{"type": "text", "text": str(exc)}],
                "isError": True,
            }
        return None if is_notification else {"jsonrpc": "2.0", "id": msg_id, "result": result}
    err = {"code": -32601, "message": "不支持的方法：%s" % method}
    return None if is_notification else {"jsonrpc": "2.0", "id": msg_id, "error": err}


@app.options("/mcp")
async def mcp_options() -> Response:
    return Response(
        status_code=204,
        headers={
            "Access-Control-Allow-Origin": "*",
            "Access-Control-Allow-Methods": "POST, GET, OPTIONS",
            "Access-Control-Allow-Headers": "Content-Type, Authorization, Mcp-Session-Id",
            "Access-Control-Expose-Headers": "Mcp-Session-Id",
        },
    )


@app.get("/mcp")
async def mcp_get() -> Response:
    return Response(status_code=405, headers={"Allow": "POST, OPTIONS"})


@app.post("/mcp")
async def mcp_post(request: Request) -> Response:
    if not mcp_auth_ok(request):
        return JSONResponse(
            status_code=401,
            content={"ok": False, "error": "本机未获授权或已吊销：请管理员在后台授权此电脑，或运行本机注册脚本重新认证。"},
        )
    try:
        payload = await request.json()
    except Exception:
        return JSONResponse(status_code=400, content={"jsonrpc": "2.0", "error": {"code": -32700, "message": "JSON 解析失败"}})
    sid = request.headers.get("mcp-session-id") or ""
    if not sid:
        sid = uuid.uuid4().hex
    MCP_SESSIONS[sid] = now()
    items = payload if isinstance(payload, list) else [payload]
    responses = []
    for it in items:
        if not isinstance(it, dict):
            continue
        try:
            res = await asyncio.to_thread(mcp_rpc, it)
        except Exception as exc:
            res = {"jsonrpc": "2.0", "id": it.get("id"), "error": {"code": -32603, "message": "内部错误：%s" % exc}}
        if res is not None:
            responses.append(res)
    headers = {"Mcp-Session-Id": sid, "Access-Control-Allow-Origin": "*", "Access-Control-Expose-Headers": "Mcp-Session-Id"}
    if not responses:
        return Response(status_code=202, headers=headers)
    out: Any = responses if isinstance(payload, list) else responses[0]
    accept = (request.headers.get("accept") or "").lower()
    if "text/event-stream" in accept and "application/json" not in accept:
        body = "event: message\ndata: %s\n\n" % json.dumps(out, ensure_ascii=False)
        return Response(content=body, media_type="text/event-stream; charset=utf-8",
                        headers=dict(headers, **{"Cache-Control": "no-cache"}))
    return JSONResponse(content=out, headers=headers)


# ---------------------------------------------------------------------------
# 员工电脑自动注册（HkOpsAgent 首次运行免配置接入）
# ---------------------------------------------------------------------------
def _ws_url() -> str:
    return public_base_url().replace("https://", "wss://").replace("http://", "ws://") + "/agent/ws"


@app.get("/api/agent/help-form")
async def agent_help_form() -> JSONResponse:
    """员工端申请协助弹窗动态配置（问题类型与表单文案均由后台维护）。"""
    form = get_help_form(False)
    return JSONResponse(content={"ok": True, **form}, headers={"Cache-Control": "no-store"})


@app.get("/api/brand")
async def api_brand() -> JSONResponse:
    """公开品牌配置：客户端、登录页、接入指南动态读取。"""
    return JSONResponse({"ok": True, **public_brand()}, headers={"Cache-Control": "no-store"})


@app.post("/api/agent/register")
async def agent_register(request: Request) -> JSONResponse:
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    hostname = str(body.get("hostname") or "").strip()[:120] or "未知电脑"
    username = str(body.get("username") or "").strip()[:120]
    os_name = str(body.get("os") or "").strip()[:160]
    agent_version = str(body.get("agent_version") or "").strip()[:40]
    ip = client_ip(request)
    t = now()
    reg_id = "AR-" + secrets.token_hex(3).upper()
    secret = "dks_" + secrets.token_urlsafe(24)
    with DB_LOCK:
        node_id = ""
        for _ in range(20):
            cand = "DS-" + secrets.token_hex(3).upper()
            if not DB.execute("SELECT 1 FROM nodes WHERE node_id=?", (cand,)).fetchone() and not DB.execute(
                "SELECT 1 FROM agent_enrollments WHERE node_id=?", (cand,)
            ).fetchone():
                node_id = cand
                break
        if not node_id:
            return JSONResponse(status_code=500, content={"ok": False, "error": "节点编号生成失败，请重试"})
        # 同一台电脑之前未审核的旧申请作废，避免后台堆积多条
        old_pending = DB.execute(
            "SELECT reg_id FROM agent_enrollments WHERE status='pending' AND hostname=? AND username=?",
            (hostname, username),
        ).fetchall()
        for old in old_pending:
            DB.execute("DELETE FROM agent_enrollments WHERE reg_id=?", (old["reg_id"],))
        DB.execute(
            "INSERT INTO agent_enrollments(reg_id,node_id,secret_hash,hostname,username,os,ip,agent_version,status,created_at,last_seen) VALUES (?,?,?,?,?,?,?,?,?,?,?)",
            (reg_id, node_id, hash_token(secret), hostname, username, os_name, ip, agent_version, "pending", t, t),
        )
        DB.commit()
    audit("enrollment_register", operator=hostname, node_id=node_id, reg_id=reg_id, username=username, ip=ip, os=os_name, agent_version=agent_version)
    return JSONResponse({
        "ok": True,
        "reg_id": reg_id,
        "node_id": node_id,
        "secret": secret,
        "status": "pending",
        "poll_seconds": 3,
        "message": "已自动注册到%s服务器，等待%s审核接入；审核通过后本机将自动连接。" % (
            get_brand().get("brand_name") or "云枢桌面运维",
            get_brand().get("support_dept") or "运维中心",
        ),
    })


@app.get("/api/agent/status")
async def agent_enrollment_status(request: Request) -> JSONResponse:
    reg_id = (request.query_params.get("reg_id") or "").strip()
    secret = (request.query_params.get("secret") or "").strip()
    if not reg_id or not secret:
        return JSONResponse(status_code=400, content={"ok": False, "error": "缺少注册参数"})
    with DB_LOCK:
        row = DB.execute("SELECT * FROM agent_enrollments WHERE reg_id=?", (reg_id,)).fetchone()
    if not row or not hmac.compare_digest(row["secret_hash"], hash_token(secret)):
        return JSONResponse(status_code=401, content={"ok": False, "error": "注册凭证无效"})
    status = row["status"]
    with DB_LOCK:
        DB.execute("UPDATE agent_enrollments SET last_seen=?, ip=? WHERE reg_id=?", (now(), client_ip(request), reg_id))
        DB.commit()
        if status == "approved":
            node = DB.execute("SELECT node_id FROM nodes WHERE node_id=?", (row["node_id"],)).fetchone()
            if not node:
                status = "revoked"
    out: Dict[str, Any] = {"ok": True, "reg_id": reg_id, "node_id": row["node_id"], "status": status, "hostname": row["hostname"]}
    if status == "approved":
        out["access_token"] = secret
        out["ws_url"] = _ws_url()
        out["message"] = "%s已审核通过，本机正在接入" % brand_dept()
    elif status == "pending":
        out["poll_seconds"] = 3
        out["message"] = "等待%s审核接入，请保持程序窗口打开" % brand_dept()
    elif status == "rejected":
        out["message"] = "本次接入申请被%s拒绝，请联系%s处理" % (brand_dept(), brand_dept())
    elif status == "revoked":
        out["message"] = "本机节点已被删除或授权已失效，请联系%s重新审核" % brand_dept()
    return JSONResponse(out)


# ---------------------------------------------------------------------------
# 电脑 MCP 接入认证 + 管理后台 API
# ---------------------------------------------------------------------------
@app.post("/api/device/register")
async def device_register(request: Request) -> JSONResponse:
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    hostname = str(body.get("hostname") or "").strip()[:120] or "未知电脑"
    username = str(body.get("username") or "").strip()[:120]
    os_name = str(body.get("os") or "").strip()[:160]
    label = str(body.get("label") or "").strip()[:120]
    machine_id = re.sub(r"[^A-Za-z0-9_.:-]", "", str(body.get("machine_id") or "").strip())[:128]
    ip = client_ip(request)
    t = now()
    brand = get_brand()
    if is_blacklisted(machine_id, ""):
        audit("device_register_blocked", operator=hostname, ip=ip, machine_id=machine_id, hostname=hostname)
        return JSONResponse(status_code=403, content={
            "ok": False,
            "blacklisted": True,
            "error": "该电脑已被管理员列入 MCP 接入黑名单，禁止接入。请联系%s解除。" % (brand.get("support_dept") or "管理员"),
        })
    client_id = "PC-" + secrets.token_hex(3).upper()
    secret = "dkm_" + secrets.token_urlsafe(32)
    with DB_LOCK:
        DB.execute(
            "INSERT INTO mcp_clients(client_id,secret_hash,machine_id,hostname,username,os,label,ip,status,created_at) VALUES (?,?,?,?,?,?,?,?,?,?)",
            (client_id, hash_token(secret), machine_id, hostname, username, os_name, label, ip, "pending", t),
        )
        DB.commit()
    audit("device_register", operator=hostname, ip=ip, client_id=client_id, username=username, machine_id=machine_id)
    return JSONResponse({
        "ok": True,
        "client_id": client_id,
        "secret": secret,
        "status": "pending",
        "admin_url": public_base_url() + "/admin",
        "message": "已提交电脑认证申请，请管理员在后台授权",
    })


@app.get("/api/device/status")
async def device_status(request: Request) -> JSONResponse:
    client_id = (request.query_params.get("client_id") or "").strip()
    secret = (request.query_params.get("secret") or "").strip()
    if not client_id or not secret:
        return JSONResponse(status_code=400, content={"ok": False, "error": "缺少电脑认证参数"})
    with DB_LOCK:
        row = DB.execute("SELECT * FROM mcp_clients WHERE client_id=?", (client_id,)).fetchone()
    if not row or not hmac.compare_digest(row["secret_hash"], hash_token(secret)):
        return JSONResponse(status_code=401, content={"ok": False, "error": "电脑认证凭证无效"})
    status = row["status"]
    with DB_LOCK:
        DB.execute("UPDATE mcp_clients SET last_seen=?, ip=? WHERE client_id=?", (now(), client_ip(request), client_id))
        DB.commit()
    out: Dict[str, Any] = {
        "ok": True,
        "client_id": client_id,
        "status": status,
        "hostname": row["hostname"],
        "server_time": int(now()),
    }
    if status == "authorized":
        out["mcp_url"] = public_base_url() + "/mcp?" + urlencode({"device_id": client_id, "device_token": secret})
        out["message"] = "已授权，可连接 MCP"
    elif status == "pending":
        out["message"] = "等待管理员在后台授权"
    elif status == "rejected":
        out["message"] = "本次电脑认证申请已被管理员拒绝"
    elif status == "revoked":
        out["message"] = "本机授权已被管理员吊销"
    elif status == "blacklisted":
        out["message"] = "本机已被管理员列入黑名单，禁止接入 MCP"
    else:
        out["message"] = "当前状态：" + status
    return JSONResponse(out)


ADMIN_SESSIONS: Dict[str, float] = {}
LOGIN_FAILS: Dict[str, List[float]] = {}
LOGIN_FAILS_LOCK = threading.Lock()
LOGIN_FAIL_WINDOW = 300.0
LOGIN_FAIL_LIMIT = 10


def login_guard_blocked(ip: str) -> bool:
    t = time.time()
    with LOGIN_FAILS_LOCK:
        arr = [x for x in LOGIN_FAILS.get(ip, []) if t - x < LOGIN_FAIL_WINDOW]
        if arr:
            LOGIN_FAILS[ip] = arr
        else:
            LOGIN_FAILS.pop(ip, None)
        return len(arr) >= LOGIN_FAIL_LIMIT


def login_guard_record_fail(ip: str) -> None:
    t = time.time()
    with LOGIN_FAILS_LOCK:
        arr = [x for x in LOGIN_FAILS.get(ip, []) if t - x < LOGIN_FAIL_WINDOW]
        arr.append(t)
        LOGIN_FAILS[ip] = arr[-50:]


def login_guard_clear(ip: str) -> None:
    with LOGIN_FAILS_LOCK:
        LOGIN_FAILS.pop(ip, None)


@app.post("/api/admin/login")
async def admin_login(request: Request) -> JSONResponse:
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    username = str(body.get("username") or "").strip()
    password = str(body.get("password") or "")
    ip = client_ip(request)
    if login_guard_blocked(ip):
        audit("admin_login_blocked", operator=username, ip=ip)
        return JSONResponse(status_code=429, content={"ok": False, "error": "登录失败次数过多，请 5 分钟后再试"})
    expect_user = str(CFG.get("admin_user") or "admin")
    expect_pass = str(CFG.get("admin_password") or "")
    if not expect_pass or not (hmac.compare_digest(username, expect_user) and hmac.compare_digest(password, expect_pass)):
        login_guard_record_fail(ip)
        audit("admin_login_fail", operator=username, ip=ip)
        return JSONResponse(status_code=401, content={"ok": False, "error": "管理员账号或密码错误"})
    login_guard_clear(ip)
    tok = secrets.token_urlsafe(32)
    ADMIN_SESSIONS[tok] = now() + 12 * 3600
    audit("admin_login", operator=username, ip=ip)
    resp = JSONResponse({"ok": True, "user": username})
    resp.set_cookie(
        ADMIN_COOKIE_NAME,
        tok,
        max_age=12 * 3600,
        httponly=True,
        samesite="lax",
        secure=public_base_url().lower().startswith("https://"),
        path="/",
    )
    return resp


@app.post("/api/admin/logout")
async def admin_logout(request: Request) -> JSONResponse:
    tok = request.cookies.get(ADMIN_COOKIE_NAME) or ""
    if tok:
        ADMIN_SESSIONS.pop(tok, None)
    resp = JSONResponse({"ok": True})
    resp.delete_cookie(ADMIN_COOKIE_NAME, path="/")
    return resp


@app.get("/api/admin/overview")
async def admin_overview(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    expire_pending_sessions()
    expire_help_requests()
    with DB_LOCK:
        client_rows = [dict(r) for r in DB.execute(
            "SELECT * FROM mcp_clients ORDER BY CASE status WHEN 'pending' THEN 0 ELSE 1 END, created_at DESC LIMIT 200"
        ).fetchall()]
        node_rows = [dict(r) for r in DB.execute("SELECT * FROM nodes ORDER BY node_id").fetchall()]
        enrollment_rows = [dict(r) for r in DB.execute(
            "SELECT * FROM agent_enrollments ORDER BY CASE status WHEN 'pending' THEN 0 ELSE 1 END, created_at DESC LIMIT 200"
        ).fetchall()]
        help_rows = [dict(r) for r in DB.execute(
            "SELECT h.id,h.node_id,h.problem_type,h.note,h.created_at,n.name,n.employee_name,n.department,n.last_info "
            "FROM help_requests h LEFT JOIN nodes n ON n.node_id=h.node_id "
            "WHERE h.status='pending' ORDER BY h.created_at ASC LIMIT 50"
        ).fetchall()]
        session_rows = [dict(r) for r in DB.execute(
            "SELECT s.id,s.node_id,s.requester,s.reason,s.status,s.created_at,s.expires_at,s.accepted_at,s.closed_at,"
            "s.result_problem,s.result_cause,s.result_solution,s.result_at,s.result_by,"
            "n.name AS node_name,n.employee_name,n.department,"
            "(SELECT COUNT(*) FROM actions a WHERE a.session_id=s.id) AS actions_count "
            "FROM sessions s LEFT JOIN nodes n ON n.node_id=s.node_id "
            "ORDER BY CASE WHEN s.status IN ('pending','accepted') THEN 0 ELSE 1 END, s.created_at DESC LIMIT 50"
        ).fetchall()]
        audit_rows = [dict(r) for r in DB.execute(
            "SELECT ts,event,node_id,session_id,action_id,operator,detail FROM audit_log ORDER BY id DESC LIMIT 60"
        ).fetchall()]
        sess_n = DB.execute("SELECT COUNT(*) AS n FROM sessions WHERE status IN ('pending','accepted')").fetchone()["n"]
        blacklist_rows = [dict(r) for r in DB.execute(
            "SELECT id,kind,value,reason,created_by,created_at FROM blacklist ORDER BY id DESC LIMIT 200"
        ).fetchall()]
        build_rows = [dict(r) for r in DB.execute(
            "SELECT id,kind,filename,size,sha256,server_url,brand_name,created_at,created_by FROM client_builds ORDER BY created_at DESC LIMIT 30"
        ).fetchall()]
    clients = [mcp_client_public(r) for r in client_rows]
    nodes = [_node_public(r) for r in node_rows]
    enrollments = []
    for r in enrollment_rows:
        r.pop("secret_hash", None)
        enrollments.append(r)
    help_requests = []
    for h in help_rows:
        info = _parse_info(h)
        help_requests.append({
            "id": h["id"],
            "node_id": h["node_id"],
            "problem_type": h.get("problem_type") or "",
            "note": h["note"] or "",
            "created_at": h["created_at"],
            "name": h.get("name") or "未知电脑",
            "employee_name": h.get("employee_name") or "",
            "department": h.get("department") or "",
            "hostname": info.get("hostname", ""),
            "user": info.get("user", ""),
            "ip": info.get("ip", ""),
            "online": h["node_id"] in CONNECTIONS,
        })
    audits = []
    for a in audit_rows:
        try:
            d = json.loads(a.get("detail") or "{}")
        except Exception:
            d = {}
        if isinstance(d, dict):
            d.pop("operator", None)
            d.pop("node_id", None)
            d.pop("session_id", None)
            d.pop("action_id", None)
            a["detail"] = json.dumps(d, ensure_ascii=False)
        audits.append(a)
    return JSONResponse({
        "ok": True,
        "stats": {
            "nodes_total": len(nodes),
            "nodes_online": sum(1 for n in nodes if n["online"]),
            "clients_pending": sum(1 for c in clients if c["status"] == "pending"),
            "clients_authorized": sum(1 for c in clients if c["status"] == "authorized"),
            "active_sessions": sess_n,
            "help_pending": len(help_requests),
            "enrollments_pending": sum(1 for e in enrollments if e["status"] == "pending"),
        },
        "clients": clients,
        "nodes": nodes,
        "enrollments": enrollments,
        "help_requests": help_requests,
        "help_form": get_help_form(True),
        "sessions": session_rows,
        "audits": audits,
        "brand": public_brand(),
        "brand_full": get_brand(),
        "runtime_settings": {
            "admin_autostart": get_brand().get("admin_autostart") == "1",
            "agent_autostart": get_brand().get("agent_autostart") == "1",
        },
        "blacklist": blacklist_rows,
        "builds": [build_public(r) for r in build_rows],
        "templates": build_templates_status(),
    })


# ---------------- 商业化品牌与运行配置（白标） ----------------
@app.get("/api/admin/brand")
async def admin_get_brand(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    return JSONResponse({"ok": True, "brand": get_brand(), "public_brand": public_brand(), "templates": build_templates_status()})


@app.post("/api/admin/brand")
async def admin_update_brand(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    required = ("brand_name", "brand_short", "support_dept", "copy_help_text")
    updates: Dict[str, str] = {}
    for k, maxlen in BRAND_SETTING_LIMITS.items():
        if k not in body:
            continue
        val = str(body.get(k) or "").strip()[:maxlen]
        if k in required and not val:
            return JSONResponse(status_code=400, content={"ok": False, "error": "以下配置不能为空：%s" % k})
        if k == "brand_primary" and val and not re.match(r"^#[0-9A-Fa-f]{6}$", val):
            return JSONResponse(status_code=400, content={"ok": False, "error": "品牌主色需为 #RRGGBB 格式"})
        if k == "copy_help_text" and ("{node_id}" not in val or "{brand_name}" not in val):
            return JSONResponse(status_code=400, content={"ok": False, "error": "复制协助说明模板需包含 {brand_name} 和 {node_id} 两个占位符"})
        updates[k] = val
    for k in ("admin_autostart", "agent_autostart"):
        if k in body:
            updates[k] = "1" if bool(body.get(k)) else "0"
    if not updates:
        return JSONResponse(status_code=400, content={"ok": False, "error": "没有需要保存的配置"})
    with DB_LOCK:
        for k, v in updates.items():
            DB.execute("INSERT OR REPLACE INTO settings(key,value) VALUES (?,?)", (k, v))
        DB.commit()
    actor = str(CFG.get("admin_user") or "admin")
    audit("brand_update", operator=actor, **{k: v for k, v in updates.items() if k not in ("admin_autostart", "agent_autostart")})
    if "admin_autostart" in updates:
        audit("runtime_setting_update", operator=actor, key="admin_autostart", value=updates["admin_autostart"])
    if "agent_autostart" in updates:
        audit("runtime_setting_update", operator=actor, key="agent_autostart", value=updates["agent_autostart"])

    # 通知在线员工端品牌已更新
    try:
        for nid in list(CONNECTIONS.keys()):
            await send_node(nid, {"type": "brand_update", "brand": public_brand()})
    except Exception:
        pass

    builds: List[Dict[str, Any]] = []
    warnings: List[str] = []
    if bool(body.get("auto_build")):
        tpls = build_templates_status()
        for kind in ("agent", "admin"):
            if tpls[kind]["available"]:
                try:
                    builds.append(create_client_build(kind))
                except Exception as exc:
                    warnings.append("%s生成失败：%s" % (BUILD_KINDS[kind]["label"], exc))
            else:
                warnings.append("%s模板未就绪，跳过生成" % BUILD_KINDS[kind]["label"])
    return JSONResponse({
        "ok": True,
        "brand": get_brand(),
        "public_brand": public_brand(),
        "runtime_settings": {
            "admin_autostart": get_brand().get("admin_autostart") == "1",
            "agent_autostart": get_brand().get("agent_autostart") == "1",
        },
        "builds": builds,
        "warnings": warnings,
        "message": "品牌配置已保存" + ("，并已生成最新客户端" if builds else ""),
    })


@app.post("/api/admin/runtime-settings")
async def admin_update_runtime_settings(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    changed = {}
    with DB_LOCK:
        for k in ("admin_autostart", "agent_autostart"):
            if k in body:
                v = "1" if bool(body.get(k)) else "0"
                DB.execute("INSERT OR REPLACE INTO settings(key,value) VALUES (?,?)", (k, v))
                changed[k] = v == "1"
        DB.commit()
    actor = str(CFG.get("admin_user") or "admin")
    for k, v in changed.items():
        audit("runtime_setting_update", operator=actor, key=k, value="1" if v else "0")
    return JSONResponse({
        "ok": True,
        "runtime_settings": {
            "admin_autostart": get_brand().get("admin_autostart") == "1",
            "agent_autostart": get_brand().get("agent_autostart") == "1",
        },
    })


@app.post("/api/admin/builds")
async def admin_create_build(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    kind = str(body.get("kind") or "").strip()
    if kind not in BUILD_KINDS:
        return JSONResponse(status_code=400, content={"ok": False, "error": "客户端类型只能是 agent 或 admin"})
    try:
        bld = create_client_build(kind)
    except FileNotFoundError as exc:
        return JSONResponse(status_code=400, content={"ok": False, "error": str(exc)})
    except Exception as exc:
        return JSONResponse(status_code=500, content={"ok": False, "error": "生成失败：%s" % exc})
    return JSONResponse({"ok": True, "build": bld, "message": "%s已生成：%s" % (BUILD_KINDS[kind]["label"], bld["filename"])})


@app.delete("/api/admin/builds/{build_id}")
async def admin_delete_build(build_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM client_builds WHERE id=?", (build_id,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "构建记录不存在"})
        DB.execute("DELETE FROM client_builds WHERE id=?", (build_id,))
        DB.commit()
    try:
        p = Path(row["path"])
        if p.exists():
            p.unlink()
        if p.parent.exists():
            p.parent.rmdir()
    except Exception:
        pass
    audit("client_build_delete", operator=str(CFG.get("admin_user") or "admin"), build_id=build_id)
    return JSONResponse({"ok": True, "id": build_id})


@app.get("/download/build/{build_id}")
async def download_build(build_id: str) -> Response:
    with DB_LOCK:
        row = DB.execute("SELECT * FROM client_builds WHERE id=?", (build_id,)).fetchone()
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "客户端安装包不存在或已过期，请管理员重新生成"})
    p = Path(row["path"])
    if not p.exists():
        return JSONResponse(status_code=404, content={"ok": False, "error": "客户端文件已丢失，请管理员重新生成"})
    return FileResponse(str(p), media_type="application/octet-stream", filename=row["filename"])


@app.get("/api/admin/guide")
async def admin_guide(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    md = ai_guide_markdown()
    return Response(content=md, media_type="text/markdown; charset=utf-8",
                    headers={"Content-Disposition": 'inline; filename="AI接入与管理指南.md"'})


@app.get("/download/AI接入与管理指南.md")
async def download_guide() -> Response:
    md = ai_guide_markdown()
    return Response(content=md.encode("utf-8"), media_type="text/markdown; charset=utf-8",
                    headers={"Content-Disposition": "attachment; filename=AI_Guide.md"})


@app.get("/brand/icon.png")
async def brand_icon_png() -> Response:
    p = STATIC_BRAND_DIR / "icon.png"
    if p.exists():
        return FileResponse(str(p), media_type="image/png")
    return JSONResponse(status_code=404, content={"ok": False, "error": "no default icon"})


# ---------------- 员工端申请表单配置（问题类型/文案后台可调） ----------------
@app.get("/api/admin/help-form")
async def admin_get_help_form(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    return JSONResponse({"ok": True, **get_help_form(True)})


@app.post("/api/admin/help-form")
async def admin_update_help_form(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    mapping_str = {
        "title": ("help_form_title", 100),
        "prompt": ("help_form_prompt", 200),
        "desc_label": ("help_form_desc_label", 60),
        "tip": ("help_form_tip", 300),
        "consent_text": ("help_form_consent_text", 300),
    }
    mapping_bool = {
        "desc_enabled": "help_form_desc_enabled",
        "desc_required": "help_form_desc_required",
        "other_require_desc": "help_form_other_require_desc",
        "consent_required": "help_form_consent_required",
    }
    with DB_LOCK:
        for k, (sk, maxlen) in mapping_str.items():
            if k in body:
                val = str(body.get(k) or "").strip()[:maxlen]
                if not val:
                    return JSONResponse(status_code=400, content={"ok": False, "error": "配置项不能为空：" + k})
                DB.execute("INSERT OR REPLACE INTO settings(key,value) VALUES (?,?)", (sk, val))
        for k, sk in mapping_bool.items():
            if k in body:
                DB.execute("INSERT OR REPLACE INTO settings(key,value) VALUES (?,?)", (sk, "1" if bool(body.get(k)) else "0"))
        DB.commit()
    audit("help_form_update", operator=str(CFG.get("admin_user") or "admin"), **{k: body.get(k) for k in list(mapping_str.keys()) + list(mapping_bool.keys()) if k in body})
    return JSONResponse({"ok": True, **get_help_form(True)})


@app.post("/api/admin/help-problem-types")
async def admin_create_help_type(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    name = str(body.get("name") or "").strip()[:80]
    if not name:
        return JSONResponse(status_code=400, content={"ok": False, "error": "问题类型名称不能为空"})
    enabled = 1 if bool(body.get("enabled", True)) else 0
    requires_desc = 1 if bool(body.get("requires_desc", False)) else 0
    with DB_LOCK:
        mx = DB.execute("SELECT COALESCE(MAX(sort_order),0) AS m FROM help_problem_types").fetchone()["m"]
        try:
            sort_order = int(body.get("sort_order")) if body.get("sort_order") is not None else int(mx) + 10
        except Exception:
            sort_order = int(mx) + 10
        cur = DB.execute(
            "INSERT INTO help_problem_types(name,enabled,requires_desc,sort_order,created_at) VALUES (?,?,?,?,?)",
            (name, enabled, requires_desc, sort_order, now()),
        )
        tid = cur.lastrowid
        DB.commit()
    audit("help_type_create", operator=str(CFG.get("admin_user") or "admin"), id=tid, name=name)
    return JSONResponse({"ok": True, "id": tid, **get_help_form(True)})


@app.put("/api/admin/help-problem-types/{tid}")
async def admin_update_help_type(tid: int, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    with DB_LOCK:
        row = DB.execute("SELECT * FROM help_problem_types WHERE id=?", (tid,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "问题类型不存在"})
        name = str(body.get("name", row["name"]) or "").strip()[:80]
        if not name:
            return JSONResponse(status_code=400, content={"ok": False, "error": "问题类型名称不能为空"})
        enabled = 1 if bool(body.get("enabled", bool(row["enabled"]))) else 0
        if row["enabled"] and not enabled:
            remain = DB.execute(
                "SELECT COUNT(*) AS n FROM help_problem_types WHERE enabled=1 AND id<>?", (tid,)
            ).fetchone()["n"]
            if remain < 1:
                return JSONResponse(status_code=400, content={"ok": False, "error": "至少保留一个启用的问题类型"})
        requires_desc = 1 if bool(body.get("requires_desc", bool(row["requires_desc"]))) else 0
        try:
            sort_order = int(body.get("sort_order", row["sort_order"]))
        except Exception:
            sort_order = int(row["sort_order"])
        DB.execute(
            "UPDATE help_problem_types SET name=?,enabled=?,requires_desc=?,sort_order=? WHERE id=?",
            (name, enabled, requires_desc, sort_order, tid),
        )
        DB.commit()
    audit("help_type_update", operator=str(CFG.get("admin_user") or "admin"), id=tid, name=name, enabled=enabled)
    return JSONResponse({"ok": True, **get_help_form(True)})


@app.delete("/api/admin/help-problem-types/{tid}")
async def admin_delete_help_type(tid: int, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM help_problem_types WHERE id=?", (tid,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "问题类型不存在"})
        if row["enabled"]:
            remain = DB.execute("SELECT COUNT(*) AS n FROM help_problem_types WHERE enabled=1 AND id<>?", (tid,)).fetchone()["n"]
            if remain < 1:
                return JSONResponse(status_code=400, content={"ok": False, "error": "至少保留一个启用的问题类型"})
        DB.execute("DELETE FROM help_problem_types WHERE id=?", (tid,))
        DB.commit()
    audit("help_type_delete", operator=str(CFG.get("admin_user") or "admin"), id=tid, name=row["name"])
    return JSONResponse({"ok": True, **get_help_form(True)})


@app.post("/api/admin/clients/{client_id}/{action}")
async def admin_client_action(client_id: str, action: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM mcp_clients WHERE client_id=?", (client_id,)).fetchone()
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "电脑认证记录不存在"})
    t = now()
    actor = str(CFG.get("admin_user") or "admin")
    if action == "authorize" and (row["status"] == "blacklisted" or is_blacklisted(row["machine_id"] or "", client_id)):
        return JSONResponse(status_code=400, content={"ok": False, "error": "该电脑在黑名单中，请先点「解除拉黑」再重新授权"})
    if action == "authorize":
        with DB_LOCK:
            DB.execute("UPDATE mcp_clients SET status='authorized', authorized_at=? WHERE client_id=?", (t, client_id))
            DB.commit()
        audit("device_authorized", operator=actor, client_id=client_id, hostname=row["hostname"], ip=row["ip"])
        return JSONResponse({"ok": True, "client_id": client_id, "status": "authorized"})
    if action == "reject":
        with DB_LOCK:
            DB.execute("UPDATE mcp_clients SET status='rejected' WHERE client_id=?", (client_id,))
            DB.commit()
        audit("device_rejected", operator=actor, client_id=client_id, hostname=row["hostname"])
        return JSONResponse({"ok": True, "client_id": client_id, "status": "rejected"})
    if action == "revoke":
        with DB_LOCK:
            DB.execute("UPDATE mcp_clients SET status='revoked' WHERE client_id=?", (client_id,))
            DB.commit()
        audit("device_revoked", operator=actor, client_id=client_id, hostname=row["hostname"], machine_id=row["machine_id"] or "")
        return JSONResponse({"ok": True, "client_id": client_id, "status": "revoked"})
    if action == "blacklist":
        try:
            body = await request.json()
        except Exception:
            body = {}
        body = body if isinstance(body, dict) else {}
        reason = str(body.get("reason") or "管理员手动拉黑").strip()[:200]
        with DB_LOCK:
            DB.execute(
                "UPDATE mcp_clients SET status='blacklisted', blacklisted_at=?, blacklist_reason=? WHERE client_id=?",
                (t, reason, client_id),
            )
            DB.commit()
        add_blacklist("client", client_id, reason, actor)
        if row["machine_id"]:
            add_blacklist("machine", row["machine_id"], reason, actor)
        audit("device_blacklisted", operator=actor, client_id=client_id, hostname=row["hostname"], machine_id=row["machine_id"] or "", reason=reason)
        return JSONResponse({"ok": True, "client_id": client_id, "status": "blacklisted", "message": "已拉黑：该电脑及当前凭证立即失效，重新运行接入脚本也会被拒绝"})
    if action == "unblacklist":
        with DB_LOCK:
            DB.execute("UPDATE mcp_clients SET status='revoked', blacklisted_at=NULL, blacklist_reason='' WHERE client_id=?", (client_id,))
            DB.commit()
        remove_blacklist("client", client_id)
        if row["machine_id"]:
            remove_blacklist("machine", row["machine_id"])
        audit("device_unblacklisted", operator=actor, client_id=client_id, hostname=row["hostname"], machine_id=row["machine_id"] or "")
        return JSONResponse({"ok": True, "client_id": client_id, "status": "revoked", "message": "已解除黑名单，当前仍为吊销状态；如确认可信可点「重新授权」"})
    return JSONResponse(status_code=400, content={"ok": False, "error": "不支持的操作：%s" % action})


@app.delete("/api/admin/clients/{client_id}")
async def admin_client_delete(client_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT hostname FROM mcp_clients WHERE client_id=?", (client_id,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "电脑认证记录不存在"})
        DB.execute("DELETE FROM mcp_clients WHERE client_id=?", (client_id,))
        DB.commit()
    audit("device_deleted", operator=str(CFG.get("admin_user") or "admin"), client_id=client_id, hostname=row["hostname"])
    return JSONResponse({"ok": True, "client_id": client_id})


# ---------------- 员工电脑自动注册审核 ----------------
@app.post("/api/admin/enrollments/{reg_id}/approve")
async def admin_enrollment_approve(reg_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    with DB_LOCK:
        row = DB.execute("SELECT * FROM agent_enrollments WHERE reg_id=?", (reg_id,)).fetchone()
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "电脑注册申请不存在"})
    if row["status"] != "pending":
        return JSONResponse(status_code=400, content={"ok": False, "error": "该申请已处理，当前状态：%s" % row["status"]})
    name = str(body.get("name") or row["hostname"] or row["node_id"]).strip()[:120]
    employee = str(body.get("employee_name") or row["username"] or "").strip()[:80]
    department = str(body.get("department") or "").strip()[:80]
    actor = str(CFG.get("admin_user") or "admin")
    t = now()
    with DB_LOCK:
        if DB.execute("SELECT 1 FROM nodes WHERE node_id=?", (row["node_id"],)).fetchone():
            return JSONResponse(status_code=409, content={"ok": False, "error": "节点 ID 已存在：%s" % row["node_id"]})
        DB.execute(
            "INSERT INTO nodes(node_id,name,employee_name,department,token_hash,created_at,online) VALUES (?,?,?,?,?,?,0)",
            (row["node_id"], name, employee, department, row["secret_hash"], t),
        )
        DB.execute(
            "UPDATE agent_enrollments SET status='approved', decided_at=? WHERE reg_id=?",
            (t, reg_id),
        )
        DB.commit()
    audit("enrollment_approved", operator=actor, reg_id=reg_id, node_id=row["node_id"], hostname=row["hostname"], username=row["username"], name=name, employee=employee, department=department)
    return JSONResponse({"ok": True, "reg_id": reg_id, "node_id": row["node_id"], "status": "approved", "message": "已审核通过，员工电脑将自动连接上线"})


@app.post("/api/admin/enrollments/{reg_id}/reject")
async def admin_enrollment_reject(reg_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM agent_enrollments WHERE reg_id=?", (reg_id,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "电脑注册申请不存在"})
        DB.execute("UPDATE agent_enrollments SET status='rejected', decided_at=? WHERE reg_id=?", (now(), reg_id))
        DB.commit()
    audit("enrollment_rejected", operator=str(CFG.get("admin_user") or "admin"), reg_id=reg_id, node_id=row["node_id"], hostname=row["hostname"], username=row["username"])
    return JSONResponse({"ok": True, "reg_id": reg_id, "status": "rejected"})


@app.delete("/api/admin/enrollments/{reg_id}")
async def admin_enrollment_delete(reg_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM agent_enrollments WHERE reg_id=?", (reg_id,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "电脑注册申请不存在"})
        DB.execute("DELETE FROM agent_enrollments WHERE reg_id=?", (reg_id,))
        DB.commit()
    audit("enrollment_deleted", operator=str(CFG.get("admin_user") or "admin"), reg_id=reg_id, node_id=row["node_id"], hostname=row["hostname"])
    return JSONResponse({"ok": True, "reg_id": reg_id})


# ---------------- 员工主动申请协助处理 ----------------
@app.post("/api/admin/help-requests/{req_id}/handled")
async def admin_help_handled(req_id: int, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    actor = str(CFG.get("admin_user") or "admin")
    with DB_LOCK:
        row = DB.execute("SELECT * FROM help_requests WHERE id=?", (req_id,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "协助申请记录不存在"})
        DB.execute(
            "UPDATE help_requests SET status='handled', handled_at=?, handled_by=? WHERE id=?",
            (now(), actor, req_id),
        )
        remain = DB.execute(
            "SELECT COUNT(*) AS n FROM help_requests WHERE node_id=? AND status='pending'", (row["node_id"],)
        ).fetchone()["n"]
        if remain == 0:
            DB.execute(
                "UPDATE nodes SET help_requested=0, help_requested_at=NULL, help_problem_type=NULL, help_note=NULL WHERE node_id=?",
                (row["node_id"],),
            )
        DB.commit()
    audit("help_handled", operator=actor, node_id=row["node_id"], request_id=req_id)
    return JSONResponse({"ok": True, "id": req_id, "status": "handled"})


# ---------------- 协助会话管理 ----------------
@app.post("/api/admin/sessions/{session_id}/close")
async def admin_session_close(session_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    row = get_session(session_id)
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "协助会话不存在"})
    if row["status"] in ("pending", "accepted"):
        with DB_LOCK:
            DB.execute("UPDATE sessions SET status='closed', closed_at=? WHERE id=?", (now(), session_id))
            DB.commit()
        with RD_LOCK:
            RD_FRAMES.pop(session_id, None)
        try:
            await send_node(row["node_id"], {"type": "session_closed", "session_id": session_id, "reason": "%s管理员已结束协助" % brand_dept()})
        except Exception:
            pass
        audit("session_close", operator=str(CFG.get("admin_user") or "admin"), node_id=row["node_id"], session_id=session_id)
    return JSONResponse({"ok": True, "session_id": session_id, "status": "closed"})


# ---------------- 远程桌面（管理端人工协助，仅限已接通的协助会话） ----------------
@app.post("/api/admin/sessions/{session_id}/rd/start")
async def admin_rd_start(session_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    row = get_session(session_id)
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "协助会话不存在"})
    if row["status"] != "accepted" or (row.get("expires_at") or 0) < now():
        return JSONResponse(status_code=400, content={"ok": False, "error": "仅已接通且未过期的协助会话可开启远程桌面（员工需要先允许协助）"})
    if row["node_id"] not in CONNECTIONS:
        return JSONResponse(status_code=400, content={"ok": False, "error": "员工电脑当前离线，无法开启远程桌面"})
    with RD_LOCK:
        RD_FRAMES.pop(session_id, None)
    ok = await send_node(row["node_id"], {"type": "rd_start", "session_id": session_id, "fps": 4, "max_width": 1280, "quality": 45})
    if not ok:
        return JSONResponse(status_code=502, content={"ok": False, "error": "指令下发失败，请确认员工端在线"})
    with RD_LOCK:
        RD_LAST_START[session_id] = now()
    audit("rd_start", operator=str(CFG.get("admin_user") or "admin"), node_id=row["node_id"], session_id=session_id)
    return JSONResponse({"ok": True, "session_id": session_id, "message": "已通知员工端共享桌面"})


@app.post("/api/admin/sessions/{session_id}/rd/stop")
async def admin_rd_stop(session_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    row = get_session(session_id)
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "协助会话不存在"})
    with RD_LOCK:
        RD_FRAMES.pop(session_id, None)
        RD_LAST_START.pop(session_id, None)
    if row["node_id"] in CONNECTIONS:
        try:
            await send_node(row["node_id"], {"type": "rd_stop", "session_id": session_id})
        except Exception:
            pass
    audit("rd_stop", operator=str(CFG.get("admin_user") or "admin"), node_id=row["node_id"], session_id=session_id)
    return JSONResponse({"ok": True, "session_id": session_id})


@app.get("/api/admin/sessions/{session_id}/rd/frame")
async def admin_rd_frame(session_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    row = get_session(session_id)
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "协助会话不存在"})
    with RD_LOCK:
        fr = dict(RD_FRAMES.get(session_id) or {})
    if not fr:
        return JSONResponse({"ok": True, "frame": None, "session_status": row["status"]})
    fr["stale"] = (now() - float(fr.get("ts") or 0)) > 6
    fr["session_status"] = row["status"]
    return JSONResponse({"ok": True, "frame": fr})


@app.post("/api/admin/sessions/{session_id}/rd/input")
async def admin_rd_input(session_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    row = get_session(session_id)
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "协助会话不存在"})
    if row["status"] != "accepted" or (row.get("expires_at") or 0) < now():
        return JSONResponse(status_code=400, content={"ok": False, "error": "协助会话已结束，不能继续操作员工电脑"})
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    kind = str(body.get("kind") or "")
    out: Dict[str, Any] = {"type": "rd_input", "session_id": session_id, "kind": kind}
    if kind == "mouse":
        action = str(body.get("action") or "")
        if action not in ("move", "left_down", "left_up", "right_down", "right_up", "wheel"):
            return JSONResponse(status_code=400, content={"ok": False, "error": "不支持的鼠标动作"})
        try:
            x = max(0.0, min(1.0, float(body.get("x", 0))))
            y = max(0.0, min(1.0, float(body.get("y", 0))))
        except Exception:
            return JSONResponse(status_code=400, content={"ok": False, "error": "坐标格式错误"})
        out.update({"action": action, "x": x, "y": y})
        if action == "wheel":
            try:
                out["delta"] = max(-10, min(10, int(body.get("delta", 0))))
            except Exception:
                out["delta"] = 0
    elif kind == "key":
        action = str(body.get("action") or "")
        if action not in ("down", "up"):
            return JSONResponse(status_code=400, content={"ok": False, "error": "不支持的按键动作"})
        try:
            vk = int(body.get("vk", 0))
        except Exception:
            return JSONResponse(status_code=400, content={"ok": False, "error": "按键码格式错误"})
        if vk < 1 or vk > 255:
            return JSONResponse(status_code=400, content={"ok": False, "error": "按键码超出范围"})
        out.update({"action": action, "vk": vk})
    else:
        return JSONResponse(status_code=400, content={"ok": False, "error": "不支持的远程输入类型"})
    ok = await send_node(row["node_id"], out)
    return JSONResponse({"ok": True, "sent": bool(ok)})


# ---------------- 处理结果回传员工端 ----------------
@app.post("/api/admin/sessions/{session_id}/result")
async def admin_session_result(session_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    row = get_session(session_id)
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "协助会话不存在"})
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    problem = str(body.get("problem") or "").strip()[:500]
    cause = str(body.get("cause") or "").strip()[:500]
    solution = str(body.get("solution") or "").strip()[:1000]
    if not problem or not cause or not solution:
        return JSONResponse(status_code=400, content={"ok": False, "error": "问题是什么、怎么出现的、怎么解决的 三项都需要填写"})
    actor = str(CFG.get("admin_user") or "admin")
    t = now()
    with DB_LOCK:
        DB.execute(
            "UPDATE sessions SET result_problem=?,result_cause=?,result_solution=?,result_at=?,result_by=? WHERE id=?",
            (problem, cause, solution, t, actor, session_id),
        )
        DB.commit()
    sent = False
    if row["node_id"] in CONNECTIONS:
        try:
            sent = await send_node(row["node_id"], {
                "type": "case_result",
                "session_id": session_id,
                "problem": problem,
                "cause": cause,
                "solution": solution,
                "sender": brand_dept(),
            })
        except Exception:
            sent = False
    audit("case_result", operator=actor, node_id=row["node_id"], session_id=session_id, problem=problem, cause=cause, solution=solution, sent=sent)
    return JSONResponse({"ok": True, "session_id": session_id, "sent": sent, "result_at": t})


@app.post("/api/admin/nodes")
async def admin_node_create(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    node_id = str(body.get("node_id") or "").strip()
    name = str(body.get("name") or "").strip()[:120]
    employee = str(body.get("employee_name") or "").strip()[:80]
    department = str(body.get("department") or "").strip()[:80]
    if not re.match(r"^[A-Za-z0-9][A-Za-z0-9_-]{1,39}$", node_id):
        return JSONResponse(status_code=400, content={"ok": False, "error": "节点 ID 需为 2-40 位字母、数字、下划线或短横线（如 DS-PC-001）"})
    if not name:
        return JSONResponse(status_code=400, content={"ok": False, "error": "电脑名称不能为空"})
    with DB_LOCK:
        if DB.execute("SELECT 1 FROM nodes WHERE node_id=?", (node_id,)).fetchone():
            return JSONResponse(status_code=409, content={"ok": False, "error": "节点 ID 已存在"})
    token = "dks_" + secrets.token_urlsafe(30)
    t = now()
    with DB_LOCK:
        DB.execute(
            "INSERT INTO nodes(node_id,name,employee_name,department,token_hash,created_at,online) VALUES (?,?,?,?,?,?,0)",
            (node_id, name, employee, department, hash_token(token), t),
        )
        DB.commit()
    audit("node_create", node_id=node_id, operator=str(CFG.get("admin_user") or "admin"), name=name, employee=employee, department=department)
    base = public_base_url()
    ws_url = base.replace("https://", "wss://").replace("http://", "ws://") + "/agent/ws"
    return JSONResponse({
        "ok": True,
        "node_id": node_id,
        "access_token": token,
        "ws_url": ws_url,
        "message": "节点已创建；接入码只显示这一次，请立即录入员工端",
    })


@app.post("/api/admin/nodes/{node_id}/direct-managed")
async def admin_node_direct_managed(node_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    try:
        body = await request.json()
    except Exception:
        body = {}
    body = body if isinstance(body, dict) else {}
    if "direct_managed" in body:
        enabled = bool(body.get("direct_managed"))
    elif "enabled" in body:
        enabled = bool(body.get("enabled"))
    else:
        return JSONResponse(status_code=400, content={"ok": False, "error": "缺少 direct_managed 参数"})
    with DB_LOCK:
        row = DB.execute("SELECT * FROM nodes WHERE node_id=?", (node_id,)).fetchone()
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "节点不存在"})
    with DB_LOCK:
        DB.execute("UPDATE nodes SET direct_managed=? WHERE node_id=?", (1 if enabled else 0, node_id))
        DB.commit()
    actor = str(CFG.get("admin_user") or "admin")
    audit("node_direct_managed", node_id=node_id, operator=actor, enabled=enabled, source="admin")
    ws = CONNECTIONS.get(node_id)
    if ws is not None:
        try:
            await send_node(node_id, {"type": "direct_managed_update", "enabled": enabled})
        except Exception:
            pass
    return JSONResponse({
        "ok": True,
        "node_id": node_id,
        "direct_managed": enabled,
        "message": (("已设为%s直管电脑（免确认）" % brand_dept()) if enabled else ("已取消%s直管（恢复员工确认）" % brand_dept())),
    })


@app.post("/api/admin/nodes/{node_id}/reset-token")
async def admin_node_reset_token(node_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM nodes WHERE node_id=?", (node_id,)).fetchone()
    if not row:
        return JSONResponse(status_code=404, content={"ok": False, "error": "节点不存在"})
    token = "dks_" + secrets.token_urlsafe(30)
    with DB_LOCK:
        DB.execute("UPDATE nodes SET token_hash=? WHERE node_id=?", (hash_token(token), node_id))
        DB.commit()
    ws = CONNECTIONS.get(node_id)
    if ws is not None:
        try:
            await ws.close(code=1008)
        except Exception:
            pass
    audit("node_token_reset", node_id=node_id, operator=str(CFG.get("admin_user") or "admin"))
    return JSONResponse({
        "ok": True,
        "node_id": node_id,
        "access_token": token,
        "message": "接入码已重置，旧接入码已失效；请把新接入码重新录入员工端",
    })


@app.delete("/api/admin/nodes/{node_id}")
async def admin_node_delete(node_id: str, request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    with DB_LOCK:
        row = DB.execute("SELECT * FROM nodes WHERE node_id=?", (node_id,)).fetchone()
        if not row:
            return JSONResponse(status_code=404, content={"ok": False, "error": "节点不存在"})
    ws = CONNECTIONS.get(node_id)
    if ws is not None:
        try:
            await ws.close(code=1008)
        except Exception:
            pass
    with DB_LOCK:
        t = now()
        active_sids = [r["id"] for r in DB.execute(
            "SELECT id FROM sessions WHERE node_id=? AND status IN ('pending','accepted')", (node_id,)
        ).fetchall()]
        # 删除节点时同步结束未完成的会话与待处理申请，避免后台残留“幽灵申请”
        DB.execute(
            "UPDATE sessions SET status='closed',closed_at=? WHERE node_id=? AND status IN ('pending','accepted')",
            (t, node_id),
        )
        DB.execute(
            "UPDATE help_requests SET status='expired',handled_at=? WHERE node_id=? AND status='pending'",
            (t, node_id),
        )
        DB.execute("DELETE FROM nodes WHERE node_id=?", (node_id,))
        DB.commit()
    if active_sids:
        with RD_LOCK:
            for sid in active_sids:
                RD_FRAMES.pop(sid, None)
    audit("node_delete", node_id=node_id, operator=str(CFG.get("admin_user") or "admin"), name=row["name"])
    return JSONResponse({"ok": True, "node_id": node_id})


@app.get("/api/admin/audits")
async def admin_audits(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    q = str(request.query_params.get("q") or "").strip()
    event = str(request.query_params.get("event") or "").strip()
    try:
        limit = max(1, min(300, int(request.query_params.get("limit") or 100)))
    except Exception:
        limit = 100
    sql = "SELECT ts,event,node_id,session_id,action_id,operator,detail FROM audit_log WHERE 1=1"
    params: List[Any] = []
    if event:
        sql += " AND event=?"
        params.append(event)
    if q:
        like = "%" + q + "%"
        sql += " AND (event LIKE ? OR operator LIKE ? OR node_id LIKE ? OR session_id LIKE ? OR action_id LIKE ? OR detail LIKE ?)"
        params.extend([like, like, like, like, like, like])
    sql += " ORDER BY id DESC LIMIT ?"
    params.append(limit)
    with DB_LOCK:
        rows = [dict(r) for r in DB.execute(sql, tuple(params)).fetchall()]
    for a in rows:
        try:
            d = json.loads(a.get("detail") or "{}")
        except Exception:
            d = {}
        if isinstance(d, dict):
            d.pop("operator", None)
            d.pop("node_id", None)
            d.pop("session_id", None)
            d.pop("action_id", None)
            a["detail"] = json.dumps(d, ensure_ascii=False)
    return JSONResponse({"ok": True, "audits": rows})


@app.post("/api/admin/rotate-mcp-token")
async def admin_rotate_mcp_token(request: Request) -> Response:
    guard = admin_guard(request)
    if guard is not None:
        return guard
    new_token = "deskops_" + secrets.token_hex(24)
    CFG["mcp_token"] = new_token
    save_cfg()
    audit("mcp_token_rotate", operator=str(CFG.get("admin_user") or "admin"))
    return JSONResponse({
        "ok": True,
        "mcp_token": new_token,
        "message": "MCP 主 Token 已轮换，旧主 Token 立即失效；已授权的电脑设备凭证不受影响",
    })


@app.get("/download/Register-DeskOpsMcp.ps1")
@app.get("/download/Register-HkOpsMcp.ps1")
@app.get("/download/Register-Mcp.ps1")
async def download_register_script() -> Response:
    txt = render_register_script()
    if not txt:
        return JSONResponse(status_code=404, content={"ok": False, "error": "注册脚本不存在"})
    return Response(content=txt.encode("utf-8"), media_type="text/plain; charset=utf-8",
                    headers={"Content-Disposition": 'inline; filename="Register-DeskOpsMcp.ps1"'})


@app.get("/metrics")
async def metrics() -> Response:
    expire_pending_sessions()
    expire_help_requests()
    with DB_LOCK:
        nodes_total = DB.execute("SELECT COUNT(*) AS n FROM nodes").fetchone()["n"]
        clients_pending = DB.execute("SELECT COUNT(*) AS n FROM mcp_clients WHERE status='pending'").fetchone()["n"]
        clients_authorized = DB.execute("SELECT COUNT(*) AS n FROM mcp_clients WHERE status='authorized'").fetchone()["n"]
        sessions_active = DB.execute("SELECT COUNT(*) AS n FROM sessions WHERE status IN ('pending','accepted')").fetchone()["n"]
        help_pending = DB.execute("SELECT COUNT(*) AS n FROM help_requests WHERE status='pending'").fetchone()["n"]
        enrollments_pending = DB.execute("SELECT COUNT(*) AS n FROM agent_enrollments WHERE status='pending'").fetchone()["n"]
    lines = [
        "# HELP hkops_up 桌面运维控制面进程存活标记（1=存活）",
        "# TYPE hkops_up gauge",
        "hkops_up 1",
        "# HELP hkops_nodes_online 当前在线的桌面运维节点数",
        "# TYPE hkops_nodes_online gauge",
        "hkops_nodes_online %d" % len(CONNECTIONS),
        "# HELP hkops_nodes_registered 已注册的桌面运维节点总数",
        "# TYPE hkops_nodes_registered gauge",
        "hkops_nodes_registered %d" % int(nodes_total),
        "# HELP hkops_mcp_clients_authorized 已授权连接 MCP 的电脑数",
        "# TYPE hkops_mcp_clients_authorized gauge",
        "hkops_mcp_clients_authorized %d" % int(clients_authorized),
        "# HELP hkops_mcp_clients_pending 等待管理员授权的电脑数",
        "# TYPE hkops_mcp_clients_pending gauge",
        "hkops_mcp_clients_pending %d" % int(clients_pending),
        "# HELP hkops_sessions_active 当前进行中的协助会话数",
        "# TYPE hkops_sessions_active gauge",
        "hkops_sessions_active %d" % int(sessions_active),
        "# HELP hkops_help_requests_pending 员工主动申请协助且尚未处理的请求数",
        "# TYPE hkops_help_requests_pending gauge",
        "hkops_help_requests_pending %d" % int(help_pending),
        "# HELP hkops_enrollments_pending 等待信息部审核的员工电脑注册申请数",
        "# TYPE hkops_enrollments_pending gauge",
        "hkops_enrollments_pending %d" % int(enrollments_pending),
    ]
    return Response(content="\n".join(lines) + "\n", media_type="text/plain; version=0.0.4; charset=utf-8")


@app.get("/health")
async def health() -> Dict[str, Any]:
    expire_pending_sessions()
    with DB_LOCK:
        node_n = DB.execute("SELECT COUNT(*) AS n FROM nodes").fetchone()["n"]
        sess_rows = [dict(r) for r in DB.execute("SELECT id,node_id,status,expires_at FROM sessions WHERE status IN ('pending','accepted')").fetchall()]
    return {
        "ok": True,
        "service": "deskops-control-plane",
        "version": VERSION,
        "brand": get_brand().get("brand_name") or "",
        "time": int(now()),
        "nodes_registered": node_n,
        "nodes_online": len(CONNECTIONS),
        "online_node_ids": sorted(list(CONNECTIONS.keys())),
        "active_sessions": sess_rows,
    }


@app.get("/", response_class=HTMLResponse)
@app.get("/admin", response_class=HTMLResponse)
async def index() -> str:
    p = BASE / "admin.html"
    if p.exists():
        try:
            return p.read_text(encoding="utf-8")
        except Exception:
            pass
    return (
        "<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'>"
        "<title>桌面运维管理后台</title></head><body>"
        "<h2>桌面运维 · 管理后台</h2>"
        "<p>管理页面文件 admin.html 未找到；健康检查：<a href='/health'>/health</a></p>"
        "</body></html>"
    )


def main() -> None:
    uvicorn.run(
        app,
        host=str(CFG.get("host", "0.0.0.0")),
        port=int(CFG.get("port", 8095)),
        log_level="info",
        access_log=False,
    )


if __name__ == "__main__":
    main()