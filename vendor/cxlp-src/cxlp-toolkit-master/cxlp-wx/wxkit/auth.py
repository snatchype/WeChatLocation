# -*- coding: utf-8 -*-
"""
auth.py —— 通过调试桥自动取得登录态

两条路径
    grab(cdp)    只读小程序 storage 里的 loginData，不触发任何请求（最快，无副作用）
    renew(cdp)   调 wx.login 拿 code → loginByCode 换新 token → UserInfo 补资料

返回的账号记录结构与 core.account 一致，可直接保存。
"""
import json
import time

from core.protocol import APP_KEY, EP, CxlpClient


def _to_rec(d, td=None):
    """loginData → 账号记录"""
    td = td or (d.get("token_data") or {})
    sn = str(d.get("student_num") or d.get("number") or "")
    rec = {
        "uid": str(d.get("uid") or ""),
        "token": td.get("access_token") or d.get("token") or "",
        "school_id": int(d.get("school_id") or 464),
        "term_id": int(d.get("term_id") or 0),
        "student_num": sn,
        "card_id": str(d.get("card_id") or sn),
        "name": str(d.get("name") or ""),
        "saved_at": int(time.time()),
        "src": "bridge",
    }
    return {k: v for k, v in rec.items() if v not in (None, "")}


def grab(cdp):
    """只读 storage.user / loginData"""
    u, err = cdp.get_storage("user")
    if not isinstance(u, dict):
        raise RuntimeError("读取小程序存储失败：%s" % (err or "无数据"))
    d = u.get("loginData") if isinstance(u.get("loginData"), dict) else u
    td = d.get("token_data") or {}
    if not d.get("uid") or not (td.get("access_token") or d.get("token")):
        raise RuntimeError("存储里没有 uid / access_token，请先在小程序里登录")
    return _to_rec(d, td)


def renew(cdp, log=print):
    """wx.login 换新 token（会刷新服务端会话）"""
    try:
        cdp.b.wait_stable(quiet=1.5, timeout=25)
    except Exception:
        pass
    code = cdp.login_code()
    if not code:
        raise RuntimeError("拿不到 wx.login 的 code")
    log("    code = %s" % code)

    t0 = time.time()
    cli = CxlpClient(uid="0", token="0", school_id=464, term_id=4772)
    r = cli.post(EP["login_by_code"], {
        "app_key": APP_KEY, "code": code, "school_id": 464,
        "nickname": "", "avatar": "",
    })
    if not isinstance(r, dict) or r.get("status") != 1:
        raise RuntimeError("换取登录态失败：%s"
                           % json.dumps(r, ensure_ascii=False)[:200])
    d = r.get("data") or {}
    td = d.get("token_data") or {}
    uid = str(d.get("uid") or "")
    token = td.get("access_token") or ""
    if not uid or not token:
        raise RuntimeError("返回里没有 uid / access_token")
    log("    换取成功（%.2fs）uid=%s" % (time.time() - t0, uid))

    info = {}
    try:
        v = CxlpClient(uid=uid, token=token).user_info()
        if v.get("status") == 1:
            info = v.get("data") or {}
            log("    资料 %s / %s" % (info.get("name"), info.get("student_num")))
    except Exception as e:
        log("    资料获取异常：%s" % e)

    rec = _to_rec(info or {"uid": uid}, td)
    rec["uid"] = uid
    rec["token"] = token
    rec["src"] = "bridge-renew"
    return rec
