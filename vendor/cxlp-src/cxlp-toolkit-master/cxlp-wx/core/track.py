# -*- coding: utf-8 -*-
"""
track.py —— 轨迹生成与序列化（纯计算，无网络、无 IO）

两种形态
    gen_route  定向跑：先依次穿过打卡点，再上跑道绕圈补足距离
    gen_loop   自由跑：直接在跑区内绕圈

跑道几何是「四角圆弧 + 内缩」，比直角矩形真实。GPS 误差用 AR(1) 模拟，
速度带每圈正弦起伏，采样间隔 2 秒。
"""
import math
import random

M_LAT = 111320.0


def m_lng(lat):
    return M_LAT * math.cos(math.radians(lat))


def hav_m(lat1, lng1, lat2, lng2):
    """球面距离（米），复刻前端 util.calcDistance 的取整规则"""
    p1, p2 = math.radians(lat1), math.radians(lat2)
    dp = p1 - p2
    dl = math.radians(lng1) - math.radians(lng2)
    h = math.sin(dp / 2) ** 2 + math.cos(p1) * math.cos(p2) * math.sin(dl / 2) ** 2
    d = 2 * math.asin(math.sqrt(h)) * 6378.137
    d = round(d, 4)
    return round(d * 1000, 1) or 0.0


def fmt_pace(sec_per_km):
    s = int(round(sec_per_km))
    m, sec = divmod(s, 60)
    return f"{m:02d}′{sec:02d}″"


def _num(v):
    if v == int(v):
        return str(int(v))
    return f"{v:.1f}"


def _rounded_rect(la0, ln0, la1, ln1, r_m, cw=True, seg_m=2.0):
    """四角带圆弧的跑道（局部平面米坐标，原点在矩形中心）"""
    lat_c = (la0 + la1) / 2.0
    lng_c = (ln0 + ln1) / 2.0
    my = M_LAT
    mx = m_lng(lat_c)
    W = max(1.0, (ln1 - ln0) * mx)
    H = max(1.0, (la1 - la0) * my)
    r = max(0.5, min(r_m, W / 2 - 0.5, H / 2 - 0.5))
    cx, cy = W / 2 - r, H / 2 - r
    pts = []

    def line(x0, y0, x1, y1):
        n = max(1, int(math.hypot(x1 - x0, y1 - y0) / seg_m))
        for k in range(n + 1):
            pts.append((x0 + (x1 - x0) * k / n, y0 + (y1 - y0) * k / n))

    def arc(ox, oy, a0, a1):
        n = max(2, int(abs(a1 - a0) * r / seg_m))
        for k in range(n + 1):
            ang = a0 + (a1 - a0) * k / n
            pts.append((ox + r * math.cos(ang), oy + r * math.sin(ang)))

    line(-cx, -H / 2, cx, -H / 2)
    arc(cx, -cy, -math.pi / 2, 0.0)
    line(W / 2, -cy, W / 2, cy)
    arc(cx, cy, 0.0, math.pi / 2)
    line(cx, H / 2, -cx, H / 2)
    arc(-cx, cy, math.pi / 2, math.pi)
    line(-W / 2, cy, -W / 2, -cy)
    arc(-cx, -cy, math.pi, math.pi * 1.5)

    if not cw:
        pts.reverse()
    return [(lat_c + y / my, lng_c + x / mx) for x, y in pts]


def _loop_geom(rect, inset_m, corner_r, cw):
    """内缩后的闭合跑道，返回 (path, segs, total, cum)"""
    pts = [(float(p.split(",")[1]), float(p.split(",")[0])) for p in rect]
    lats = [p[0] for p in pts]
    lngs = [p[1] for p in pts]
    la0, la1 = min(lats), max(lats)
    ln0, ln1 = min(lngs), max(lngs)
    mx = m_lng((la0 + la1) / 2.0)
    inset = min(inset_m, (la1 - la0) * M_LAT * 0.35, (ln1 - ln0) * mx * 0.35)
    la0 += inset / M_LAT
    la1 -= inset / M_LAT
    ln0 += inset / mx
    ln1 -= inset / mx
    path = _rounded_rect(la0, ln0, la1, ln1, corner_r, cw)

    segs, cum, total = [], [0.0], 0.0
    for i in range(len(path)):
        p0, p1 = path[i], path[(i + 1) % len(path)]
        dy = (p1[0] - p0[0]) * M_LAT
        dx = (p1[1] - p0[1]) * m_lng(p0[0])
        d = math.hypot(dx, dy)
        if d <= 1e-9:
            continue
        segs.append((p0, p1, d, dy, dx))
        total += d
        cum.append(total)
    return path, segs, total, cum


