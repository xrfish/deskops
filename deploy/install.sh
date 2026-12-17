#!/usr/bin/env bash
# ============================================================================
# DeskOps (云枢桌面运维) | Copyright (c) 2026 xrfish | MIT License
# Linux 一键部署 / 升级脚本
# 用法（在解压后的部署包根目录执行，需 root）：
#   sudo bash deploy/install.sh --server-url http://YOUR_SERVER_IP:8095
# 可选参数：
#   --server-url http://ip:8095    对外访问地址（写入配置并注入生成的客户端）
#   --port 8095                    监听端口（默认 8095）
#   --dir /opt/deskops-agent       安装目录（默认 /opt/deskops-agent）
#   --service deskops-agent        systemd 服务名（默认 deskops-agent）
#   --admin-password 'xxx'         管理员密码（不传则保留旧值，全新安装自动生成）
#   --mcp-token 'xxx'              主 MCP Token（不传则保留旧值，全新安装自动生成）
#   --dns-servers '8.8.8.8'        DNS 服务器，逗号分隔（可留空）
#   --test-domains 'oa.example.cn' 网络诊断测试域名，逗号分隔（可留空）
#   --migrate-from /opt/old-deskops     从旧版目录复制现有数据库与配置（仅首次）
# ============================================================================
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP_DIR="/opt/deskops-agent"
PORT="8095"
SERVER_URL=""
ADMIN_PASS=""
MCP_TOKEN=""
DNS_SERVERS=""
TEST_DOMAINS=""
SERVICE="deskops-agent"
MIGRATE_FROM=""

while [ $# -gt 0 ]; do
  case "$1" in
    --server-url) SERVER_URL="${2:-}"; shift 2 ;;
    --port) PORT="${2:-}"; shift 2 ;;
    --dir) APP_DIR="${2:-}"; shift 2 ;;
    --service) SERVICE="${2:-}"; shift 2 ;;
    --admin-password) ADMIN_PASS="${2:-}"; shift 2 ;;
    --mcp-token) MCP_TOKEN="${2:-}"; shift 2 ;;
    --dns-servers) DNS_SERVERS="${2:-}"; shift 2 ;;
    --test-domains) TEST_DOMAINS="${2:-}"; shift 2 ;;
    --migrate-from) MIGRATE_FROM="${2:-}"; shift 2 ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    *) echo "[错误] 未知参数：$1"; exit 1 ;;
  esac
done

if [ "$(id -u)" -ne 0 ]; then
  echo "[错误] 请使用 root 运行：sudo bash deploy/install.sh ..."
  exit 1
fi
if [ ! -f "$ROOT/server/app.py" ] || [ ! -f "$ROOT/server/admin.html" ]; then
  echo "[错误] 未找到 server/app.py，请在部署包根目录执行本脚本"
  exit 1
fi
command -v python3 >/dev/null 2>&1 || { echo "[错误] 未安装 python3"; exit 1; }

FRESH=0
if [ ! -f "$APP_DIR/config.json" ]; then
  FRESH=1
  mkdir -p "$APP_DIR"
  if [ -n "$MIGRATE_FROM" ] && [ -d "$MIGRATE_FROM" ]; then
    echo "[1/6] 从旧版目录迁移数据：$MIGRATE_FROM"
    mkdir -p "$APP_DIR/data"
    [ -f "$MIGRATE_FROM/data/opsagent.db" ] && cp -a "$MIGRATE_FROM/data/opsagent.db" "$APP_DIR/data/opsagent.db"
    [ -f "$MIGRATE_FROM/data/opsagent.db-wal" ] && cp -a "$MIGRATE_FROM/data/opsagent.db-wal" "$APP_DIR/data/" || true
    [ -f "$MIGRATE_FROM/data/opsagent.db-shm" ] && cp -a "$MIGRATE_FROM/data/opsagent.db-shm" "$APP_DIR/data/" || true
    [ -f "$MIGRATE_FROM/config.json" ] && cp -a "$MIGRATE_FROM/config.json" "$APP_DIR/config.json"
  fi
fi
mkdir -p "$APP_DIR/data" "$APP_DIR/logs" "$APP_DIR/templates" "$APP_DIR/brand" "$APP_DIR/builds"

echo "[2/6] 安装服务端文件到 $APP_DIR"
install -m 0644 "$ROOT/server/app.py" "$APP_DIR/app.py"
install -m 0644 "$ROOT/server/admin.html" "$APP_DIR/admin.html"
install -m 0644 "$ROOT/server/requirements.txt" "$APP_DIR/requirements.txt"
[ -f "$ROOT/server/manage.py" ] && install -m 0644 "$ROOT/server/manage.py" "$APP_DIR/manage.py"
[ -f "$ROOT/server/Register-DeskOpsMcp.ps1" ] && install -m 0644 "$ROOT/server/Register-DeskOpsMcp.ps1" "$APP_DIR/Register-DeskOpsMcp.ps1"
[ -f "$ROOT/brand/icon.png" ] && install -m 0644 "$ROOT/brand/icon.png" "$APP_DIR/brand/icon.png"
for f in DeskOpsAgent.exe DeskOpsAdmin.exe; do
  if [ -f "$ROOT/server/templates/$f" ]; then
    install -m 0644 "$ROOT/server/templates/$f" "$APP_DIR/templates/$f"
  elif [ -f "$ROOT/server/templates/$f.b64" ]; then
    # 开源仓库以 base64 文本保存中性模板 exe，部署时自动还原，避免二进制无法审计
    python3 -c "import base64,sys; open(sys.argv[1],'wb').write(base64.b64decode(open(sys.argv[2],'rb').read()))" "$APP_DIR/templates/$f" "$ROOT/server/templates/$f.b64"
    chmod 644 "$APP_DIR/templates/$f" 2>/dev/null || true
  fi
