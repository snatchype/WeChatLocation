# -*- coding: utf-8 -*-
"""
wmpf.py —— 纯 Python 版 WMPF 调试桥（替代 WMPFDebugger 的 node 端）

链路：
  1. frida attach WeChatAppEx.exe（WMPF 主进程）
  2. 跑 autodetect 脚本拿 hook 偏移（扫 .pdata + 字符串交叉引用）
  3. 注入 hook.js：hook AppletIndexContainer::OnLoadStart
     - scene → 1101
     - websocket url → ws://localhost:9421
     - remote debug mode → 1
  4. 本地起 WebSocket server 监听 9421，小程序加载时连过来
  5. 收发 WARemoteDebug_DebugMessage，桥接成 CDP

不需要 node，不需要 WMPFDebugger 在跑。
"""
import json
import os
import queue
import threading
import time

from . import proto

HERE = os.path.dirname(os.path.abspath(__file__))
DEBUG_PORT = 9421


# ---------------- 资源路径 ----------------
def _find_assets():
    """优先用内置副本，其次回退到 tools/WMPFDebugger"""
    import sys as _sys
    cands = []
    if getattr(_sys, "frozen", False):
        cands.append(os.path.join(getattr(_sys, "_MEIPASS", ""),
                                  "wxkit", "assets"))
        cands.append(os.path.join(os.path.dirname(_sys.executable),
                                  "wxkit", "assets"))
    cands.append(os.path.join(HERE, "assets"))
    for c in cands:
        c = os.path.abspath(c)
        if os.path.exists(os.path.join(c, "hook.js")):
            return c
    raise FileNotFoundError(
        "找不到 hook.js / autodetect，wxkit/assets 目录不完整")


def _read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


# ---------------- 进程定位 ----------------
def find_wmpf_process():
    """返回 (pid, version)。逻辑同 WMPFDebugger：子进程 ppid 出现最多的那个是主进程"""
    import frida
    dev = frida.get_local_device()
    procs = dev.enumerate_processes(scope="metadata")
    ex = [p for p in procs if p.name == "WeChatAppEx.exe"]
    if not ex:
        raise RuntimeError("没有 WeChatAppEx.exe 进程 —— 微信小程序没开着")

    from collections import Counter
    ppids = []
    for p in ex:
        ppid = p.parameters.get("ppid") if p.parameters else None
        ppids.append(int(ppid or 0))
    if not ppids:
        raise RuntimeError("拿不到 ppid")
    main_pid = Counter(ppids).most_common(1)[0][0]

    main = next((p for p in procs if p.pid == main_pid), None)
    if main is None:
        raise RuntimeError("找不到 WMPF 主进程")

    argv = (main.parameters or {}).get("argv") or []
    flue = next((a for a in argv if a.startswith("--flue-runtime-dir")), None)
    match_path = flue or (main.parameters or {}).get("path") or ""
    nums = [int(x) for x in __import__("re").findall(r"\d+", match_path)]
    version = nums[-1] if nums else 0
    if not version:
        raise RuntimeError("解析不出 WMPF 版本号")
    return main_pid, version


