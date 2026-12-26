# -*- coding: utf-8 -*-
"""
protocol.py —— 步道乐跑（福建理工定制版）HTTP 协议实现

请求构造
    baseQuery = {uid, token, school_id, term_id, course_id, class_id,
                 student_num, card_id}
    n = {...baseQuery, timestamp, version:1, nonce, ostype:5, ...payload}
    sign = MD5( Σ(sorted(key + value)) + SIGN_SALT )
    body = {ostype: 5, data: Base64(AES-128-CBC-PKCS7(JSON(n)))}
    Content-Type: application/x-www-form-urlencoded

响应
    data 是字符串      → JSON.parse(Decrypt(data))
    status == 1        → JSON.parse(Decrypt(data.data))

所有常量与路径来自对小程序包的静态分析，仅用于本人账号的自动化操作。
"""
import base64
import hashlib
import json
import random
import time
from typing import Any

import requests
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes

BASE = "https://cxlp.fjut.edu.cn"
APP_KEY = "wx1b7a84c10639ca51"

AES_KEY = b"Wet2C8d34f62ndi3"
AES_IV = b"K6iv85jBD8jgf32D"
SIGN_SALT = "rDJiNB9j7vD2"

UA = ("Mozilla/5.0 (Linux; Android 14; RMX3366 Build/UKQ1.230924.001; wv) "
      "AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/116.0.0.0 "
      "Mobile Safari/537.36 MicroMessenger/8.0.76.2600(0x28004C34) "
      "WeChat/arm64 Weixin NetType/WIFI Language/zh_CN ABI/arm64 MiniProgramEnv/android")

EP = {
    "get_school_info": "/v3/api.php/WpLogin/getSchoolInfo",
    "login_by_code":   "/v3/api.php/WpLogin/loginByCode",
    "login_auth":      "/v3/api.php/WpLogin/loginAuth",
    "user_info":       "/v3/api.php/WpLogin/UserInfo",
    "index":           "/v3/api.php/WpIndex/index",
    "oss_sts":         "/v3/api.php/WpIndex/getOssSts",
    "timestamp":       "/v3/api.php/Run/getTimestampV278",
    "set_run_zone":    "/v3/api.php/Run/setRunZone",
    "stop_run":        "/v3/api.php/Run/stopRunV278",
    "stop_free_run":   "/v3/api.php/Run/stopFreeRunV220",
    "record_detail":   "/v3/api.php/Run/recordDetailV270",
    "before_run":      "/v3/api.php/Run2/beforeRunV260",
    "gyroscope":       "/v3/api.php/Run2/gyroscope",
    "run_record":      "/v3/api.php/Run2/allRecordList",
    "capture_status":  "/v3/api.php/Run2/getCaptureStatus",
    "vena_point":      "/v3/api.php/Run2/getStudentVenaPoint",
    "vena_point_info": "/v3/api.php/Run2/getVenaPointInfo",
    "rule_running":    "/v3/api.php/Rule/running",
    "run_rank":        "/v3/api.php/RunActivity/rank",
    "term_record":     "/v3/api.php/WpRun/getTermRunRecord",
}


def _pkcs7_pad(b: bytes) -> bytes:
    n = 16 - len(b) % 16
    return b + bytes([n]) * n


def _pkcs7_unpad(b: bytes) -> bytes:
    n = b[-1]
    return b[:-n] if 1 <= n <= 16 else b


def encrypt(plain: str) -> str:
    data = _pkcs7_pad(plain.encode("utf-8"))
    enc = Cipher(algorithms.AES(AES_KEY), modes.CBC(AES_IV)).encryptor()
    return base64.b64encode(enc.update(data) + enc.finalize()).decode()


def decrypt(b64: str) -> str:
    raw = base64.b64decode(b64)
    dec = Cipher(algorithms.AES(AES_KEY), modes.CBC(AES_IV)).decryptor()
    return _pkcs7_unpad(dec.update(raw) + dec.finalize()).decode("utf-8", "replace")


def js_str(v: Any) -> str:
    """模拟 JS 的 '' + value，签名依赖这个语义"""
    if v is None:
        return "null"
    if v is True:
        return "true"
    if v is False:
        return "false"
    if isinstance(v, float):
        if v.is_integer():
            return str(int(v))
        return repr(v)
    if isinstance(v, list):
        return ",".join(js_str(x) for x in v)
    if isinstance(v, dict):
        return "[object Object]"
    return str(v)


def sign_md5(params: dict, salt: str = SIGN_SALT) -> str:
    s = "".join(k + js_str(params[k]) for k in sorted(params.keys()))
    return hashlib.md5((s + salt).encode("utf-8")).hexdigest()


