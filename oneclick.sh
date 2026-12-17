#!/usr/bin/env bash
# ============================================================================
# DeskOps (云枢桌面运维) · Linux 人工一键安装部署入口
# Copyright (c) 2026 xrfish. Licensed under the MIT License (notice must be retained).
# 用法：sudo bash 一键安装部署.sh [可选参数，透传给 deploy/install.sh]
# 不传任何参数即可：自动探测本机 IP、生成管理员密码与 MCP Token、安装并启动服务。
# ============================================================================
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"
if [ "$(id -u)" -ne 0 ]; then
  echo "[提示] 需要 root 权限，正在通过 sudo 重新执行..."
  exec sudo -E bash "$SCRIPT_DIR/$(basename "$0")" "$@"
fi
if [ ! -f "$SCRIPT_DIR/deploy/install.sh" ]; then
  echo "[错误] 未找到 deploy/install.sh，请确认部署包已完整解压"
  exit 1
fi
exec bash "$SCRIPT_DIR/deploy/install.sh" "$@"