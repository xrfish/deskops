# -*- coding: utf-8 -*-
"""v0.8.0 新功能审核测试：通知渠道配置化、品牌 Logo 上传、能力包规则集下发/确认/执行/撤销"""
import asyncio, base64, json, sys, threading, urllib.request, urllib.error, http.cookiejar
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import websockets

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 18096
BASE = "http://127.0.0.1:%d" % PORT
WSURL = "ws://127.0.0.1:%d/agent/ws" % PORT
ADMIN_USER = "admin"
ADMIN_PASS = "Test@12345"
MCP_TOKEN = sys.argv[2] if len(sys.argv) > 2 else "deskops_testtoken"

cj = http.cookiejar.CookieJar()
op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(cj))
fails = []
hook_hits = []


def check(cond, msg):
    print(("PASS: " if cond else "FAIL: ") + msg)
    if not cond:
        fails.append(msg)


def http(method, path, body=None, headers=None):
    data = json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None
    h = dict(headers or {})
    if body is not None:
        h["Content-Type"] = "application/json"
    req = urllib.request.Request(BASE + path, data=data, method=method, headers=h)
    try:
        with op.open(req, timeout=15) as r:
            raw = r.read()
            ctype = r.headers.get("Content-Type", "")
            if "json" in ctype:
                return r.status, json.loads(raw.decode("utf-8"))
            return r.status, raw
    except urllib.error.HTTPError as e:
        raw = e.read()
        try:
            return e.code, json.loads(raw.decode("utf-8"))
        except Exception:
            return e.code, {"raw": raw.decode("utf-8", "replace")}


def mcp_tool(name, args):
    st, d = http("POST", "/mcp", {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": args}},
                 {"Accept": "application/json, text/event-stream", "Authorization": "Bearer " + MCP_TOKEN})
    res = d.get("result", {}) if isinstance(d, dict) else {}
    text = "".join(c.get("text", "") for c in res.get("content", []) if isinstance(c, dict))
    return st, text, res.get("structuredContent") or {}


class HookHandler(BaseHTTPRequestHandler):
    def do_POST(self):
        ln = int(self.headers.get("Content-Length") or 0)
        raw = self.rfile.read(ln).decode("utf-8", "replace")
        try:
            body = json.loads(raw)
        except Exception:
            body = {"raw": raw}
        hook_hits.append({"path": self.path, "body": body})
        resp = json.dumps({"errcode": 0, "code": 0, "StatusCode": 0, "ok": True}).encode("utf-8")
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(resp)))
        self.end_headers()
        self.wfile.write(resp)

    def log_message(self, *a):
        pass


def start_mock_hook():
    srv = ThreadingHTTPServer(("127.0.0.1", 0), HookHandler)
    th = threading.Thread(target=srv.serve_forever)
    th.daemon = True
    th.start()
    return srv, srv.server_address[1]


def login():
    st, js = http("POST", "/api/admin/login", {"username": ADMIN_USER, "password": ADMIN_PASS})
    check(st == 200 and js.get("ok"), "管理员登录成功")