def random6() -> str:
    return str(random.randint(100000, 999999))


class CxlpClient:
    def __init__(self, uid="", token="", school_id=464, term_id=4772,
                 student_num="", card_id="", proxy="", timeout=20):
        self.s = requests.Session()
        if proxy:
            self.s.proxies = {"http": proxy, "https": proxy}
        self.timeout = timeout
        self.base_query = {
            "uid": uid,
            "token": token,
            "school_id": school_id,
            "term_id": term_id,
            "course_id": 0,
            "class_id": 0,
            "student_num": student_num,
            "card_id": card_id or student_num,
        }

    @classmethod
    def from_rec(cls, rec, proxy="", timeout=20):
        """从账号记录构造"""
        return cls(uid=str(rec.get("uid") or ""),
                   token=rec.get("token") or "",
                   school_id=rec.get("school_id") or 464,
                   term_id=rec.get("term_id") or 4772,
                   student_num=str(rec.get("student_num") or ""),
                   card_id=str(rec.get("card_id") or rec.get("student_num") or ""),
                   proxy=proxy, timeout=timeout)

    def build_body(self, payload: dict | None = None, sign_skip=()) -> dict:
        bq = dict(self.base_query)
        if bq.get("uid") in (None, ""):
            bq["uid"] = "0"
        if bq.get("token") in (None, ""):
            bq["token"] = "0"
        bq = {k: v for k, v in bq.items() if v is not None}
        n = dict(bq)
        n.setdefault("course_id", 0)
        n.setdefault("class_id", 0)
        # 前端是 Date.parse(new Date())/1000，固定 3 位小数
        n["timestamp"] = int(time.time() * 1000) / 1000
        n["version"] = 1
        n["nonce"] = random6()
        n["ostype"] = 5
        if payload:
            n.update(payload)
        if sign_skip:
            sub = {k: v for k, v in n.items() if k not in sign_skip}
            n["sign"] = sign_md5(sub)
        else:
            n["sign"] = sign_md5(n)
        return {"ostype": 5,
                "data": encrypt(json.dumps(n, ensure_ascii=False,
                                           separators=(",", ":")))}

    def post(self, path: str, payload: dict | None = None, raw=False, sign_skip=()):
        body = self.build_body(payload, sign_skip)
        r = self.s.post(
            BASE + path,
            data=body,
            headers={
                "User-Agent": UA,
                "Content-Type": "application/x-www-form-urlencoded",
                "Referer": f"https://servicewechat.com/{APP_KEY}/13/page-frame.html",
            },
            timeout=self.timeout,
        )
        if raw:
            return r
        return self.parse(r)

    @staticmethod
    def parse(r):
        try:
            j = r.json()
        except Exception:
            return {"_http": r.status_code, "_raw": r.text[:400]}
        if isinstance(j, str):
            try:
                return json.loads(decrypt(j))
            except Exception:
                return {"_undecryptable": j[:200]}
        if isinstance(j, dict):
            if j.get("status") == 1 and isinstance(j.get("data"), str) and j["data"]:
                try:
                    j["data"] = json.loads(decrypt(j["data"]))
                except Exception:
                    pass
            j["_http"] = r.status_code
            return j
        return j

    # ---- 业务接口 ----
    def get_timestamp(self):
        return self.post(EP["timestamp"])

    def get_school_info(self):
        return self.post(EP["get_school_info"])

    def user_info(self):
        return self.post(EP["user_info"], {})

    def login_by_code(self, code, school_id=464, nickname="", avatar=""):
        return self.post(EP["login_by_code"], {
            "app_key": APP_KEY, "code": code, "school_id": school_id,
            "nickname": nickname, "avatar": avatar,
        })

    def before_run(self):
        return self.post(EP["before_run"], {})

    def set_run_zone(self, run_zone_id, **kw):
        p = {"run_zone_id": run_zone_id}
        p.update(kw)
        return self.post(EP["set_run_zone"], p)

    def stop_run(self, payload: dict):
        return self.post(EP["stop_run"], payload)

    def stop_free_run(self, payload: dict):
        return self.post(EP["stop_free_run"], payload)

    def record_detail(self, record_id):
        return self.post(EP["record_detail"], {"record_id": record_id})

    def gyroscope(self, record_id, gyroscope_file):
        return self.post(EP["gyroscope"], {
            "record_id": record_id, "gyroscope_file": gyroscope_file,
        })

    def oss_sts(self):
        return (self.post(EP["oss_sts"], {}) or {}).get("data") or {}

    def term_record(self, term_id=None, page=1):
        tid = term_id or self.base_query.get("term_id") or 4772
        return self.post(EP["term_record"], {"term_id": tid, "page": page})
