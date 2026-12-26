# -*- coding: utf-8 -*-
"""
stats.py —— 拉取个人信息与本学期跑步记录

    fetch(rec) -> {
        "profile": {name, student_num, academy_name, class_name, ...},
        "stats":   {total_num, total_distance, total_score_num, total_score_distance},
        "recent":  [{date, typeTxt, dis, status, used}, ...],
        "errors":  [...]
    }
"""
import time

from .protocol import CxlpClient


def _pick(d, keys):
    for k in keys:
        v = d.get(k)
        if v not in (None, ""):
            return v
    return ""


def _num(v):
    try:
        f = float(v)
        return int(f) if f.is_integer() else round(f, 2)
    except Exception:
        return v if v not in (None, "") else 0


def _fmt_date(v):
    """秒 / 毫秒时间戳 → 'YYYY-MM-DD HH:MM'"""
    if v is None or v == "":
        return ""
    try:
        n = float(v)
    except (TypeError, ValueError):
        return str(v)[:16]
    if n > 1e12:
        n /= 1000.0
    if n < 1e9:
        return str(v)[:16]
    return time.strftime("%Y-%m-%d %H:%M", time.localtime(int(n)))


def profile(rec):
    """个人资料"""
    c = CxlpClient.from_rec(rec)
    r = c.user_info()
    if not isinstance(r, dict) or r.get("status") != 1:
        return {}, (r or {}).get("info") or "获取资料失败"
    d = r.get("data") or {}
    return {
        "uid": str(_pick(d, ("uid",)) or rec.get("uid") or ""),
        "name": _pick(d, ("name", "real_name", "nickname")),
        "student_num": _pick(d, ("student_num", "number", "student_no")),
        "school_name": _pick(d, ("school_name", "school")),
        "academy_name": _pick(d, ("academy_name", "academy",
                                  "department_name", "college_name")),
        "class_name": _pick(d, ("class_name", "class", "grade_name")),
        "grade_name": _pick(d, ("grade_name", "grade")),
    }, ""


def records(rec, term_id=None, pages=1):
    """本学期统计 + 最近记录"""
    c = CxlpClient.from_rec(rec)
    out = {"stats": {}, "recent": []}
    seen = []
    for page in range(1, pages + 1):
        r = c.term_record(term_id=term_id, page=page)
        if not isinstance(r, dict) or r.get("status") != 1:
            return out, (r or {}).get("info") or "获取记录失败"
        d = r.get("data") or {}
        if page == 1:
            out["stats"] = {
                "total_num": _num(d.get("total_num")),
                "total_distance": _num(d.get("total_distance")),
                "total_score_num": _num(d.get("total_score_num")),
                "total_score_distance": _num(d.get("total_score_distance")),
            }
        lst = d.get("list") or []
        for x in lst:
            if not isinstance(x, dict):
                continue
            t = str(_pick(x, ("type",)) or "")
            seen.append({
                "date": _fmt_date(_pick(x, ("date", "start_time",
                                            "create_time", "run_date"))),
                "type": t,
                "typeTxt": _pick(x, ("typeTxt", "type_txt", "type_name"))
                           or {"1": "定向跑", "2": "自由跑"}.get(t, ""),
                "dis": _num(_pick(x, ("dis", "distance", "run_distance"))),
                "status": _pick(x, ("status", "record_status")),
                "used": _num(_pick(x, ("used", "use_time", "duration"))),
            })
        if len(lst) < 10:
            break
    out["recent"] = seen[:10]
    return out, ""


def fetch(rec, pages=1):
    p, e1 = profile(rec)
    r, e2 = records(rec, pages=pages)
    return {
        "profile": p,
        "stats": r.get("stats") or {},
        "recent": r.get("recent") or [],
        "errors": [e for e in (e1, e2) if e],
    }