def test_notify():
    st, js = http("GET", "/api/admin/notify-settings")
    chs = js.get("settings", {}).get("channels", {})
    check(st == 200 and set(chs.keys()) == {"dingtalk", "wecom", "feishu", "email"}, "通知渠道包含钉钉/企业微信/飞书/邮件四类且默认均不启用")
    check(all(not chs[c].get("enabled") for c in chs), "默认不内置启用任何厂商通知")
    # 非法配置（启用钉钉但 webhook 为空）应被拒绝
    st, js = http("POST", "/api/admin/notify-settings", {"channels": {"dingtalk": {"enabled": True, "mode": "webhook", "webhook": ""}}})
    check(st == 400 and "Webhook" in (js.get("error") or ""), "启用钉钉但未填 Webhook 被校验拒绝")
    srv, hp = start_mock_hook()
    try:
        base = "http://127.0.0.1:%d" % hp
        body = {"channels": {
            "dingtalk": {"enabled": True, "mode": "webhook", "webhook": base + "/dingtalk", "secret": "SECtestsecret", "client_id": "", "client_secret": "", "robot_code": "", "user_ids": ""},
            "wecom": {"enabled": True, "webhook": base + "/wecom"},
            "feishu": {"enabled": True, "webhook": base + "/feishu", "secret": "fssecret"},
            "email": {"enabled": False, "smtp_host": "smtp.example.com", "smtp_port": 465, "security": "ssl", "smtp_user": "u@example.com",
                      "smtp_password": "secret-pass", "from_addr": "u@example.com", "to_addrs": "a@example.com,b@example.com", "subject_prefix": "【测试】"},
        }}
        st, js = http("POST", "/api/admin/notify-settings", body)
        check(st == 200 and js.get("ok"), "保存钉钉/企业微信/飞书配置成功")
        masked = js.get("settings", {}).get("channels", {})
        check(masked.get("dingtalk", {}).get("secret") == "" and masked.get("dingtalk", {}).get("secret_configured") is True, "钉钉密钥返回脱敏且标记已配置")
        check(masked.get("email", {}).get("smtp_password") == "" and masked.get("email", {}).get("smtp_password_configured") is True, "邮件密码返回脱敏且标记已配置")
        # 留空密钥保存不应清空原密钥
        st, js2 = http("POST", "/api/admin/notify-settings", {"channels": {"dingtalk": {"secret": ""}}})
        check(st == 200 and js2.get("settings", {}).get("channels", {}).get("dingtalk", {}).get("secret_configured") is True, "密钥留空保存保持已保存值不变")
        # 三个 Webhook 渠道逐个测试
        for ch in ("dingtalk", "wecom", "feishu"):
            st, js3 = http("POST", "/api/admin/notify-test", {"channel": ch})
            check(st == 200 and js3.get("ok"), "通知渠道测试发送成功：" + ch)
        paths = [h["path"] for h in hook_hits]
        check(any(p.startswith("/dingtalk?") for p in paths), "钉钉 Webhook 带加签参数请求成功")
        check("/wecom" in paths and "/feishu" in paths, "企业微信/飞书 Webhook 均实际收到测试请求")
        # 飞书带签名
        fh = [h for h in hook_hits if h["path"] == "/feishu"]
        check(fh and "sign" in fh[0]["body"] and "timestamp" in fh[0]["body"], "飞书带签名密钥时自动附加 sign/timestamp")
        # 未启用渠道测试应拒绝
        st, js4 = http("POST", "/api/admin/notify-test", {"channel": "email"})
        check(st == 400 and "尚未启用" in (js4.get("error") or ""), "未启用渠道测试返回明确提示")
        # 邮件配置校验（启用但缺收件人）
        st, js5 = http("POST", "/api/admin/notify-settings", {"channels": {"email": {"enabled": True, "to_addrs": ""}}})
        check(st == 400 and "收件人" in (js5.get("error") or ""), "启用邮件但缺收件人被校验拒绝")
    finally:
        srv.shutdown()
        srv.server_close()
    # 恢复未启用状态，避免后续用例触发外发
    st, _ = http("POST", "/api/admin/notify-settings", {"channels": {
        "dingtalk": {"enabled": False}, "wecom": {"enabled": False}, "feishu": {"enabled": False}, "email": {"enabled": False},
    }})
    check(st == 200, "测试结束恢复通知渠道未启用状态")


def test_logo():
    png = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lK3Q6wAAAABJRU5ErkJggg==")
    st, js = http("POST", "/api/admin/brand/logo", {"filename": "logo.png", "data": "data:image/png;base64," + base64.b64encode(png).decode()})
    check(st == 200 and js.get("ok") and "/brand/logo" in (js.get("logo_url") or ""), "上传 PNG 品牌 Logo 成功")
    st, raw = http("GET", "/brand/logo")
    check(st == 200 and isinstance(raw, bytes) and raw.startswith(b"\x89PNG"), "上传后的 Logo 可通过 /brand/logo 访问")
    st, js = http("GET", "/api/brand")
    check(st == 200 and js.get("logo_url", "").startswith("http") and "/brand/logo" in js.get("logo_url", ""), "公开品牌接口返回绝对 Logo URL 供客户端加载")
    st, js = http("POST", "/api/admin/brand/logo", {"filename": "x.txt", "data": base64.b64encode(b"not-an-image").decode()})
    check(st == 400, "非图片文件上传 Logo 被拒绝")
    st, js = http("POST", "/api/admin/brand/logo", {"clear": True})
    check(st == 200 and js.get("ok") and (js.get("brand", {}).get("brand_logo_url") == ""), "可清除品牌 Logo 恢复默认")


def ws_recv_until_sync_drain(ws):
    pass


