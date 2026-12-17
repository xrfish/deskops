# DeskOps (云枢桌面运维) | Copyright (c) 2026 xrfish | MIT License (copyright notice must be retained)
# -*- coding: utf-8 -*-
"""v0.7.0 安全与健壮性审核测试（本地临时服务 http://127.0.0.1:18095）"""
import json, sys, urllib.request, urllib.error, http.cookiejar, time

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:18095"
cj = http.cookiejar.CookieJar()
op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(cj))
no = urllib.request.build_opener()
fails = []


def call(method, path, body=None, opener=op, headers=None):
    data = json.dumps(body, ensure_ascii=False).encode() if body is not None else None
    h = dict(headers or {})
    if body is not None:
        h["Content-Type"] = "application/json"
    req = urllib.request.Request(BASE + path, data=data, method=method, headers=h)
    try:
        with opener.open(req, timeout=10) as r:
            raw = r.read()
            try:
                js = json.loads(raw.decode("utf-8"))
            except Exception:
                js = raw.decode("utf-8", "replace")
            return r.status, js, dict(r.headers)
    except urllib.error.HTTPError as e:
        raw = e.read()
        try:
            js = json.loads(raw.decode("utf-8"))
        except Exception:
            js = raw.decode("utf-8", "replace")
        return e.code, js, dict(e.headers)


def check(cond, msg):
    print(("PASS: " if cond else "FAIL: ") + msg)
    if not cond:
        fails.append(msg)


# 1. 管理接口默认拒绝未登录访问
admin_routes = [
    ("GET", "/api/admin/overview"), ("GET", "/api/admin/brand"), ("POST", "/api/admin/brand"),
    ("GET", "/api/admin/help-form"), ("POST", "/api/admin/help-form"), ("POST", "/api/admin/help-problem-types"),
    ("PUT", "/api/admin/help-problem-types/1"), ("DELETE", "/api/admin/help-problem-types/1"),
    ("POST", "/api/admin/runtime-settings"), ("POST", "/api/admin/builds"), ("DELETE", "/api/admin/builds/bld_x"),
    ("GET", "/api/admin/guide"), ("GET", "/api/admin/audits"), ("POST", "/api/admin/rotate-mcp-token"),
    ("POST", "/api/admin/nodes"), ("DELETE", "/api/admin/nodes/DS-X"), ("POST", "/api/admin/nodes/DS-X/reset-token"),
    ("POST", "/api/admin/nodes/DS-X/direct-managed"), ("POST", "/api/admin/clients/PC-X/authorize"),
    ("POST", "/api/admin/clients/PC-X/revoke"), ("POST", "/api/admin/clients/PC-X/blacklist"),
    ("DELETE", "/api/admin/clients/PC-X"), ("POST", "/api/admin/enrollments/AR-X/approve"),
    ("DELETE", "/api/admin/enrollments/AR-X"), ("POST", "/api/admin/help-requests/1/handled"),
    ("POST", "/api/admin/sessions/S-X/close"), ("POST", "/api/admin/sessions/S-X/result"),
    ("POST", "/api/admin/sessions/S-X/rd/start"), ("GET", "/api/admin/sessions/S-X/rd/frame"),
    ("POST", "/api/admin/sessions/S-X/rd/input"),
]
bad = []
for m, p in admin_routes:
    st, js, _ = call(m, p, {} if m in ("POST", "PUT") else None, opener=no)
    if st not in (401, 403):
        bad.append((m, p, st))
check(not bad, "全部 %d 个管理接口未登录访问均被拒绝 %s" % (len(admin_routes), bad))

# 2. API 文档与调试入口默认关闭 + 安全响应头
for p in ("/openapi.json", "/docs", "/redoc"):
    st, _, _ = call("GET", p, opener=no)
    check(st == 404, "调试/文档入口默认关闭: %s -> %s" % (p, st))
st, _, hdrs = call("GET", "/health", opener=no)
lh = {k.lower(): v for k, v in hdrs.items()}
check(lh.get("x-frame-options") == "DENY" and lh.get("x-content-type-options") == "nosniff" and lh.get("referrer-policy") == "no-referrer", "安全响应头齐全")

# 3. 登录与 Cookie 属性
st, js, _ = call("POST", "/api/admin/login", {"username": "admin", "password": "bad"})
check(st == 401, "错误密码返回 401")
st, js, hdrs = call("POST", "/api/admin/login", {"username": "admin", "password": "Test@12345"})
sc = ""
for k, v in hdrs.items():
    if k.lower() == "set-cookie":
        sc = v
check(st == 200 and "HttpOnly" in sc and "SameSite=lax" in sc, "登录成功且 Cookie 含 HttpOnly + SameSite=Lax")
check("Secure" not in sc, "HTTP 部署下未强制 Secure（HTTPS 反向代理下自动带 Secure）")

# 4. 输入校验
st, js, _ = call("POST", "/api/admin/brand", {"brand_primary": "red"})
check(st == 400, "品牌主色非法值被拒绝")
st, js, _ = call("POST", "/api/admin/brand", {"copy_help_text": "没有占位符"})
check(st == 400, "复制协助模板缺少占位符被拒绝")
st, js, _ = call("POST", "/api/admin/brand", {"brand_name": ""})
check(st == 400, "品牌名称空值被拒绝")
st, js, _ = call("POST", "/api/admin/nodes", {"node_id": "bad id!", "name": "x"})
check(st == 400, "非法节点 ID 被拒绝")
st, js, _ = call("POST", "/api/admin/nodes", {"node_id": "DS-VALID-1", "name": "测试"})
check(st == 200 and js.get("access_token", "").startswith("dks_"), "合法节点创建成功")
st, js, _ = call("POST", "/api/admin/nodes", {"node_id": "DS-VALID-1", "name": "测试2"})
check(st == 409, "重复节点 ID 返回 409")
st, js, _ = call("POST", "/api/admin/nodes/DS-NOEXIST/reset-token", {})
check(st == 404, "重置不存在节点 Token 返回 404")
st, js, _ = call("GET", "/download/build/..%2F..%2Fconfig.json", opener=no)
check(st == 404, "客户端下载路径遍历无效（404）")
st, js, _ = call("DELETE", "/api/admin/nodes/DS-VALID-1")
check(st == 200, "后台删除节点成功")
st, js, _ = call("GET", "/api/admin/nodes/DS-VALID-1", opener=no)
check(st in (401, 404, 405), "已删除节点不可再访问管理信息")

# 5. 登出后会话立即失效
st, js, _ = call("POST", "/api/admin/logout", {})
check(st == 200, "管理员登出成功")
st, js, _ = call("GET", "/api/admin/overview")
check(st == 401, "登出后旧 Cookie 立即失效")

# 6. 登录暴力破解限流（最后执行；同一来源持续失败后锁定）
codes = []
for i in range(11):
    st, js, _ = call("POST", "/api/admin/login", {"username": "admin", "password": "wrong%d" % i}, opener=no)
    codes.append(st)
check(codes[:10] == [401] * 10 and codes[10] == 429, "连续 10 次错误密码后触发 429 限流: %s" % codes)
st, js, _ = call("POST", "/api/admin/login", {"username": "admin", "password": "Test@12345"}, opener=no)
check(st == 429, "限流期间正确密码同样被暂时拦截（防止无限尝试）")

print("\nAUDIT RESULT:", "ALL PASSED" if not fails else ("FAILED: " + "; ".join(fails)))
sys.exit(0 if not fails else 1)