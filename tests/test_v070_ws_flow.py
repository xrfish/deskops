# DeskOps (云枢桌面运维) | Copyright (c) 2026 xrfish | MIT License (copyright notice must be retained)
# -*- coding: utf-8 -*-
"""v0.7.0 员工端协议闭环审核测试（模拟员工端 WebSocket，验证申请→AI 拉取→会话→结果→关闭）"""
import asyncio, json, sys, urllib.request, urllib.error, http.cookiejar
import websockets

BASE = "http://127.0.0.1:18095"
WSURL = "ws://127.0.0.1:18095/agent/ws"
cj = http.cookiejar.CookieJar()
op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(cj))
fails = []

def check(cond, msg):
    print(("PASS: " if cond else "FAIL: ") + msg)
    if not cond: fails.append(msg)

def http(method, path, body=None, headers=None):
    data = json.dumps(body, ensure_ascii=False).encode() if body is not None else None
    h = dict(headers or {})
    if body is not None: h["Content-Type"] = "application/json"
    req = urllib.request.Request(BASE + path, data=data, method=method, headers=h)
    try:
        with op.open(req, timeout=15) as r:
            return r.status, json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        return e.code, json.loads(e.read().decode("utf-8"))

def mcp_tool(name, args):
    st, d = http("POST", "/mcp", {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": args}},
                 {"Accept": "application/json, text/event-stream", "Authorization": "Bearer deskops_testtoken"})
    res = d.get("result", {})
    text = "".join(c.get("text", "") for c in res.get("content", []) if isinstance(c, dict))
    return st, text, res.get("structuredContent") or {}

async def recv_until(ws, wanted, timeout=6.0):
    seen = []
    end = asyncio.get_event_loop().time() + timeout
    while asyncio.get_event_loop().time() < end:
        try:
            raw = await asyncio.wait_for(ws.recv(), timeout=max(0.1, end - asyncio.get_event_loop().time()))
        except asyncio.TimeoutError:
            break
        m = json.loads(raw)
        seen.append(m.get("type"))
        if m.get("type") in wanted:
            return m, seen
    return None, seen

async def main():
    st, js = http("POST", "/api/admin/login", {"username": "admin", "password": "Test@12345"})
    check(st == 200, "管理员登录成功")
    st, node = http("POST", "/api/admin/nodes", {"node_id": "DS-WSAUDIT", "name": "协议审核机", "employee_name": "测试员", "department": "信息部"})
    token = node.get("access_token", "")
    check(st == 200 and token.startswith("dks_"), "创建测试节点")
    # 错误接入码
    async with websockets.connect(WSURL) as ws0:
        await ws0.send(json.dumps({"type": "hello", "node_id": "DS-WSAUDIT", "token": "wrong", "info": {"hostname": "AUDIT-PC"}}))
        raw = await asyncio.wait_for(ws0.recv(), timeout=5)
        check(json.loads(raw).get("type") == "hello_err", "错误接入码被拒绝(hello_err)")
    async with websockets.connect(WSURL) as ws:
        await ws.send(json.dumps({"type": "hello", "node_id": "DS-WSAUDIT", "token": token, "info": {"hostname": "AUDIT-PC", "username": "tester", "ip": "127.0.0.1", "agent_version": "0.7.0"}}))
        m, seen = await recv_until(ws, {"hello_ok"})
        check(m is not None and "brand" in m, "正确接入码连接成功并下发品牌")
        # 员工提交协助申请（含问题类型与描述）
        await ws.send(json.dumps({"type": "help_request", "problem_type": "其他问题（请在下方补充）", "note": "帮我看看装了哪些软件？", "consent": True}, ensure_ascii=False))
        m, seen = await recv_until(ws, {"help_ack"})
        check(m is not None, "员工提交协助申请收到 help_ack")
        # 同节点重复提交合并为同一条 pending
        await ws.send(json.dumps({"type": "help_request", "problem_type": "其他问题（请在下方补充）", "note": "帮我看看装了哪些软件？（补充）", "consent": True}, ensure_ascii=False))
        await recv_until(ws, {"help_ack"})
        st, ov = http("GET", "/api/admin/overview")
        hrs = [h for h in ov.get("help_requests", []) if h.get("node_id") == "DS-WSAUDIT"]
        check(len(hrs) == 1 and "补充" in (hrs[0].get("note") or "") and hrs[0].get("problem_type") == "其他问题（请在下方补充）", "后台待处理申请包含问题类型与完整描述且重复提交不重复建单 %s" % hrs)
        # AI 按节点 ID 拉取详情
        st, txt, sc = mcp_tool("desktop_get_help_request", {"node_id": "DS-WSAUDIT"})
        check(sc.get("found") is True and "装" in txt or "软件" in txt, "AI 只需节点 ID 即可拉取申请详情")
        # 申请后直接发起会话 → 视为已同意自动接通，员工端收到 session_started
        st, txt, sc = mcp_tool("desktop_request_session", {"node_id": "DS-WSAUDIT", "reason": "查看软件清单", "wait_seconds": 0})
        sid = sc.get("session_id", "")
        check(sc.get("status") == "accepted" and sid.startswith("S-"), "员工已申请协助时 AI 发起会话直接接通")
        m, seen = await recv_until(ws, {"session_started"})
        check(m is not None and m.get("session_id") == sid, "员工端收到 session_started 进入协助状态")
        # 远程桌面开启
        st, rd = http("POST", "/api/admin/sessions/%s/rd/start" % sid, {})
        check(st == 200 and rd.get("ok"), "已接通会话可开启人工远程桌面")
        m, seen = await recv_until(ws, {"rd_start"})
        check(m is not None, "员工端收到 rd_start 开始采集桌面")
        # 发送处理结果 → 员工端收到 case_result
        st, txt, sc = mcp_tool("desktop_submit_result", {"session_id": sid, "problem": "员工想查看已安装软件", "cause": "员工主动咨询，非故障", "solution": "已导出软件清单并告知"})
        check(sc.get("sent") is True, "处理结果成功推送到员工端")
        m, seen = await recv_until(ws, {"case_result"})
        check(m is not None and m.get("problem") and m.get("cause") and m.get("solution"), "员工端收到三段式处理结果 case_result")
        # 结束会话
        st, txt, sc = mcp_tool("desktop_close_session", {"session_id": sid})
        check(sc.get("status") == "closed", "AI 结束会话成功")
        m, seen = await recv_until(ws, {"session_closed"})
        check(m is not None and m.get("session_id") == sid, "员工端收到 session_closed 退出协助状态")
        # 再次提交一条申请后删除节点，验证不会留下“幽灵申请/僵尸会话”
        await ws.send(json.dumps({"type": "help_request", "problem_type": "其他问题（请在下方补充）", "note": "删除节点前的未处理申请", "consent": True}, ensure_ascii=False))
        m, seen = await recv_until(ws, {"help_ack"})
        check(m is not None, "删除节点前再次提交待处理申请")
        st, ov = http("GET", "/api/admin/overview")
        check(any(h.get("node_id") == "DS-WSAUDIT" for h in ov.get("help_requests", [])), "待处理申请已出现在后台概览")
    await asyncio.sleep(0.8)
    st, ov = http("GET", "/api/admin/overview")
    nd = [n for n in ov.get("nodes", []) if n.get("node_id") == "DS-WSAUDIT"][0]
    check(nd.get("online") is False, "WebSocket 断开后节点自动判定离线")
    # 清理测试节点
    st, _ = http("DELETE", "/api/admin/nodes/DS-WSAUDIT")
    check(st == 200, "清理测试节点")
    st, ov = http("GET", "/api/admin/overview")
    check(not any(h.get("node_id") == "DS-WSAUDIT" for h in ov.get("help_requests", [])), "删除节点后待处理申请自动清理(无幽灵申请)")
    active_s = [x for x in ov.get("sessions", []) if x.get("node_id") == "DS-WSAUDIT" and x.get("status") in ("pending", "accepted")]
    check(not active_s, "删除节点后无残留活动会话")

asyncio.run(main())
print("\nWS PROTOCOL AUDIT:", "ALL PASSED" if not fails else ("FAILED: " + "; ".join(fails)))
sys.exit(0 if not fails else 1)