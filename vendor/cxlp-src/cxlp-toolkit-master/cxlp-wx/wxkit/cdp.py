# -*- coding: utf-8 -*-
"""
cdp.py —— 跑在 WmpfBridge 上的 CDP 客户端

只做三件事：
  evaluate(js)            在 webview 层执行 JS，返回值
  bridge(method, params)  调 WeixinJSBridge.invoke，返回 {data, errMsg}
  get_storage(key)        读小程序 storage
"""
import json
import queue
import time


class CDPError(RuntimeError):
    pass


class CDPClient:
    def __init__(self, bridge, timeout=15):
        self.b = bridge
        self.timeout = timeout
        self._id = 0

    # ---- 底层 ----
    def _next_id(self):
        self._id += 1
        return self._id

    def call(self, method, params=None, timeout=None, retry=3, jscontext_id=""):
        """
        小程序加载过程中会反复重建 webview 连接，消息可能丢在旧连接上。
        超时自动重试，重试前先等连接稳定。
        """
        last_err = None
        for attempt in range(retry):
            try:
                return self._call_once(method, params, timeout, jscontext_id)
            except CDPError as e:
                last_err = e
                if attempt == retry - 1:
                    break
                try:
                    self.b.wait_stable(quiet=1.2, timeout=20)
                except Exception:
                    time.sleep(1.0)
        raise last_err or CDPError("CDP 失败")

    def _call_once(self, method, params=None, timeout=None, jscontext_id=""):
        timeout = timeout or self.timeout
        mid = self._next_id()
        msg = {"id": mid, "method": method, "params": params or {}}
        if not self.b.send_cdp(msg, jscontext_id=jscontext_id):
            raise CDPError("小程序没连上（9421 无客户端）")
        end = time.time() + timeout
        while time.time() < end:
            try:
                obj = self.b.inbox.get(timeout=max(0.1, end - time.time()))
            except queue.Empty:
                break
            if obj.get("id") == mid:
                return obj
        raise CDPError(f"CDP 超时：{method}")

    # ---- 上层 ----
    def evaluate(self, expr, await_promise=False, timeout=None, jscontext_id=""):
        r = self.call("Runtime.evaluate", {
            "expression": expr,
            "returnByValue": True,
            "awaitPromise": await_promise,
        }, timeout=timeout, jscontext_id=jscontext_id)
        if "error" in r:
            raise CDPError(json.dumps(r["error"], ensure_ascii=False))
        res = r.get("result") or {}
        if res.get("exceptionDetails"):
            exc = res["exceptionDetails"].get("exception") or {}
            raise CDPError(exc.get("description")
                           or res["exceptionDetails"].get("text") or "JS 异常")
        return res.get("result", {}).get("value")

    def bridge(self, method, params=None, timeout=None):
        body = json.dumps(params or {}, ensure_ascii=False)
        expr = ("new Promise(function(r){try{WeixinJSBridge.invoke(%s,%s,"
                "function(x){r(JSON.stringify(x))})}catch(e){"
                "r(JSON.stringify({errMsg:'THROW '+e.message}))}})"
                % (json.dumps(method), body))
        v = self.evaluate(expr, await_promise=True, timeout=timeout)
        if isinstance(v, str):
            try:
                return json.loads(v)
            except Exception:
                return {"errMsg": "RAW", "raw": v}
        return v or {}

    def get_storage(self, key):
        r = self.bridge("getStorage", {"key": key})
        err = r.get("errMsg", "")
        data = r.get("data")
        if isinstance(data, str) and data:
            try:
                return json.loads(data), err
            except Exception:
                return data, err
        return data, err

    def storage_keys(self):
        r = self.bridge("getStorageInfo", {})
        return r.get("keys") or []

    def login_code(self):
        r = self.bridge("login", {}, timeout=25)
        return r.get("code")

    # ---- 健康检查 ----
    def ping(self):
        try:
            return self.evaluate("1+1") == 2
        except Exception:
            return False

    def page_url(self):
        try:
            return self.evaluate("location.href")
        except Exception:
            return ""
