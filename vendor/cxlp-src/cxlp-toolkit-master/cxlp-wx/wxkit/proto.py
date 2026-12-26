# -*- coding: utf-8 -*-
"""
proto.py —— 微信 WMPF 远程调试协议的最小 protobuf 编解码

只需要三个 message（字段号从 WARemoteDebugProtobuf.js 的 encode 注释里提的）：

  WARemoteDebug_DebugMessage
    1 seq           uint32
    2 after         uint32
    3 category      string
    4 data          bytes
    5 compressAlgo  uint32   (0=None, 1=Zlib)
    6 originalSize  uint32

  WARemoteDebug_ChromeDevtools / WARemoteDebug_ChromeDevtoolsResult
    1 opId          uint64
    2 payload       string   (CDP 的 JSON 文本)
    3 jscontextId   string

本地 ws 上跑的就是裸 DebugMessage，没有 DataFormat 外层。
"""
import zlib

CATEGORY_CHROME_DEVTOOLS = "chromeDevtools"
CATEGORY_CHROME_DEVTOOLS_RESULT = "chromeDevtoolsResult"
COMPRESS_NONE = 0
COMPRESS_ZLIB = 1


# ---------------- 底层 ----------------
def _varint(n):
    out = bytearray()
    while True:
        b = n & 0x7F
        n >>= 7
        if n:
            out.append(b | 0x80)
        else:
            out.append(b)
            return bytes(out)


def _read_varint(buf, pos):
    shift = 0
    val = 0
    while True:
        if pos >= len(buf):
            raise ValueError("varint truncated")
        b = buf[pos]
        pos += 1
        val |= (b & 0x7F) << shift
        if not (b & 0x80):
            return val, pos
        shift += 7
        if shift > 63:
            raise ValueError("varint too long")


def _tag(field, wire):
    return _varint((field << 3) | wire)


def _enc_uint(field, value):
    if value in (None, 0):
        return b""
    return _tag(field, 0) + _varint(int(value))


def _enc_str(field, value):
    if value is None or value == "":
        return b""
    b = value.encode("utf-8") if isinstance(value, str) else bytes(value)
    return _tag(field, 2) + _varint(len(b)) + b


def _enc_bytes(field, value):
    if not value:
        return b""
    b = bytes(value)
    return _tag(field, 2) + _varint(len(b)) + b


def _decode(buf):
    """返回 {field_no: value}，wire=0 给 int，wire=2 给 bytes"""
    out = {}
    pos = 0
    n = len(buf)
    while pos < n:
        key, pos = _read_varint(buf, pos)
        field, wire = key >> 3, key & 7
        if wire == 0:
            val, pos = _read_varint(buf, pos)
            out[field] = val
        elif wire == 2:
            ln, pos = _read_varint(buf, pos)
            out[field] = bytes(buf[pos:pos + ln])
            pos += ln
        elif wire == 1:
            out[field] = int.from_bytes(buf[pos:pos + 8], "little")
            pos += 8
        elif wire == 5:
            out[field] = int.from_bytes(buf[pos:pos + 4], "little")
            pos += 4
        else:
            raise ValueError(f"unsupported wire type {wire}")
    return out


# ---------------- DebugMessage ----------------
def encode_debug_message(seq, category, data,
                         compress_algo=COMPRESS_NONE, original_size=None,
                         after=0):
    if original_size is None:
        original_size = len(data or b"")
    body = b"".join([
        _enc_uint(1, seq),
        _enc_uint(2, after),
        _enc_str(3, category),
        _enc_bytes(4, data),
        _enc_uint(5, compress_algo),
        _enc_uint(6, original_size),
    ])
    return body


def decode_debug_message(buf):
    f = _decode(buf)
    return {
        "seq": f.get(1, 0),
        "after": f.get(2, 0),
        "category": (f.get(3) or b"").decode("utf-8", "replace"),
        "data": f.get(4, b""),
        "compressAlgo": f.get(5, 0),
        "originalSize": f.get(6, 0),
    }


# ---------------- ChromeDevtools ----------------
def encode_chrome_devtools(payload, op_id=0, jscontext_id=""):
    return b"".join([
        _enc_uint(1, op_id),
        _enc_str(2, payload),
        _enc_str(3, jscontext_id),
    ])


def decode_chrome_devtools(buf):
    f = _decode(buf)
    return {
        "opId": f.get(1, 0),
        "payload": (f.get(2) or b"").decode("utf-8", "replace"),
        "jscontextId": (f.get(3) or b"").decode("utf-8", "replace"),
    }


# ---------------- 压缩 ----------------
def maybe_decompress(data, algo, original_size=0):
    if algo == COMPRESS_ZLIB and data:
        try:
            return zlib.decompress(data)
        except Exception:
            try:
                return zlib.decompress(data, -zlib.MAX_WBITS)
            except Exception:
                return data
    return data


def maybe_compress(data, algo=COMPRESS_NONE):
    if algo == COMPRESS_ZLIB:
        return zlib.compress(data)
    return data
