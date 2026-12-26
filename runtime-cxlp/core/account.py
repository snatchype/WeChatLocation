# -*- coding: utf-8 -*-
"""
account.py —— 账号记录与本地存储

存储位置：程序目录下 accounts.json（明文，便于用户自行备份与检查）
记录字段：uid / token / school_id / term_id / student_num / card_id / name

登录态来源（用户自己提供，程序不做任何注入或抓取）
    ① 粘贴小程序 storage 里的 loginData（整段 JSON）
    ② 手动填 uid + token
"""
import json
import os
import sys
import time

def _root():
    if getattr(sys, "frozen", False):
        return os.path.dirname(sys.executable)
    return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


ROOT = _root()
ACCOUNTS = os.path.join(ROOT, "accounts.json")


def load():
    """读取账号记录，没有则返回 None"""
    if not os.path.isfile(ACCOUNTS):
        return None
    try:
        with open(ACCOUNTS, encoding="utf-8") as f:
            d = json.load(f)
        if isinstance(d, dict) and d.get("accounts"):
            return d["accounts"][0]
        if isinstance(d, dict) and d.get("uid"):
            return d
    except Exception:
        pass
    return None


def save(rec):
    """保存账号记录（单账号：覆盖写入）"""
    os.makedirs(os.path.dirname(ACCOUNTS) or ".", exist_ok=True)
    payload = {"_comment": "本机账号登录态，请勿外传", "accounts": [rec]}
    tmp = ACCOUNTS + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(payload, f, ensure_ascii=False, indent=2)
    os.replace(tmp, ACCOUNTS)
    return ACCOUNTS


def clear():
    try:
        os.remove(ACCOUNTS)
    except Exception:
        pass


def _dig(d, *keys):
    """在多层 dict 里找第一个命中的键"""
    if not isinstance(d, dict):
        return None
    for k in keys:
        v = d.get(k)
        if v not in (None, ""):
            return v
    for v in d.values():
        if isinstance(v, dict):
            got = _dig(v, *keys)
            if got not in (None, ""):
                return got
    return None


def parse_login_data(text):
    """
    解析用户粘贴的内容，返回账号记录。
    兼容三种形态：
      1. {"loginData": {...}}                  storage.user 原样
      2. {"uid":..., "token_data":{...}}       loginData 本体
      3. {"uid":..., "token": "..."}           自己整理的简版
    """
    text = (text or "").strip()
    if not text:
        raise ValueError("内容为空")
    try:
        d = json.loads(text)
    except Exception as e:
        raise ValueError("不是合法 JSON：%s" % e)
    if not isinstance(d, dict):
        raise ValueError("JSON 顶层不是对象")

    # 剥掉外层
    body = d
    if isinstance(d.get("loginData"), dict):
        body = d["loginData"]
    elif isinstance(d.get("data"), dict) and _dig(d["data"], "uid"):
        body = d["data"]

    uid = _dig(body, "uid")
    td = body.get("token_data") if isinstance(body.get("token_data"), dict) else {}
    token = (td.get("access_token") or _dig(body, "access_token", "token")
             or _dig(d, "access_token", "token"))
    if not uid:
        raise ValueError("没找到 uid")
    if not token:
        raise ValueError("没找到 access_token / token")

    sn = str(_dig(body, "student_num", "number", "student_no") or "")
    rec = {
        "uid": str(uid),
        "token": str(token),
        "school_id": int(_dig(body, "school_id") or 464),
        "term_id": int(_dig(body, "term_id") or 0),
        "student_num": sn,
        "card_id": str(_dig(body, "card_id") or sn),
        "name": str(_dig(body, "name", "real_name", "nickname") or ""),
        "saved_at": int(time.time()),
    }
    return {k: v for k, v in rec.items() if v not in (None, "")}


def from_manual(uid, token, student_num="", school_id=464, term_id=0, name=""):
    """手动填 uid + token"""
    uid, token = str(uid or "").strip(), str(token or "").strip()
    if not uid or not token:
        raise ValueError("uid 和 token 都必须填")
    sn = str(student_num or "").strip()
    rec = {
        "uid": uid, "token": token,
        "school_id": int(school_id or 464),
        "term_id": int(term_id or 0),
        "student_num": sn, "card_id": sn,
        "name": str(name or "").strip(),
        "saved_at": int(time.time()),
    }
    return {k: v for k, v in rec.items() if v not in (None, "")}


def verify(rec):
    """
    验活：打 UserInfo。
    成功会顺带补齐姓名/学号/学院，返回 (ok, 消息, 补全后的记录)
    """
    from .protocol import CxlpClient
    rec = dict(rec)
    try:
        c = CxlpClient.from_rec(rec)
        r = c.user_info()
    except Exception as e:
        return False, "网络异常：%s" % e, rec
    if not isinstance(r, dict) or r.get("status") != 1:
        return False, "登录态无效：%s" % (r.get("info") or r.get("_http") or "未知"), rec
    d = r.get("data") or {}
    for src, dst in (("name", "name"), ("student_num", "student_num"),
                     ("card_id", "card_id"), ("school_id", "school_id")):
        v = d.get(src)
        if v not in (None, ""):
            rec[dst] = v if dst != "school_id" else int(v)
    if rec.get("student_num") and not rec.get("card_id"):
        rec["card_id"] = rec["student_num"]
    return True, "有效：%s / %s" % (rec.get("name") or "?", rec.get("student_num") or "?"), rec