# ---------------- 桥接主体 ----------------
class WmpfBridge:
    """
    start() 之后：
      - 小程序重开时会连上 9421
      - 用 send_cdp(dict) 发 CDP，on_cdp(dict) 收 CDP 响应
    """

    def __init__(self, port=DEBUG_PORT, log=print):
        self.port = port
        self.log = log
        self.session = None
        self.script = None
        self._wss = None
        self._thread = None
        self._clients = set()
        self._lock = threading.Lock()
        self._seq = 0
        self.connected = threading.Event()
        self.inbox = queue.Queue()       # CDP 响应
        self.events = queue.Queue()      # 其余消息（addJsContext 等）
        self.pid = None
        self.version = None
        self.hook_config = None

    # ---- frida 侧 ----
    def _cached_config(self, assets):
        """命中版本缓存就不跑 auto-detect（省 60 秒）"""
        p = os.path.join(assets, "config", f"addresses.{self.version}.json")
        if not os.path.exists(p):
            return None
        try:
            with open(p, encoding="utf-8") as f:
                cfg = json.load(f)
            if cfg.get("Version") == self.version:
                return cfg
        except Exception:
            return None
        return None

    def _autodetect(self, assets):
        auto_js = _read(os.path.join(assets, "autodetect", "win32.js"))
        det = self.session.create_script(auto_js)
        got = {}
        done = threading.Event()

        def on_det(msg, data):
            if msg.get("type") == "send":
                p = msg.get("payload") or {}
                if p.get("type") == "wmpf-offsets":
                    got.update(p.get("config") or {})
                    done.set()
                elif p.get("type") == "wmpf-offsets-error":
                    got["_err"] = p.get("error")
                    done.set()
            elif msg.get("type") == "error":
                got["_err"] = msg.get("description")
                done.set()

        det.on("message", on_det)
        self.log("[frida] 首次适配该版本，auto-detect 扫描中（约 1~3 分钟）…")
        det.load()
        if not done.wait(timeout=600):
            raise RuntimeError("auto-detect 超时")
        if got.get("_err"):
            raise RuntimeError(f"auto-detect 失败：{got['_err']}")
        det.unload()

        config = {"Version": self.version, **got}
        # 落盘缓存，下次秒开
        try:
            d = os.path.join(assets, "config")
            os.makedirs(d, exist_ok=True)
            with open(os.path.join(d, f"addresses.{self.version}.json"),
                      "w", encoding="utf-8") as f:
                json.dump(config, f, indent=4, ensure_ascii=False)
            self.log(f"[frida] 偏移已缓存到 assets/config/addresses.{self.version}.json")
        except Exception:
            pass
        return config

    def inject(self):
        assets = _find_assets()
        self.pid, self.version = find_wmpf_process()
        self.log(f"[frida] WMPF {self.version}  pid={self.pid}")

        import frida
        dev = frida.get_local_device()
        self.session = dev.attach(self.pid)

        # 1. 偏移：先看缓存，没有再 auto-detect
        config = self._cached_config(assets)
        if config:
            self.log("[frida] 命中版本缓存，跳过 auto-detect")
        else:
            config = self._autodetect(assets)
        self.hook_config = config
        self.log("[frida] 偏移 " + json.dumps(config, ensure_ascii=False))

        # 2. 注入 hook
        hook_js = _read(os.path.join(assets, "hook.js"))
        hook_js = hook_js.replace("@@CONFIG@@", json.dumps(config))
        self.script = self.session.create_script(hook_js)
        self.script.on("message", self._on_frida)
        self.script.load()
        self.log("[frida] hook 已注入")

    def _on_frida(self, msg, data):
        if msg.get("type") == "send":
            txt = str(msg.get("payload"))
            if txt.startswith("[hook]") or txt.startswith("[patch]"):
                self.log(f"  {txt}")
        elif msg.get("type") == "error":
            self.log(f"  [frida error] {msg.get('description')}")

    # ---- ws 侧 ----
    def start_server(self):
        try:
            from websockets.sync.server import serve
        except ImportError:
            raise RuntimeError("需要 websockets>=12（pip install -U websockets）")

        def handler(ws):
            with self._lock:
                self._clients.add(ws)
            self.log("[ws] 小程序已连上")
            self.connected.set()
            try:
                for raw in ws:
                    self._on_ws(raw)
            except Exception:
                pass
            finally:
                with self._lock:
                    self._clients.discard(ws)
                self.log("[ws] 小程序断开")

        def run():
            try:
                with serve(handler, "127.0.0.1", self.port) as server:
                    self._wss = server
                    server.serve_forever()
            except Exception as e:
                self.log(f"[ws] server 退出：{e}")

        self._thread = threading.Thread(target=run, daemon=True)
        self._thread.start()
        time.sleep(0.6)
        self.log(f"[ws] 监听 ws://127.0.0.1:{self.port}")

    def _on_ws(self, raw):
        if isinstance(raw, str):
            raw = raw.encode("utf-8", "replace")
        try:
            m = proto.decode_debug_message(raw)
        except Exception as e:
            self.log(f"[ws] 解包失败：{e}")
            return
        if m["category"] != proto.CATEGORY_CHROME_DEVTOOLS_RESULT:
            self.events.put(m)
            return
        data = proto.maybe_decompress(m["data"], m["compressAlgo"],
                                      m["originalSize"])
        try:
            cd = proto.decode_chrome_devtools(data)
        except Exception as e:
            self.log(f"[ws] CDP 解包失败：{e}")
            return
        payload = cd["payload"]
        try:
            obj = json.loads(payload)
        except Exception:
            return
        self.inbox.put(obj)

    def send_cdp(self, obj, jscontext_id=""):
        if not self._clients:
            return False
        self._seq += 1
        payload = json.dumps(obj, ensure_ascii=False)
        inner = proto.encode_chrome_devtools(payload, op_id=self._seq,
                                            jscontext_id=jscontext_id)
        outer = proto.encode_debug_message(
            self._seq, proto.CATEGORY_CHROME_DEVTOOLS, inner,
            proto.COMPRESS_NONE, len(inner))
        with self._lock:
            dead = []
            for ws in self._clients:
                try:
                    ws.send(outer)
                except Exception:
                    dead.append(ws)
            for ws in dead:
                self._clients.discard(ws)
        return True

    # ---- 生命周期 ----
    def start(self):
        self.inject()
        self.start_server()
        return self

    def wait_client(self, timeout=180):
        return self.connected.wait(timeout=timeout)

    def client_count(self):
        with self._lock:
            return len(self._clients)

    def wait_stable(self, quiet=1.5, timeout=30):
        """等连接数稳定 quiet 秒。小程序加载时会反复重建 webview，必须等它安静下来"""
        end = time.time() + timeout
        last = self.client_count()
        last_change = time.time()
        while time.time() < end:
            n = self.client_count()
            if n != last:
                last = n
                last_change = time.time()
            elif n > 0 and (time.time() - last_change) >= quiet:
                return True
            time.sleep(0.1)
        return self.client_count() > 0

    def close(self):
        try:
            if self._wss:
                self._wss.shutdown()
        except Exception:
            pass
        try:
            if self.session:
                self.session.detach()
        except Exception:
            pass