done

echo "[3/6] 准备 Python 运行环境"
if [ ! -x "$APP_DIR/.venv/bin/python" ]; then
  python3 -m venv "$APP_DIR/.venv"
fi
"$APP_DIR/.venv/bin/pip" install -q --upgrade pip >/dev/null 2>&1 || true
"$APP_DIR/.venv/bin/pip" install -q -r "$APP_DIR/requirements.txt"

echo "[4/6] 写入 / 合并配置"
export DSK_CFG="$APP_DIR/config.json" DSK_PORT="$PORT" DSK_SERVER_URL="$SERVER_URL" DSK_ADMIN_PASS="$ADMIN_PASS" DSK_MCP_TOKEN="$MCP_TOKEN" DSK_DNS="$DNS_SERVERS" DSK_DOMAINS="$TEST_DOMAINS"
python3 - <<'PY'
import json, os, secrets, socket
from pathlib import Path

p = Path(os.environ["DSK_CFG"])
try:
    cfg = json.loads(p.read_text(encoding="utf-8")) if p.exists() else {}
except Exception:
    cfg = {}
port = int(os.environ.get("DSK_PORT") or cfg.get("port") or 8095)
cfg["host"] = cfg.get("host") or "0.0.0.0"
cfg["port"] = port
url = os.environ.get("DSK_SERVER_URL", "").strip().rstrip("/")
if not url:
    url = cfg.get("public_base_url") or ""
if not url:
    ip = "127.0.0.1"
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("8.8.8.8", 80))
        ip = s.getsockname()[0]
        s.close()
    except Exception:
        pass
    url = f"http://{ip}:{port}"
cfg["public_base_url"] = url
cfg["admin_user"] = cfg.get("admin_user") or "admin"
cfg["admin_password"] = os.environ.get("DSK_ADMIN_PASS") or cfg.get("admin_password") or ("Ops@" + secrets.token_urlsafe(9))
cfg["mcp_token"] = os.environ.get("DSK_MCP_TOKEN") or cfg.get("mcp_token") or ("deskops_" + secrets.token_urlsafe(24))
if os.environ.get("DSK_DNS", "").strip():
    cfg["dns_servers"] = [x.strip() for x in os.environ["DSK_DNS"].split(",") if x.strip()]
if os.environ.get("DSK_DOMAINS", "").strip():
    cfg["test_domains"] = [x.strip() for x in os.environ["DSK_DOMAINS"].split(",") if x.strip()]
p.write_text(json.dumps(cfg, ensure_ascii=False, indent=2), encoding="utf-8")
try:
    os.chmod(p, 0o600)
except Exception:
    pass
print("  public_base_url =", cfg["public_base_url"])
print("  admin_user      =", cfg["admin_user"])
print("  admin_password  =", cfg["admin_password"])
print("  mcp_token       =", cfg["mcp_token"])
print("  dns_servers     =", cfg.get("dns_servers") or [])
print("  test_domains    =", cfg.get("test_domains") or [])
PY

echo "[5/6] 安装 systemd 服务：$SERVICE"
cat > "/etc/systemd/system/${SERVICE}.service" <<EOF
[Unit]
Description=DeskOps Control Plane (MCP + WebSocket + Admin)
After=network.target

[Service]
Type=simple
User=root
WorkingDirectory=$APP_DIR
Environment=PYTHONUNBUFFERED=1
Environment=DESKOPS_HOME=$APP_DIR
ExecStart=$APP_DIR/.venv/bin/python $APP_DIR/app.py
Restart=always
RestartSec=3
StandardOutput=append:$APP_DIR/logs/deskops-agent.log
StandardError=append:$APP_DIR/logs/deskops-agent.log

[Install]
WantedBy=multi-user.target
EOF
systemctl daemon-reload
systemctl enable "$SERVICE" >/dev/null 2>&1 || true
systemctl restart "$SERVICE"
# 收紧敏感数据与日志权限
chmod 700 "$APP_DIR/data" "$APP_DIR/logs" 2>/dev/null || true
chmod 600 "$APP_DIR/config.json" 2>/dev/null || true
chmod 600 "$APP_DIR/data"/opsagent.db* 2>/dev/null || true
chmod 600 "$APP_DIR/logs/deskops-agent.log" 2>/dev/null || true

echo "[6/6] 等待服务就绪"
PORT="$PORT" python3 - <<'PY'
import os, time, urllib.request
url = f"http://127.0.0.1:{os.environ['PORT']}/health"
for i in range(30):
    try:
        with urllib.request.urlopen(url, timeout=2) as r:
            print("  健康检查:", r.read().decode("utf-8"))
            break
    except Exception:
        time.sleep(1)
else:
    print("  [警告] 30 秒内未通过健康检查，请查看日志：journalctl -u 服务名 -n 100")
    raise SystemExit(1)
PY
echo
echo "部署完成："
echo "  管理后台   ${SERVER_URL%/}/admin （如未传 --server-url，请用配置里的 public_base_url）"
echo "  AI 接入指南 管理后台右上角「下载 AI 接入指南」或访问 /download/AI接入与管理指南.md"
echo "  员工端/管理端生成：登录管理后台 →「品牌与客户端生成」"
echo "  防火墙放行提示：若外部无法访问 ${PORT} 端口，请放行 TCP ${PORT}（如 ufw allow ${PORT}/tcp 或 firewall-cmd --add-port=${PORT}/tcp --permanent）"