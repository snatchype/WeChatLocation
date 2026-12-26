# -*- coding: utf-8 -*-
"""
runner.py —— 执行一次完整跑步提交（纯本地，直连学校服务器）

流程
    1  对时        Run/getTimestampV278
    2  前置        Run2/beforeRunV260  → 跑区矩形 / 打卡数 / 标准距离
    3  时间窗      与上一条记录不重叠（重叠则缩短距离，窗口不足则报错）
    4  STS         WpIndex/getOssSts
    5  轨迹生成与提交
    6  提交        Run/stopRunV278（定向） 或 Run/stopFreeRunV220（自由）
    7  陀螺仪      Run2/gyroscope

对外只有 run_once(cfg, log) 一个入口，log 是单参数回调。
"""
import json
import random
import time
from datetime import datetime

from . import oss, track
from .protocol import CxlpClient, encrypt

DEFAULT_CLOCKS = [[26.038478, 119.192072], [26.038152, 119.191781]]


def _rand_cfg(mode, dist_km, cfg):
    """把未指定的参数补成随机值"""
    pace = cfg.get("pace")
    if pace is None:
        pace = random.uniform(330, 430) if cfg.get("rand", True) else 380.0

    distance_m = float(cfg.get("distance") or 0)
    if not distance_m:
        if cfg.get("rand", True):
            if mode == "directed":
                lo = max(2.02, dist_km)
                hi = max(lo + 0.05, min(2.96, lo + 0.35))
            else:
                lo, hi = 1.80, 2.80
            distance_m = random.uniform(lo, hi) * 1000.0
        else:
            distance_m = dist_km * 1000.0

    inset = cfg.get("inset")
    if inset is None:
        inset = random.uniform(12.0, 18.0) if cfg.get("rand", True) else 15.0
    corner = cfg.get("corner")
    if corner is None:
        corner = random.uniform(30.0, 38.0) if cfg.get("rand", True) else 34.0
    jitter = cfg.get("jitter")
    if jitter is None:
        jitter = random.uniform(1.2, 2.6) if cfg.get("rand", True) else 2.0
    wobble = random.uniform(0.06, 0.14) if cfg.get("rand", True) else 0.10
    start_frac = random.random() if cfg.get("rand", True) else 0.0
    pace_phase = random.uniform(0, 6.283185) if cfg.get("rand", True) else 0.0

    return {
        "pace": pace, "distance_m": distance_m, "inset": inset, "corner": corner,
        "jitter": jitter, "wobble": wobble, "start_frac": start_frac,
        "pace_phase": pace_phase, "cw": False,
    }


def last_end_time(c):
    """上一条记录结束时间，用于避免时间窗重叠"""
    try:
        r = c.term_record(page=1)
        lst = (r.get("data") or {}).get("list") or []
        if lst:
            return int(lst[0].get("end_time") or 0)
    except Exception:
        pass
    return 0


