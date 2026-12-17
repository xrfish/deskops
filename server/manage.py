#!/usr/bin/env python3
# DeskOps (云枢桌面运维)
# Copyright (c) 2026 xrfish. All rights reserved.
# Licensed under the MIT License. The copyright notice and this permission notice must be retained.
# -*- coding: utf-8 -*-
"""DeskOps (云枢桌面运维) 管理工具

用法：
  python3 manage.py init-config [--force]          # 生成 config.json（含随机 MCP token）
  python3 manage.py show-config                    # 查看 MCP 地址与 token
  python3 manage.py create-node --id HK-PC-001 --name "康晓宇办公电脑" --employee "康晓宇" --department "信息部"
  python3 manage.py reset-token --id HK-PC-001
  python3 manage.py list-nodes
  python3 manage.py delete-node --id HK-PC-001
"""
from __future__ import annotations

import argparse
import json
import os
import secrets
import sqlite3
import sys
from pathlib import Path

BASE = Path(os.environ.get("DESKOPS_HOME") or os.environ.get("HKOPS_HOME") or "/opt/deskops-agent")
CFG_PATH = Path(os.environ.get("DESKOPS_CONFIG") or os.environ.get("HKOPS_CONFIG") or str(BASE / "config.json"))
DATA_DIR = BASE / "data"
DB_PATH = DATA_DIR / "opsagent.db"


def hash_token(token: str) -> str:
    import hashlib

    return hashlib.sha256(token.encode("utf-8")).hexdigest()


def ensure_db() -> sqlite3.Connection:
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(str(DB_PATH), timeout=15)
    db.row_factory = sqlite3.Row
    db.executescript(
        """
        CREATE TABLE IF NOT EXISTS nodes (
            node_id TEXT PRIMARY KEY, name TEXT NOT NULL, employee_name TEXT NOT NULL DEFAULT '',
            department TEXT NOT NULL DEFAULT '', token_hash TEXT NOT NULL, created_at REAL NOT NULL,
            last_seen REAL, online INTEGER NOT NULL DEFAULT 0, help_requested INTEGER NOT NULL DEFAULT 0,
            help_requested_at REAL, help_note TEXT, last_info TEXT
        );
        """
    )
    return db


def cmd_init_config(args: argparse.Namespace) -> None:
    if CFG_PATH.exists() and not args.force:
        print("config exists:", CFG_PATH)
        return
    BASE.mkdir(parents=True, exist_ok=True)
    cfg = json.loads(CFG_PATH.read_text(encoding="utf-8")) if CFG_PATH.exists() else {}
    cfg.setdefault("host", "0.0.0.0")
    cfg.setdefault("port", 8095)
    if not cfg.get("mcp_token") or args.force:
        cfg["mcp_token"] = "deskops_" + secrets.token_urlsafe(24)
    cfg.setdefault("dns_servers", [])
    cfg.setdefault("session_request_ttl", 300)
    cfg.setdefault("session_ttl", 900)
    cfg.setdefault("action_timeout", 45)
    cfg.setdefault("help_request_ttl", 1800)
    CFG_PATH.write_text(json.dumps(cfg, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    os.chmod(str(CFG_PATH), 0o600)
    print("config written:", CFG_PATH)
    base = cfg.get("public_base_url") or ("http://127.0.0.1:%s" % cfg.get("port", 8095))
    print("public_base_url:", base)
    print("mcp_token generated (see config.json)")


def cmd_show_config(args: argparse.Namespace) -> None:
    if not CFG_PATH.exists():
        raise SystemExit("config 不存在，先执行 init-config")
    cfg = json.loads(CFG_PATH.read_text(encoding="utf-8"))
    base = cfg.get("public_base_url") or ("http://127.0.0.1:%s" % cfg.get("port", 8095))
    print("public_base_url:", base)
    print("mcp_url: %s/mcp" % base)
    print("ws_url:  %s/agent/ws" % base.replace("https://", "wss://").replace("http://", "ws://"))
    print("dns_servers:", ",".join(cfg.get("dns_servers") or []))


def cmd_create_node(args: argparse.Namespace) -> None:
    db = ensure_db()
    token = "dks_" + secrets.token_urlsafe(30)
    try:
        db.execute(
            "INSERT INTO nodes(node_id,name,employee_name,department,token_hash,created_at) VALUES (?,?,?,?,?,strftime('%s','now'))",
            (args.id, args.name, args.employee or "", args.department or "", hash_token(token)),
        )
        db.commit()
    except sqlite3.IntegrityError:
        raise SystemExit("节点已存在：%s（可用 reset-token 重置接入码）" % args.id)
    print("NODE_ID=%s" % args.id)
    print("TOKEN=%s" % token)
    cfg = json.loads(CFG_PATH.read_text(encoding="utf-8")) if CFG_PATH.exists() else {}
    base = cfg.get("public_base_url") or ("http://127.0.0.1:%s" % cfg.get("port", 8095))
    print("WS_URL=%s/agent/ws" % base.replace("https://", "wss://").replace("http://", "ws://"))
    print("注意：TOKEN 只显示这一次，请立即录入员工端；服务器只保存哈希。")


def cmd_reset_token(args: argparse.Namespace) -> None:
    db = ensure_db()
    token = "dks_" + secrets.token_urlsafe(30)
    cur = db.execute("UPDATE nodes SET token_hash=? WHERE node_id=?", (hash_token(token), args.id))
    db.commit()
    if cur.rowcount == 0:
        raise SystemExit("节点不存在：%s" % args.id)
    print("NODE_ID=%s" % args.id)
    print("NEW_TOKEN=%s" % token)


def cmd_list_nodes(args: argparse.Namespace) -> None:
    db = ensure_db()
    for r in db.execute("SELECT node_id,name,employee_name,department,online,last_seen,help_requested FROM nodes ORDER BY node_id"):
        print("%-16s %-24s %-12s online=%s help=%s" % (r["node_id"], r["name"], r["employee_name"], r["online"], r["help_requested"]))


def cmd_delete_node(args: argparse.Namespace) -> None:
    db = ensure_db()
    cur = db.execute("DELETE FROM nodes WHERE node_id=?", (args.id,))
    db.commit()
    print("deleted" if cur.rowcount else "not found")


def main() -> None:
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("init-config"); p.add_argument("--force", action="store_true"); p.set_defaults(func=cmd_init_config)
    p = sub.add_parser("show-config"); p.set_defaults(func=cmd_show_config)
    p = sub.add_parser("create-node")
    p.add_argument("--id", required=True); p.add_argument("--name", required=True)
    p.add_argument("--employee", default=""); p.add_argument("--department", default="")
    p.set_defaults(func=cmd_create_node)
    p = sub.add_parser("reset-token"); p.add_argument("--id", required=True); p.set_defaults(func=cmd_reset_token)
    p = sub.add_parser("list-nodes"); p.set_defaults(func=cmd_list_nodes)
    p = sub.add_parser("delete-node"); p.add_argument("--id", required=True); p.set_defaults(func=cmd_delete_node)
    args = ap.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()