# -*- coding: utf-8 -*-
"""cxlp 本地工具与 WeChatLocation 图形界面的桥接脚本。

命令通过 argv[1] 传入，参数从 stdin 读取 JSON，结果按行输出 JSON：
  account / login / grab / verify / clear / stats
  run  -> 逐行输出 {"type":"log","msg":...}，最后一行 {"type":"result",...}
"""
import json
import os
import sys

BASE = os.path.dirname(os.path.abspath(__file__))
if BASE not in sys.path:
    sys.path.insert(0, BASE)

from core import account, runner, stats  # noqa: E402


def out(obj):
    sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def read_stdin_json():
    raw = sys.stdin.read()
    if not raw or not raw.strip():
        return {}
    return json.loads(raw)


def public_account(rec):
    if not rec:
        return None
    return {
        "uid": rec.get("uid", ""),
        "name": rec.get("name", ""),
        "student_num": rec.get("student_num", ""),
        "school_id": rec.get("school_id", ""),
        "saved_at": rec.get("saved_at", 0),
    }


def do_login(text, uid="", token="", save_always=True):
    if text and text.strip():
        rec = account.parse_login_data(text)
    else:
        rec = account.from_manual(uid, token)
    ok, msg, rec2 = account.verify(rec)
    if ok:
        rec = rec2
    if ok or save_always:
        account.save(rec)
    return {
        "ok": bool(ok),
        "message": msg,
        "account": public_account(rec),
    }


def cmd_agrab(payload):
    data = payload
    if isinstance(data, dict) and "ok" in data and "data" in data:
        if not data.get("ok"):
            return {"ok": False, "message": str(data.get("err") or "读取小程序存储失败")}
        data = data.get("data")
    if isinstance(data, str):
        try:
            data = json.loads(data)
        except Exception:
            pass
    if not isinstance(data, dict):
        return {"ok": False, "message": "小程序存储里没有 user 登录数据"}
    # 兼容 getStorage 的返回包装
    if isinstance(data.get("data"), dict) and "uid" in data.get("data"):
        data = data["data"]
    text = json.dumps(data, ensure_ascii=False)
    rec = account.parse_login_data(text)
    ok, msg, rec2 = account.verify(rec)
    if ok:
        rec = rec2
    account.save(rec)
    return {"ok": bool(ok), "message": msg, "account": public_account(rec)}


def cmd_stats():
    rec = account.load()
    if not rec:
        return {"ok": False, "message": "请先读取或录入登录态"}
    d = stats.fetch(rec)
    p = d.get("profile") or {}
    if p and rec:
        changed = False
        for k in ("name", "student_num"):
            if p.get(k) and not rec.get(k):
                rec[k] = p[k]
                changed = True
        if changed:
            account.save(rec)
    return {
        "ok": not bool(d.get("errors")),
        "message": "；".join(d.get("errors") or []) or "",
        "data": d,
        "profile": p,
        "stats": d.get("stats") or {},
        "recent": d.get("recent") or [],
        "errors": d.get("errors") or [],
        "account": public_account(rec),
    }


def cmd_run(cfg):
    rec = account.load()
    if not rec:
        return {"ok": False, "reason": "请先读取或录入登录态"}
    def log(msg):
        out({"type": "log", "msg": str(msg)})
    try:
        return runner.run_once(rec, cfg, log=log)
    except Exception as e:
        return {"ok": False, "reason": "%s: %s" % (type(e).__name__, e)}


def main():
    try:
        sys.stdout.reconfigure(encoding="utf-8", newline="\n")
        sys.stderr.reconfigure(encoding="utf-8", newline="\n")
    except Exception:
        pass
    cmd = (sys.argv[1] if len(sys.argv) > 1 else "").lower()
    try:
        if cmd == "account":
            out({"ok": True, "account": public_account(account.load())})
        elif cmd == "verify":
            rec = account.load()
            if not rec:
                out({"ok": False, "message": "请先读取或录入登录态"})
            else:
                ok, msg, rec2 = account.verify(rec)
                if ok:
                    account.save(rec2)
                out({"ok": bool(ok), "message": msg, "account": public_account(rec2)})
        elif cmd == "clear":
            account.clear()
            out({"ok": True, "message": "已清除登录态"})
        elif cmd == "login":
            p = read_stdin_json()
            out(do_login(str(p.get("text") or ""), str(p.get("uid") or ""),
                         str(p.get("token") or "")))
        elif cmd == "grab":
            out(cmd_agrab(read_stdin_json()))
        elif cmd == "stats":
            out(cmd_stats())
        elif cmd == "run":
            out({"type": "result", **(cmd_run(read_stdin_json()))})
        else:
            out({"ok": False, "message": "未知命令: " + cmd})
    except Exception as e:
        if cmd == "run":
            out({"type": "result", "ok": False, "reason": "%s: %s" % (type(e).__name__, e)})
        else:
            out({"ok": False, "message": "%s: %s" % (type(e).__name__, e)})


if __name__ == "__main__":
    main()