def _point_at(segs, cum, total, s):
    import bisect
    s = s % total
    i = bisect.bisect_right(cum, s) - 1
    i = max(0, min(i, len(segs) - 1))
    p0, p1, d, _, _ = segs[i]
    k = (s - cum[i]) / d if d else 0.0
    return (p0[0] + (p1[0] - p0[0]) * k, p0[1] + (p1[1] - p0[1]) * k)


def gen_loop(rect, distance_m, pace_s_per_km, t_start, inset_m=15.0, step_s=2.0,
             ar=0.88, corner_r=34.0, cw=True, jitter_m=2.0, wobble=0.10,
             start_frac=0.0, pace_phase=0.0):
    """沿跑道绕圈跑满 distance_m"""
    path, segs, total, cum = _loop_geom(rect, inset_m, corner_r, cw)
    speed = 1000.0 / pace_s_per_km
    step_m = speed * step_s
    sigma = jitter_m * math.sqrt(max(1e-6, 1 - ar * ar))
    ex = ey = 0.0
    pts = []
    s = (start_frac % 1.0) * total
    acc = 0.0
    t = t_start
    while acc < distance_m:
        lat, lng = _point_at(segs, cum, total, s)
        ex = ar * ex + random.gauss(0, sigma)
        ey = ar * ey + random.gauss(0, sigma)
        lap = 1.0 + wobble * math.sin(2 * math.pi * (s / total) + pace_phase)
        v = speed * lap * random.uniform(0.94, 1.06)
        pts.append({
            "lat": round(lat + ey / M_LAT, 6),
            "lng": round(lng + ex / m_lng(lat), 6),
            "ts": t,
            "speed": round(max(0.6, v), 2),
        })
        s += step_m * lap
        acc += step_m * lap
        t += int(step_s)
    return pts


def _step_toward(cur, tgt, step_m):
    dlat = (tgt[0] - cur[0]) * M_LAT
    dlng = (tgt[1] - cur[1]) * m_lng(cur[0])
    d = math.hypot(dlat, dlng)
    if d < 1e-6:
        return cur, 0.0
    k = min(1.0, step_m / d)
    return [cur[0] + (tgt[0] - cur[0]) * k, cur[1] + (tgt[1] - cur[1]) * k], d


def gen_route(rect, clocks, distance_m, pace_s_per_km, t_start, inset_m=15.0,
              step_s=2.0, corner_r=34.0, cw=True, jitter_m=2.0, wobble=0.10,
              start_frac=0.0):
    """先依次穿过打卡点（起点就在第一个打卡点），再上跑道绕圈补距离"""
    speed = 1000.0 / pace_s_per_km
    step_m = speed * step_s
    sigma = jitter_m * math.sqrt(1 - 0.88 * 0.88)
    ex = ey = 0.0
    pts, t, acc = [], t_start, 0.0

    cur = [clocks[0][0], clocks[0][1]]
    pts.append({"lat": round(cur[0], 6), "lng": round(cur[1], 6),
                "ts": t, "speed": round(speed, 2)})
    t += int(step_s)

    for (la, ln) in clocks:
        for _ in range(400):
            d = math.hypot((la - cur[0]) * M_LAT, (ln - cur[1]) * m_lng(cur[0]))
            if d < 0.8:
                break
            cur, _ = _step_toward(cur, (la, ln), step_m)
            acc += step_m
            ex = 0.88 * ex + random.gauss(0, sigma)
            ey = 0.88 * ey + random.gauss(0, sigma)
            pts.append({"lat": round(cur[0] + ey / M_LAT, 6),
                        "lng": round(cur[1] + ex / m_lng(cur[0]), 6),
                        "ts": t, "speed": round(speed * random.uniform(0.95, 1.05), 2)})
            t += int(step_s)

    path, segs, total, cum = _loop_geom(rect, inset_m, corner_r, cw)
    s0 = (start_frac % 1.0) * total
    jump = _point_at(segs, cum, total, s0)
    for _ in range(300):
        d = math.hypot((jump[0] - cur[0]) * M_LAT, (jump[1] - cur[1]) * m_lng(cur[0]))
        if d < 0.8:
            break
        cur, _ = _step_toward(cur, jump, step_m)
        acc += step_m
        pts.append({"lat": round(cur[0], 6), "lng": round(cur[1], 6),
                    "ts": t, "speed": round(speed * random.uniform(0.95, 1.05), 2)})
        t += int(step_s)

    left = max(distance_m - acc, 200)
    loop = gen_loop(rect, left, pace_s_per_km, t, inset_m, step_s, 0.88,
                    corner_r, cw, jitter_m, wobble, s0 / total if total else 0.0)
    pts.extend(loop)
    return pts


