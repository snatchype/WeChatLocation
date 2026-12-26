# -*- coding: utf-8 -*-
"""
oss.py —— 阿里云 OSS V1 签名（STS 临时凭证）

小程序提交轨迹的方式：getOssSts 拿临时凭证 → PUT 到
https://<bucket>.oss-cn-hangzhou.aliyuncs.com/<key>。STS 策略只给 PutObject。

StringToSign =
    VERB \n Content-MD5 \n Content-Type \n Date \n
    x-oss-security-token:<token>\n
    /<bucket>/<key>
Authorization: OSS <AccessKeyId>:base64(hmac-sha1(AccessKeySecret, StringToSign))
"""
import base64
import hashlib
import hmac
from email.utils import formatdate

import requests

ENDPOINT = "oss-cn-hangzhou.aliyuncs.com"


def _sign(verb: str, key: str, content_type: str, date: str, sts: dict) -> str:
    bucket = sts["bucket"]
    canon_headers = "x-oss-security-token:" + sts["SecurityToken"] + "\n"
    s2s = (verb + "\n" + "\n" + content_type + "\n" + date + "\n"
           + canon_headers + "/" + bucket + "/" + key)
    return base64.b64encode(
        hmac.new(sts["AccessKeySecret"].encode(), s2s.encode(), hashlib.sha1).digest()
    ).decode()


def put_object(key: str, data: bytes, sts: dict, content_type: str = "text/plain",
               timeout: int = 30) -> int:
    """返回 HTTP 状态码，200 即成功"""
    key = key.lstrip("/")
    date = formatdate(usegmt=True)
    sig = _sign("PUT", key, content_type, date, sts)
    url = f"https://{sts['bucket']}.{ENDPOINT}/{key}"
    r = requests.put(url, data=data, timeout=timeout, headers={
        "Date": date,
        "Content-Type": content_type,
        "Authorization": f"OSS {sts['AccessKeyId']}:{sig}",
        "x-oss-security-token": sts["SecurityToken"],
    })
    return r.status_code
