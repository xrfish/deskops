# DeskOps (云枢桌面运维) | Copyright (c) 2026 xrfish | MIT License (copyright notice must be retained)
# -*- coding: utf-8 -*-
"""v0.7.0 服务端接口冒烟测试（本地临时服务 http://127.0.0.1:18095）"""
import json, struct, sys, urllib.request, urllib.error, http.cookiejar
from urllib.parse import quote

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:18095"
ADMIN_USER = sys.argv[2] if len(sys.argv) > 2 else "admin"
ADMIN_PASS = sys.argv[3] if len(sys.argv) > 3 else "Test@12345"

cj = http.cookiejar.CookieJar()
opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(cj))


def call(method, path, body=None, headers=None, raw=False):
    url = path if path.startswith("http") else BASE + quote(path, safe="/?=&%")
    data = None
    hdrs = dict(headers or {})
    if body is not None:
        data = json.dumps(body, ensure_ascii=False).encode("utf-8")
        hdrs["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, method=method, headers=hdrs)
    try:
        with opener.open(req, timeout=15) as r:
            content = r.read()
            if raw:
                return r.status, content, dict(r.headers)
            return r.status, json.loads(content.decode("utf-8")), dict(r.headers)
    except urllib.error.HTTPError as e:
        content = e.read()
        try:
            js = json.loads(content.decode("utf-8"))
        except Exception:
            js = {"raw": content[:200].decode("utf-8", "replace")}
        return e.code, js, dict(e.headers)


def ok(cond, msg):
    if not cond:
        print("FAIL:", msg)
        raise SystemExit(1)
    print("PASS:", msg)


# 1. 公开品牌 & 指南 & 注册脚本
st, js, _ = call("GET", "/api/brand")
ok(st == 200 and js["ok"] and js["name"] == "云枢桌面运维", "默认品牌为中性「云枢桌面运维」")
ok("星辰" not in json.dumps(js, ensure_ascii=False), "默认品牌不含星辰")
st, raw, _ = call("GET", "/download/AI接入与管理指南.md", raw=True)
txt = raw.decode("utf-8")
ok(st == 200 and "云枢桌面运维" in txt and "/mcp" in txt, "AI 接入指南按动态品牌生成")
st, raw, _ = call("GET", "/download/Register-DeskOpsMcp.ps1", raw=True)
txt = raw.decode("utf-8")
ok(st == 200 and "__SERVER_BASE__" not in txt and "/api/device/register" in txt and "云枢桌面运维" in txt, "注册脚本动态渲染且无占位符残留")
ok("10.8.8.190" not in txt, "注册脚本不含硬编码星辰服务器地址")

# 2. 登录
st, js, _ = call("POST", "/api/admin/login", {"username": ADMIN_USER, "password": ADMIN_PASS})
ok(st == 200 and js.get("ok"), "管理员登录成功")
st, js, _ = call("GET", "/api/admin/overview")
ok(st == 200 and js.get("ok") and "brand" in js and "runtime_settings" in js and "templates" in js, "概览含品牌/运行时设置/模板状态")
ok(js["templates"]["agent"]["available"] and js["templates"]["admin"]["available"], "员工端与管理端模板均已就绪")

# 3. 改品牌 + 自动生成客户端
brand_body = {
    "brand_name": "星辰桌面运维", "brand_short": "星辰", "company_name": "示例科技有限公司",
    "support_dept": "运维中心", "brand_primary": "#1D4ED8", "brand_logo_url": "", "brand_footer": "企业级 AI 桌面运维平台",
    "copy_help_text": "请通过{brand_name} MCP 查看节点 ID：{node_id} 的远程协助申请并接入协助。",
    "admin_autostart": True, "agent_autostart": True, "auto_build": True,
}
st, js, _ = call("POST", "/api/admin/brand", brand_body)
ok(st == 200 and js.get("ok") and len(js.get("builds", [])) == 2 and not js.get("warnings"), "品牌保存成功并自动生成员工端/管理端")
agent_build = [b for b in js["builds"] if b["kind"] == "agent"][0]
admin_build = [b for b in js["builds"] if b["kind"] == "admin"][0]
for b, expect_head in ((agent_build, b"MZ"), (admin_build, b"MZ")):
    st, raw, _ = call("GET", b["download_path"], raw=True)
    ok(st == 200 and raw[:2] == expect_head and raw[-8:] == b"DSKBOOT1", "生成包可下载且含 DSKBOOT1 引导: " + b["filename"])
    blen = struct.unpack("<I", raw[-12:-8])[0]
    blob = json.loads(raw[-12 - blen:-12].decode("utf-8"))
    ok(blob["server_base"] == BASE and blob["brand"]["name"] == "星辰桌面运维", "引导内含服务器地址与当前品牌")
    open("C:/Users/xrfis/AppData/Local/Temp/" + b["filename"], "wb").write(raw)
st, js, _ = call("GET", "/api/brand")
ok(js["name"] == "星辰桌面运维" and js["support_dept"] == "运维中心" and "{node_id}" in js["copy_help_text"] and "{brand_name}" in js["copy_help_text"], "公开品牌接口实时反映星辰配置")
st, js, _ = call("GET", "/api/admin/overview")
ok(len(js["help_requests"]) == 0 and js.get("help_form") is not None, "帮助表单配置可读取")
st, js, _ = call("POST", "/api/admin/help-problem-types", {"name": "测试类型-自动化", "enabled": True})
ok(st == 200 and js.get("ok"), "后台可新增问题类型")
tid = js.get("id")
ok(bool(tid), "新增问题类型返回新 ID")
st, js, _ = call("DELETE", "/api/admin/help-problem-types/%s" % tid)
ok(st == 200 and js.get("ok"), "后台可删除问题类型")
st, js, _ = call("GET", "/api/agent/help-form")
ok(st == 200 and js["brand"]["name"] == "星辰桌面运维" and len(js.get("types", [])) > 0, "员工端申请弹窗接口下发品牌与问题类型")

# 4. 运行时设置
st, js, _ = call("POST", "/api/admin/runtime-settings", {"admin_autostart": False})
ok(st == 200 and js.get("runtime_settings", {}).get("admin_autostart") is False, "开机启动后台开关可保存(关)")
st, js, _ = call("GET", "/api/brand")
ok(js["admin_autostart"] is False, "品牌公开接口反映开机启动开关")
st, js, _ = call("POST", "/api/admin/runtime-settings", {"admin_autostart": True})
ok(st == 200 and js["runtime_settings"]["admin_autostart"] is True, "开机启动后台开关可保存(开)")

# 5. MCP 设备认证 / 授权 / 吊销 / 拉黑
st, reg, _ = call("POST", "/api/device/register", {"hostname": "TEST-PC", "username": "tester", "os": "Windows 11", "label": "自动化测试机", "machine_id": "MACHINE-FP-001"})
ok(st == 200 and reg["ok"] and reg["status"] == "pending", "设备注册进入待授权")
cid, secret = reg["client_id"], reg["secret"]
st, js, _ = call("GET", "/api/device/status?client_id=%s&secret=%s" % (cid, secret))
ok(st == 200 and js["status"] == "pending", "待授权状态可查询")
def mcp_post(url, payload, headers=None):
    h = {"Accept": "application/json, text/event-stream", "Content-Type": "application/json"}
    h.update(headers or {})
    req = urllib.request.Request(url, data=json.dumps(payload).encode(), method="POST", headers=h)
    try:
        with urllib.request.urlopen(req, timeout=10) as r:
            return r.status, r.read().decode("utf-8", "replace")
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "replace")
init_body = {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2024-11-05", "capabilities": {}, "clientInfo": {"name": "t", "version": "1"}}}
st, _ = mcp_post(BASE + "/mcp?device_id=%s&device_token=%s" % (cid, secret), init_body)
ok(st in (401, 403), "未授权设备 MCP 请求被拒绝(%s)" % st)
st, js, _ = call("POST", "/api/admin/clients/%s/authorize" % cid, {})
ok(st == 200 and js.get("status") == "authorized", "后台授权设备成功")
st, js, _ = call("GET", "/api/device/status?client_id=%s&secret=%s" % (cid, secret))
ok(st == 200 and js["status"] == "authorized" and "device_token=" in js.get("mcp_url", ""), "授权后返回 MCP 连接地址")
st, body = mcp_post(BASE + "/mcp?device_id=%s&device_token=%s" % (cid, secret), init_body)
ok(st == 200 and "deskops" in body and "星辰桌面运维" in body, "授权设备可调用 MCP initialize（品牌动态）")
st, body = mcp_post(BASE + "/mcp", {"jsonrpc": "2.0", "id": 2, "method": "tools/list"}, {"Authorization": "Bearer deskops_testtoken"})
ok(st == 200 and "desktop_request_session" in body and "desktop_submit_result" in body, "主 Token 可列取 MCP 工具")
st, js, _ = call("POST", "/api/admin/clients/%s/blacklist" % cid, {"reason": "自动化测试拉黑"})
ok(st == 200 and js.get("status") == "blacklisted", "后台拉黑设备成功")
st, js, _ = call("GET", "/api/device/status?client_id=%s&secret=%s" % (cid, secret))
ok(js["status"] == "blacklisted", "拉黑状态实时生效")
st, js, _ = call("POST", "/api/device/register", {"hostname": "TEST-PC2", "machine_id": "MACHINE-FP-001"})
ok(st == 403 and js.get("blacklisted") is True, "同机器指纹重新注册被黑名单拦截(403)")
st, js, _ = call("POST", "/api/admin/clients/%s/authorize" % cid, {})
ok(st == 400, "黑名单设备不可直接重新授权")
st, js, _ = call("POST", "/api/admin/clients/%s/unblacklist" % cid, {})
ok(st == 200 and js.get("status") == "revoked", "解除拉黑后为吊销状态")
st, js, _ = call("POST", "/api/admin/clients/%s/authorize" % cid, {})
ok(st == 200 and js.get("status") == "authorized", "解除拉黑后可重新授权")
st, js, _ = call("POST", "/api/admin/clients/%s/revoke" % cid, {})
ok(st == 200 and js.get("status") == "revoked", "后台可吊销设备")
st, _ = mcp_post(BASE + "/mcp?device_id=%s&device_token=%s" % (cid, secret), init_body)
ok(st in (401, 403), "吊销后 MCP 立即拒绝(%s)" % st)

# 6. 节点创建/重置令牌/复制协助文案字段
st, js, _ = call("POST", "/api/admin/nodes", {"node_id": "DS-TEST-001", "name": "测试电脑", "employee_name": "张三", "department": "运维中心"})
ok(st == 200 and js.get("ok") and js.get("access_token", "").startswith("dks_"), "后台创建节点并返回 dks_ 接入码")
st, js, _ = call("POST", "/api/admin/nodes/DS-TEST-001/reset-token", {})
ok(st == 200 and js.get("ok") and js.get("access_token", "").startswith("dks_"), "后台重置节点接入码成功")
st, js, _ = call("GET", "/api/admin/audits")
ok(st == 200 and js.get("ok") and len(js.get("audits", [])) >= 5, "审计日志可查询")
st, js, _ = call("POST", "/api/admin/rotate-mcp-token", {})
ok(st == 200 and js.get("mcp_token", "").startswith("deskops_"), "主 MCP Token 可在后台轮换")
st, raw, _ = call("GET", "/metrics", raw=True)
ok(st == 200 and b"hkops_sessions_active" in raw, "Prometheus 监控指标可抓取")
print("\nALL API TESTS PASSED")