def to_array(pts, pace_s_per_km):
    """9 位数字数组（调试用格式）"""
    arr, acc, last = [], 0.0, pts[0]
    for i, p in enumerate(pts):
        if i:
            dy = (p["lat"] - last["lat"]) * M_LAT
            dx = (p["lng"] - last["lng"]) * m_lng(p["lat"])
            acc += math.hypot(dx, dy)
        last = p
        arr.append([
            p["lat"], p["lng"], p["speed"], None, int(acc),
            int(round(1000.0 / p["speed"])) if p.get("speed") else pace_s_per_km,
            None, None, None,
        ])
    return arr


def to_real(pts, lose_at=()):
    """
    小程序真实提交格式（点对象数组）

        a 纬度   o 经度   s 速度 m/s   p 暂停   b 累计公里
        c 配速 'MM′SS″'（每满 100m 一次）   d "{毫秒} {距上点米}_{间隔秒}"
        e 恒 null（丢）   l 丢星=1
    """
    out = []
    cum = 0.0
    block_m = 0.0
    block_t = 0
    prev = None
    for i, p in enumerate(pts):
        ms = int(p["ts"] * 1000) + random.randint(0, 400)
        if prev is None:
            dis, sec = 0.0, 0
        else:
            dis = hav_m(prev["lat"], prev["lng"], p["lat"], p["lng"])
            sec = max(1, int(round(p["ts"] - prev["ts"])))
        cum += dis
        block_m += dis
        block_t += sec

        o = {"a": round(p["lat"], 6), "o": round(p["lng"], 6)}
        if sec and dis:
            o["s"] = round(dis / sec, 2)
        km = int(cum / 1000.0)
        if km:
            o["b"] = km
        if block_m >= 100:
            o["c"] = fmt_pace(block_t * 1000.0 / block_m)
            while block_m >= 100:
                block_m -= 100
            block_t = 0
        o["d"] = f"{ms} {_num(dis)}_{sec}"
        if i in lose_at:
            o["l"] = 1
        out.append(o)
        prev = p
    return out


def nearest_index(pts, lat, lng):
    best, bi = 1e18, 0
    for i, p in enumerate(pts):
        d = (p["lat"] - lat) ** 2 + (p["lng"] - lng) ** 2
        if d < best:
            best, bi = d, i
    return bi


def build_gyr(n, t_start):
    """陀螺仪样本序列"""
    out = []
    for i in range(n):
        out.append({
            "t": int(t_start * 1000 + i * 1000),
            "x": round(random.uniform(-0.8, 0.8), 4),
            "y": round(random.uniform(-0.8, 0.8), 4),
            "z": round(random.uniform(-0.8, 0.8), 4),
            "ax": round(random.uniform(-1.2, 1.2), 4),
            "ay": round(random.uniform(-1.2, 1.2), 4),
            "az": round(random.uniform(9.4, 10.2), 4),
        })
    return out


def oss_key(kind, seg, date, ms, rand):
    return f"Public/Upload/file/{kind}/{seg}/{date}/{ms}-{rand}.txt"