async def test_capability():
    st, js = http("POST", "/api/admin/nodes", {"node_id": "DS-V080", "name": "能力包测试机", "employee_name": "测试员", "department": "信息部"})
    token = js.get("access_token", "") if isinstance(js, dict) else ""
    check(st == 200 and token.startswith("dks_"), "创建能力包测试节点")
    st, js = http("POST", "/api/admin/capabilities", {"id": "bad_spec", "name": "非法动作", "version": "1.0.0", "author": "tester",
        "spec": {"schema": 1, "rules": [{"id": "evil", "name": "非法", "steps": [{"action": "cmd_exec"}]}]}})
    check(st == 400, "规则集包含非白名单动作被拒绝")
    good_spec = {
        "schema": 1, "description": "办公网络与软件环境一键体检", "author": "信息部 / AI", "requires_confirm": True,
        "rules": [{
            "id": "office_net_check", "name": "办公网络一键体检", "description": "系统信息与网络诊断",
            "steps": [{"action": "sys_info", "label": "系统信息"}, {"action": "net_diag", "label": "网络诊断", "params": {"domains": ["oa.example.com"]}}]
        }]
    }
    st, js = http("POST", "/api/admin/capabilities", {"id": "office_net_check", "name": "办公网络与软件环境体检", "version": "1.0.0",
        "description": "一键体检", "author": "信息部 / AI", "enabled": True, "spec": good_spec})
    check(st == 200 and js.get("ok") and js.get("capability", {}).get("rules_count") == 1, "创建合规能力包成功")
    st, js = http("POST", "/api/admin/capabilities/office_net_check/push", {"node_ids": ["DS-V080"]})
    check(st == 200 and js.get("ok") and js["pushed"][0]["ok"], "能力包下发到节点进入待确认")

    async with websockets.connect(WSURL) as ws:
        await ws.send(json.dumps({"type": "hello", "node_id": "DS-V080", "token": token, "info": {"hostname": "V080-TEST", "username": "tester", "ip": "127.0.0.1", "agent_version": "0.8.0"}}))
        hello = json.loads(await asyncio.wait_for(ws.recv(), 5))
        check(hello.get("type") == "hello_ok", "模拟员工端连接成功")
        # 主动拉取能力包：待确认的能力包被下发
        await ws.send(json.dumps({"type": "capability_sync", "accepted": []}))
        offer = None
        sync_ack = None
        for _ in range(8):
            m = json.loads(await asyncio.wait_for(ws.recv(), 5))
            if m.get("type") == "capability_offer":
                offer = m
            elif m.get("type") == "capability_sync_ack":
                sync_ack = m
                break
        check(offer is not None and offer.get("pack_id") == "office_net_check" and offer.get("version") == "1.0.0", "客户端主动拉取收到能力包 offer（含规则集）")
        check(sync_ack is not None and sync_ack.get("offers") == 1, "能力包同步返回 ack 与待确认数量")
        check(any(r.get("id") == "office_net_check" for r in (offer.get("spec", {}).get("rules") or [])), "下发的规则集内容完整")
        # 服务端状态 pending；此时能力包动作不可见、不可执行
        st, txt, sc = mcp_tool("desktop_list_actions", {"node_id": "DS-V080"})
        check("cap:office_net_check:office_net_check" not in txt, "员工未确认前能力包动作不会出现在可用动作中")
        # 发起会话并模拟员工允许
        st, txt, sc = mcp_tool("desktop_request_session", {"node_id": "DS-V080", "reason": "能力包测试", "wait_seconds": 0})
        sid = sc.get("session_id", "")
        if sc.get("status") == "pending":
            req = json.loads(await asyncio.wait_for(ws.recv(), 5))
            check(req.get("type") == "session_request", "员工端收到会话确认请求")
            await ws.send(json.dumps({"type": "session_accept", "session_id": sid}))
            started = json.loads(await asyncio.wait_for(ws.recv(), 5))
            check(started.get("type") == "session_started", "员工端收到 session_started")
        else:
            check(sc.get("status") == "accepted", "会话自动接通")
        st, txt, sc = mcp_tool("desktop_run_action", {"session_id": sid, "action": "cap:office_net_check:office_net_check"})
        check("等待员工" in txt or "未确认" in txt, "未确认能力包的动作被服务端拒绝执行")
        # 员工拒绝/未选择 → 不生效
        await ws.send(json.dumps({"type": "capability_decision", "pack_id": "office_net_check", "version": "1.0.0", "accept": False}))
        ack = json.loads(await asyncio.wait_for(ws.recv(), 5))
        check(ack.get("type") == "capability_decision_ack" and ack.get("status") == "rejected", "员工拒绝后服务端记录 rejected")
        st, txt, sc = mcp_tool("desktop_run_action", {"session_id": sid, "action": "cap:office_net_check:office_net_check"})
        check("拒绝" in txt and "不能执行" in txt, "被员工拒绝的能力包不能执行")
        # 重新下发 → 员工接收
        st, js = http("POST", "/api/admin/capabilities/office_net_check/push", {"node_ids": ["DS-V080"]})
        offer2 = json.loads(await asyncio.wait_for(ws.recv(), 5))
        check(offer2.get("type") == "capability_offer" and offer2.get("pack_id") == "office_net_check", "管理员重新下发后在线员工端立即收到 offer")
        await ws.send(json.dumps({"type": "capability_decision", "pack_id": "office_net_check", "version": "1.0.0", "accept": True}))
        ack2 = json.loads(await asyncio.wait_for(ws.recv(), 5))
        check(ack2.get("type") == "capability_decision_ack" and ack2.get("status") == "accepted", "员工确认接收后状态变为 accepted")
        st, txt, sc = mcp_tool("desktop_list_actions", {"node_id": "DS-V080"})
        check("cap:office_net_check:office_net_check" in txt, "接收后能力包动作出现在可用动作列表")
        st, txt, sc = mcp_tool("desktop_list_capabilities", {"node_id": "DS-V080"})
        check("已接收并生效" in txt, "能力包状态可查询为已生效")
        # 执行能力包规则动作 → 员工端收到 capability 动作，按本地规则集执行
        st, txt_holder = None, None
        def _do_run():
            nonlocal st, txt_holder, sc_holder
            st, txt_holder, sc_holder = mcp_tool("desktop_run_action", {"session_id": sid, "action": "cap:office_net_check:office_net_check"})
        sc_holder = {}
        th = threading.Thread(target=_do_run)
        th.start()
        act = json.loads(await asyncio.wait_for(ws.recv(), 8))
        check(act.get("type") == "action" and act.get("action") == "capability" and act.get("capability_id") == "office_net_check" and act.get("rule_id") == "office_net_check", "MCP 下发的规则集动作送到员工端执行")
        check(len(act.get("steps") or []) == 2 and act["steps"][0]["action"] == "sys_info", "规则集 steps 正确")
        await ws.send(json.dumps({"type": "action_result", "action_id": act["action_id"], "session_id": sid, "ok": True,
            "data": {"capability_id": "office_net_check", "rule_id": "office_net_check", "steps": [{"action": "sys_info", "ok": True}, {"action": "net_diag", "ok": True}]},
            "duration_ms": 12}, ensure_ascii=False))
        th.join(timeout=10)
        check(st == 200 and sc_holder.get("ok") is True and "执行成功" in (txt_holder or ""), "能力包规则动作执行成功并返回聚合结果")
        # 主动同步时本地多出的能力包应被撤销
        await ws.send(json.dumps({"type": "capability_sync", "accepted": ["ghost_pack"]}))
        revoke = None
        for _ in range(8):
            m = json.loads(await asyncio.wait_for(ws.recv(), 5))
            if m.get("type") == "capability_revoke" and m.get("pack_id") == "ghost_pack":
                revoke = m
            elif m.get("type") == "capability_sync_ack":
                break
        check(revoke is not None, "主动同步时服务端对未授权能力包下发 capability_revoke")
        # 撤销能力包 → 员工端收到 revoke，动作不可用
        st, js = http("POST", "/api/admin/capabilities/office_net_check/revoke", {"node_id": "DS-V080"})
        check(st == 200 and js.get("ok"), "管理员撤销节点能力包授权")
        rev = json.loads(await asyncio.wait_for(ws.recv(), 5))
        check(rev.get("type") == "capability_revoke" and rev.get("pack_id") == "office_net_check", "在线员工端收到能力包撤销通知")
        st, txt, sc = mcp_tool("desktop_run_action", {"session_id": sid, "action": "cap:office_net_check:office_net_check"})
        check("尚未被下发" in txt or "能力包" in txt, "撤销后能力包动作不可再执行")
        mcp_tool("desktop_close_session", {"session_id": sid})
    # 清理
    st, js = http("DELETE", "/api/admin/capabilities/office_net_check")
    check(st == 200 and js.get("ok"), "删除测试能力包成功")
    st, js = http("DELETE", "/api/admin/nodes/DS-V080")
    check(st == 200, "清理能力包测试节点")


def main():
    login()
    test_notify()
    test_logo()
    asyncio.run(test_capability())
    st, ov = http("GET", "/api/admin/overview")
    check(st == 200 and isinstance(ov.get("capabilities"), list), "后台概览包含能力包列表")
    print("\nV080 FEATURE AUDIT:", "ALL PASSED" if not fails else ("FAILED: " + "; ".join(fails)))
    sys.exit(0 if not fails else 1)


if __name__ == "__main__":
    main()