def run_once(rec, cfg=None, log=print, cancel=None):
    """
    rec  : 账号记录 {uid, token, school_id, term_id, student_num, card_id}
    cfg  : {mode, distance, pace, rand, no_gyr, model, seed}
    log  : 单参数回调，用于把过程写到界面
    cancel: 可选，返回 True 时中止

    返回 {ok, record_id, status, reason, distance, used}
    """
    cfg = dict(cfg or {})
    mode = "free" if cfg.get("mode") == "free" else "directed"
    if cfg.get("seed") is not None:
        random.seed(int(cfg["seed"]))
    model = str(cfg.get("model") or "RMX3366")

    def out(msg):
        try:
            log(msg)
        except Exception:
            pass

    def stopped():
        return bool(cancel and cancel())

    c = CxlpClient.from_rec(rec)

    # ---- 1 对时 ----
    r = c.get_timestamp()
    if r.get("status") != 1:
        return {"ok": False, "reason": "对时失败：%s"
                % (json.dumps(r, ensure_ascii=False)[:160])}
    srv = int((r.get("data") or {}).get("timestamp") or time.time())
    out("[1] 对时 OK  服务器时间 %d" % srv)

    # ---- 2 前置 ----
    b = c.before_run()
    if b.get("status") != 1:
        return {"ok": False, "reason": "前置校验失败：%s"
                % (json.dumps(b, ensure_ascii=False)[:200])}
    bd = b.get("data") or {}
    zone_id = bd.get("run_zone_id")
    zone_name = bd.get("run_zone_name") or ""
    rect = bd.get("run_zone_latlng") or []
    log_num_need = int(bd.get("run_log_num") or 2)
    dist_km = float(bd.get("run_distance") or 2.34)
    game_id = str(bd.get("game_id") or zone_id)
    out("[2] 跑区 %s / %s  需打卡 %d 个  标准 %.2f km"
        % (zone_id, zone_name, log_num_need, dist_km))

    # ---- 3 参数与时间窗 ----
    p = _rand_cfg(mode, dist_km, cfg)
    out("[3] 目标 %.2f km  配速 %d′%02d″/km"
        % (p["distance_m"] / 1000.0, int(p["pace"]) // 60, int(p["pace"]) % 60))

    prev_end = last_end_time(c)
    used = int(p["distance_m"] / (1000.0 / p["pace"]))
    end_t = srv
    start_t = end_t - used
    gap = int(cfg.get("gap") or 90)
    custom_start = None
    if cfg.get("start_time") not in (None, ""):
        try:
            custom_start = int(float(cfg.get("start_time")))
        except (TypeError, ValueError):
            return {"ok": False, "reason": "指定开始时间格式错误"}
        if custom_start <= 0:
            return {"ok": False, "reason": "指定开始时间无效"}

    if custom_start is not None:
        if prev_end and custom_start <= prev_end + gap:
            prev_txt = datetime.fromtimestamp(prev_end).strftime("%Y-%m-%d %H:%M:%S")
            next_txt = datetime.fromtimestamp(prev_end + gap).strftime("%Y-%m-%d %H:%M:%S")
            if custom_start <= prev_end:
                return {"ok": False,
                        "reason": "指定开始时间早于上一条记录结束时间 %s，无法把新记录补到已有记录之前；"
                                  "请把开始时间改到 %s 之后。" % (prev_txt, next_txt)}
            return {"ok": False,
                    "reason": "指定开始时间与上一条记录间隔不足 %d 秒（上一条结束于 %s），"
                              "请把开始时间改到 %s 之后。" % (gap, prev_txt, next_txt)}
        start_t = custom_start
        end_t = start_t + used
        out("[3a] 指定开始时间 %s，结束时间 %s"
            % (datetime.fromtimestamp(start_t).strftime("%Y-%m-%d %H:%M:%S"),
               datetime.fromtimestamp(end_t).strftime("%Y-%m-%d %H:%M:%S")))
    elif prev_end and start_t <= prev_end + gap:
        avail = end_t - (prev_end + gap)
        if avail < 120:
            return {"ok": False,
                    "reason": "距上次跑步太近，还需等待约 %d 秒"
                              % max(0, prev_end + gap - start_t)}
        p["distance_m"] = avail * (1000.0 / p["pace"])
        used = int(p["distance_m"] / (1000.0 / p["pace"]))
        start_t = end_t - used
        out("[3b] 时间窗不足，距离调整为 %.2f km" % (p["distance_m"] / 1000.0))

    if stopped():
        return {"ok": False, "reason": "已取消"}

    # ---- 4 STS ----
    sts = c.oss_sts()
    if not sts.get("AccessKeyId"):
        return {"ok": False, "reason": "获取存储凭证失败"}
    out("[4] 存储凭证 OK")

    # ---- 5 轨迹 ----
    clocks = cfg.get("clocks") or DEFAULT_CLOCKS
    clocks = [[float(a), float(b)] for a, b in clocks]
    if cfg.get("rand", True) and not cfg.get("clocks"):
        j = 0.00007
        clocks = [[la + random.uniform(-j, j), ln + random.uniform(-j, j)]
                  for la, ln in clocks]

    if mode == "directed":
        if not rect:
            return {"ok": False, "reason": "跑区数据缺失，无法定向跑"}
        pts = track.gen_route(rect, clocks, p["distance_m"], p["pace"], start_t,
                              p["inset"], 2.0, p["corner"], p["cw"],
                              p["jitter"], p["wobble"], p["start_frac"])
    else:
        if rect:
            pts = track.gen_loop(rect, p["distance_m"], p["pace"], start_t,
                                 p["inset"], 2.0, 0.88, p["corner"], p["cw"],
                                 p["jitter"], p["wobble"], p["start_frac"],
                                 p["pace_phase"])
        else:
            return {"ok": False, "reason": "跑区数据缺失"}

    arr = track.to_array(pts, p["pace"])
    real_m = arr[-1][4]
    used = pts[-1]["ts"] - pts[0]["ts"]
    end_t = pts[-1]["ts"]
    start_t = pts[0]["ts"]
    out("[5] 轨迹 %d 点  实测 %.0f m  用时 %d s" % (len(arr), real_m, used))

    file_data = track.to_real(pts)
    body = encrypt(json.dumps(file_data, ensure_ascii=False,
                              separators=(",", ":")))
    date = datetime.fromtimestamp(end_t).strftime("%Y-%m-%d")
    key_run = track.oss_key("run_record", random.randint(100, 999), date,
                            int(time.time() * 1000), random.randint(10, 99))

    code = oss.put_object(key_run, body.encode(), sts)
    out("[6] 提交轨迹 %s" % ("成功" if code == 200 else "失败 HTTP %s" % code))
    if code != 200:
        return {"ok": False, "reason": "轨迹提交失败 HTTP %s" % code}
    record_file = key_run.replace("Public/Upload/file/", "")

    if stopped():
        return {"ok": False, "reason": "已取消"}

    # ---- 6 提交 ----
    clocks_payload = []
    if mode == "directed":
        c.set_run_zone(zone_id)
        for i, (la, ln) in enumerate(clocks[:log_num_need]):
            idx = track.nearest_index(pts, la, ln)
            clocks_payload.append({
                "latitude": round(la, 6),
                "longitude": round(ln, 6),
                "point_id": str(19 + i),
                "time": pts[idx]["ts"],
                "longtitude": round(ln, 6),
            })
        payload = {
            "term_id": 1,
            "game_id": game_id,
            "start_time": start_t,
            "end_time": end_t,
            "used_time": used,
            "distance": round(real_m / 1000.0, 2),
            "log_data": json.dumps(clocks_payload, ensure_ascii=False,
                                   separators=(",", ":")),
            "file_img": "",
            "record_img": "",
            "record_file": record_file,
            "is_running_area_valid": 1,
            "mobileDeviceId": 1,
            "mobileModel": model,
            "mobileOsVersion": 1,
            "step_info": json.dumps({"interval": 60, "list": [2] + [0] * 10},
                                    separators=(",", ":")),
            "step_num": 2,
            "type": "1",
        }
        sr = c.stop_run(payload)
    else:
        payload = {
            "game_id": "4",
            "start_time": start_t,
            "end_time": end_t,
            "distance": round(real_m / 1000.0, 2),
            "record_img": "",
            "log_data": "",
            "file_img": "",
            "is_running_area_valid": 1,
            "mobileDeviceId": 1,
            "mobileModel": model,
            "mobileOsVersion": 1,
            "step_info": json.dumps({"interval": 60, "list": [0] * 11},
                                    separators=(",", ":")),
            "step_num": 0,
            "used_time": used,
            "record_file": record_file,
        }
        sr = c.stop_free_run(payload)

    if sr.get("status") != 1:
        return {"ok": False, "reason": "提交失败：%s"
                % (sr.get("info") or json.dumps(sr, ensure_ascii=False)[:180])}
    d = sr.get("data") or {}
    rid = d.get("record_id")
    status = d.get("record_status")
    reason = d.get("record_failed_reason") or ""
    out("[7] 提交成功  记录号 %s  状态 %s%s"
        % (rid, status, ("  " + reason) if reason else ""))

    # ---- 7 陀螺仪 ----
    if not cfg.get("no_gyr", True) and rid:
        gkey = track.oss_key("run_gyroscope", random.randint(100, 999), date,
                             int(time.time() * 1000), random.randint(10, 99))
        gcode = oss.put_object(gkey, json.dumps(track.build_gyr(60, start_t)).encode(), sts)
        if gcode == 200:
            g = c.gyroscope(rid, gkey)
            out("[8] 陀螺仪 %s" % ("OK" if g.get("status") == 1 else "异常"))
        else:
            out("[8] 陀螺仪提交失败 HTTP %s" % gcode)

    return {"ok": True, "record_id": rid, "status": status, "reason": reason,
            "distance": round(real_m / 1000.0, 2), "used": used,
            "mode": mode}
