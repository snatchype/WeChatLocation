# -*- coding: utf-8 -*-
"""
app.py —— 主界面

四个区域
    顶部   账号：姓名 / 学号 / 登录态状态 + 录入、验活、清除
    跑步   模式、距离、配速、随机开关、开始
    成绩   累计数据 + 最近 10 条
    日志   全过程输出

所有网络操作都在后台线程，界面只在主线程更新。
"""
import os
import queue
import threading
import time
import tkinter as tk
from tkinter import messagebox, ttk

from core import account, runner, stats

APP_TITLE = "苍霞乐跑 · 本地版"
BG = "#f4f6f9"
CARD = "#ffffff"
LINE = "#dfe4ec"
DIM = "#6b7484"
OK = "#1a7f37"
BAD = "#c02c38"
MONO = ("Consolas", 9)
UI = ("Microsoft YaHei UI", 9)


class App:
    def __init__(self, root):
        self.root = root
        self.rec = account.load()
        self.busy = False
        self.cancel_flag = False
        self._logq = queue.Queue()
        self._timer_on = False
        self._timer_cfg = self._load_timer()
        self._tray = None
        self._bridge = None
        self._cdp = None

        self._setup_window()
        self._build()
        self._refresh_account()
        self._drain_log()
        self._tick()
        self._start_timer_loop()
        self.root.protocol("WM_DELETE_WINDOW", self._on_close)

    # ---------------- 窗口 ----------------
    def _setup_window(self):
        self.root.title(APP_TITLE)
        self.root.geometry("1000x800")
        self.root.minsize(920, 700)
        self.root.configure(bg=BG)
        try:
            ico = os.path.join(self._assets(), "icon.ico")
            if os.path.isfile(ico):
                self.root.iconbitmap(ico)
        except Exception:
            pass
        st = ttk.Style()
        try:
            st.theme_use("vista")
        except Exception:
            pass
        st.configure("TLabel", background=BG, foreground="#1b2230", font=UI)
        st.configure("TFrame", background=BG)
        st.configure("Card.TFrame", background=CARD)
        st.configure("Card.TLabel", background=CARD, foreground="#1b2230", font=UI)
        st.configure("Dim.TLabel", background=CARD, foreground=DIM, font=UI)
        st.configure("Head.TLabel", background=CARD, foreground="#1b2230",
                     font=("Microsoft YaHei UI", 12, "bold"))
        st.configure("TButton", padding=(14, 6), font=UI)
        st.configure("Run.TButton", padding=(18, 9), font=("Microsoft YaHei UI", 10, "bold"))
        st.configure("TNotebook", background=BG, borderwidth=0)
        st.configure("TNotebook.Tab", padding=(18, 7), font=UI)

    def _assets(self):
        base = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        return os.path.join(base, "assets")

    def _card(self, parent, **kw):
        outer = tk.Frame(parent, bg=CARD, highlightbackground=LINE,
                         highlightthickness=1, bd=0, **kw)
        inner = tk.Frame(outer, bg=CARD)
        inner.pack(fill="both", expand=True, padx=14, pady=12)
        return outer, inner

    # ---------------- 布局 ----------------
    def _build(self):
        pad = {"padx": 14}

        # ---- 账号卡 ----
        outer, box = self._card(self.root)
        outer.pack(fill="x", **pad, pady=(14, 8))
        row = tk.Frame(box, bg=CARD)
        row.pack(fill="x")
        # 按钮先 pack，保证右侧永远可见
        btns = tk.Frame(row, bg=CARD)
        btns.pack(side="right")
        ttk.Button(btns, text="自动获取", width=10, command=self.on_auto).pack(side="left", padx=3)
        ttk.Button(btns, text="刷新登录态", width=11, command=self.on_renew).pack(side="left", padx=3)
        ttk.Button(btns, text="粘贴录入", width=10, command=self.on_input).pack(side="left", padx=3)
        ttk.Button(btns, text="验证", width=6, command=self.on_verify).pack(side="left", padx=3)
        ttk.Button(btns, text="清除", width=6, command=self.on_clear).pack(side="left", padx=3)

        left = tk.Frame(row, bg=CARD)
        left.pack(side="left", fill="x", expand=True)
        self.v_name = tk.StringVar(value="未录入登录态")
        self.v_sub = tk.StringVar(value="点「自动获取」，保持小程序在前台；也可「粘贴录入」手动填")
        head = tk.Frame(left, bg=CARD)
        head.pack(fill="x")
        tk.Label(head, textvariable=self.v_name, bg=CARD, fg="#1b2230",
                 font=("Microsoft YaHei UI", 13, "bold")).pack(side="left")
        self.lb_dot = tk.Label(head, text="●", bg=CARD, fg=BAD,
                               font=("Microsoft YaHei UI", 11))
        self.lb_dot.pack(side="left", padx=(8, 0))
        tk.Label(left, textvariable=self.v_sub, bg=CARD, fg=DIM,
                 font=UI, anchor="w", justify="left").pack(fill="x", pady=(6, 0))

        # ---- 标签页 ----
        nb = ttk.Notebook(self.root)
        nb.pack(fill="both", expand=True, **pad, pady=(0, 8))
        self.nb = nb

        self.tab_run = tk.Frame(nb, bg=BG)
        self.tab_stat = tk.Frame(nb, bg=BG)
        self.tab_log = tk.Frame(nb, bg=BG)
        nb.add(self.tab_run, text="  跑步  ")
        nb.add(self.tab_stat, text="  成绩  ")
        nb.add(self.tab_log, text="  日志  ")

        self._build_run(self.tab_run)
        self._build_stat(self.tab_stat)
        self._build_log(self.tab_log)

        # ---- 状态栏 ----
        bar = tk.Frame(self.root, bg=BG, height=24)
        bar.pack(fill="x", side="bottom")
        self.v_status = tk.StringVar(value="就绪")
        tk.Label(bar, textvariable=self.v_status, bg=BG, fg=DIM, font=UI,
                 anchor="w").pack(side="left", padx=16, pady=(0, 6))

    def _build_run(self, p):
        outer, box = self._card(p)
        outer.pack(fill="x", padx=12, pady=(12, 8))

        r1 = tk.Frame(box, bg=CARD)
        r1.pack(fill="x")
        tk.Label(r1, text="模式", bg=CARD, fg=DIM, font=UI).pack(side="left")
        self.v_mode = tk.StringVar(value="directed")
        ttk.Radiobutton(r1, text="定向跑（计入成绩）", value="directed",
                        variable=self.v_mode).pack(side="left", padx=(8, 14))
        ttk.Radiobutton(r1, text="自由跑（不计成绩）", value="free",
                        variable=self.v_mode).pack(side="left")

        r2 = tk.Frame(box, bg=CARD)
        r2.pack(fill="x", pady=(12, 0))
        tk.Label(r2, text="距离", bg=CARD, fg=DIM, font=UI).pack(side="left")
        self.v_dist = tk.StringVar(value="自动")
        e1 = ttk.Entry(r2, width=9, textvariable=self.v_dist)
        e1.pack(side="left", padx=(8, 4))
        tk.Label(r2, text="km（留空=按跑区标准）", bg=CARD, fg=DIM,
                 font=UI).pack(side="left")
        tk.Label(r2, text="配速", bg=CARD, fg=DIM, font=UI).pack(side="left", padx=(20, 0))
        self.v_pace = tk.StringVar(value="自动")
        ttk.Entry(r2, width=9, textvariable=self.v_pace).pack(side="left", padx=(8, 4))
        tk.Label(r2, text="秒/km（留空=随机）", bg=CARD, fg=DIM, font=UI).pack(side="left")

        r3 = tk.Frame(box, bg=CARD)
        r3.pack(fill="x", pady=(12, 0))
        self.v_rand = tk.BooleanVar(value=True)
        ttk.Checkbutton(r3, text="随机化轨迹参数（距离 / 配速 / 起点 / 抖动）",
                        variable=self.v_rand).pack(side="left")
        self.v_gyr = tk.BooleanVar(value=True)
        ttk.Checkbutton(r3, text="提交陀螺仪", variable=self.v_gyr).pack(side="left", padx=(18, 0))

        r4 = tk.Frame(box, bg=CARD)
        r4.pack(fill="x", pady=(14, 0))
        self.btn_run = ttk.Button(r4, text="开始跑步", style="Run.TButton",
                                  command=self.on_run)
        self.btn_run.pack(side="left")
        self.v_prog = tk.StringVar(value="")
        tk.Label(r4, textvariable=self.v_prog, bg=CARD, fg=DIM,
                 font=UI).pack(side="left", padx=14)

        # 定时
        outer2, box2 = self._card(p)
        outer2.pack(fill="x", padx=12, pady=(0, 12))
        h = tk.Frame(box2, bg=CARD)
        h.pack(fill="x")
        tk.Label(h, text="本机定时", bg=CARD, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(side="left")
        tk.Label(h, text="到点自动执行一次，程序需保持运行（可最小化到托盘）",
                 bg=CARD, fg=DIM, font=UI).pack(side="left", padx=10)

        t = tk.Frame(box2, bg=CARD)
        t.pack(fill="x", pady=(10, 0))
        self.v_timer = tk.BooleanVar(value=bool(self._timer_cfg.get("on")))
        ttk.Checkbutton(t, text="启用", variable=self.v_timer,
                        command=self.on_timer_toggle).pack(side="left")
        tk.Label(t, text="早", bg=CARD, fg=DIM, font=UI).pack(side="left", padx=(18, 4))
        self.v_tm = tk.StringVar(value=self._timer_cfg.get("morning", "06:30"))
        ttk.Entry(t, width=8, textvariable=self.v_tm).pack(side="left")
        tk.Label(t, text="晚", bg=CARD, fg=DIM, font=UI).pack(side="left", padx=(16, 4))
        self.v_te = tk.StringVar(value=self._timer_cfg.get("evening", "18:00"))
        ttk.Entry(t, width=8, textvariable=self.v_te).pack(side="left")
        ttk.Button(t, text="保存时间", command=self.on_timer_save).pack(side="left", padx=12)
        self.v_tinfo = tk.StringVar(value="")
        tk.Label(box2, textvariable=self.v_tinfo, bg=CARD, fg=DIM, font=UI,
                 anchor="w").pack(fill="x", pady=(8, 0))
        self._refresh_timer_label()

        # 提示
        outer3, box3 = self._card(p)
        outer3.pack(fill="both", expand=True, padx=12, pady=(0, 12))
        tk.Label(box3, text="说明", bg=CARD, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(anchor="w")
        tips = ("· 定向跑走跑区 + 打卡点，记录才计入成绩；自由跑不计成绩，可用于验证链路。\n"
                "· 距离、配速留空即按跑区标准与随机配速生成；随机化会让每次轨迹都不同。\n"
                "· 两次提交之间需间隔一段时间，太近会提示等待，程序不会强行提交。\n"
                "· 登录态与定时配置只保存在本机程序目录，不向任何第三方发送。\n"
                "· 到点执行需要程序保持运行；关闭窗口可选择最小化到托盘继续。")
        tk.Label(box3, text=tips, bg=CARD, fg=DIM, font=UI, justify="left",
                 anchor="w").pack(fill="x", pady=(8, 0))

    def _build_stat(self, p):
        outer, box = self._card(p)
        outer.pack(fill="x", padx=12, pady=(12, 8))
        head = tk.Frame(box, bg=CARD)
        head.pack(fill="x")
        tk.Label(head, text="本学期", bg=CARD, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(side="left")
        ttk.Button(head, text="刷新", command=self.on_stats).pack(side="right")

        grid = tk.Frame(box, bg=CARD)
        grid.pack(fill="x", pady=(12, 0))
        self.v_metrics = []
        for i, (key, label) in enumerate((("total_num", "累计次数"),
                                          ("total_distance", "累计公里"),
                                          ("total_score_num", "有效次数"),
                                          ("total_score_distance", "有效公里"))):
            cell = tk.Frame(grid, bg="#f7f9fc", highlightbackground=LINE,
                            highlightthickness=1)
            cell.grid(row=0, column=i, sticky="nsew", padx=(0 if i == 0 else 8, 0))
            grid.columnconfigure(i, weight=1)
            v = tk.StringVar(value="—")
            self.v_metrics.append(v)
            tk.Label(cell, textvariable=v, bg="#f7f9fc", fg="#1b2230",
                     font=("Microsoft YaHei UI", 16, "bold")).pack(pady=(10, 0))
            tk.Label(cell, text=label, bg="#f7f9fc", fg=DIM, font=UI).pack(pady=(0, 10))

        outer2, box2 = self._card(p)
        outer2.pack(fill="both", expand=True, padx=12, pady=(0, 12))
        tk.Label(box2, text="最近记录", bg=CARD, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(anchor="w")
        cols = ("date", "type", "dis", "used", "status")
        heads = ("时间", "类型", "距离 km", "用时 s", "状态")
        widths = (190, 110, 110, 100, 120)
        self.tv = ttk.Treeview(box2, columns=cols, show="headings", height=9)
        for c, h_, w in zip(cols, heads, widths):
            self.tv.heading(c, text=h_, anchor="w")
            self.tv.column(c, width=w, minwidth=w - 30,
                           anchor="w" if c == "date" else "center",
                           stretch=(c == "date"))
        self.tv.tag_configure("odd", background="#f7f9fc")
        self.tv.pack(fill="both", expand=True, pady=(8, 0))

    def _build_log(self, p):
        outer, box = self._card(p)
        outer.pack(fill="both", expand=True, padx=12, pady=12)
        head = tk.Frame(box, bg=CARD)
        head.pack(fill="x")
        tk.Label(head, text="运行日志", bg=CARD, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(side="left")
        ttk.Button(head, text="清空", command=self._clear_log).pack(side="right")
        wrap = tk.Frame(box, bg=CARD)
        wrap.pack(fill="both", expand=True, pady=(8, 0))
        self.txt = tk.Text(wrap, wrap="word", font=MONO, bg="#fbfcfe",
                           fg="#1b2230", relief="flat", bd=0,
                           highlightbackground=LINE, highlightthickness=1)
        sb = ttk.Scrollbar(wrap, command=self.txt.yview)
        self.txt.configure(yscrollcommand=sb.set)
        sb.pack(side="right", fill="y")
        self.txt.pack(side="left", fill="both", expand=True)
        self.txt.configure(state="disabled")

    # ---------------- 日志 ----------------
    def say(self, msg):
        self._logq.put("[%s] %s" % (time.strftime("%H:%M:%S"), msg))

    def _drain_log(self):
        try:
            while True:
                line = self._logq.get_nowait()
                self.txt.configure(state="normal")
                self.txt.insert("end", line + "\n")
                self.txt.see("end")
                self.txt.configure(state="disabled")
        except queue.Empty:
            pass
        self.root.after(200, self._drain_log)

    def _clear_log(self):
        self.txt.configure(state="normal")
        self.txt.delete("1.0", "end")
        self.txt.configure(state="disabled")

    def _tick(self):
        # 定时到点检查（30 秒一次，空闲几乎不占 CPU）
        if self._timer_on and not self.busy:
            slot = self._due_slot()
            if slot:
                self._mark_slot(slot)
                self.say("定时触发：%s" % ("早" if slot == "m" else "晚"))
                self.on_run(auto=True)
        self.root.after(30000, self._tick)

    # ---------------- 账号 ----------------
    def _refresh_account(self):
        if not self.rec:
            self.v_name.set("未录入登录态")
            self.v_sub.set("点「自动获取」，保持小程序在前台；也可「粘贴录入」手动填")
            self.lb_dot.configure(fg=BAD)
            self._set_run_enabled(False)
            return
        name = self.rec.get("name") or "(未命名)"
        self.v_name.set(name)
        sn = self.rec.get("student_num") or self.rec.get("uid") or ""
        t = self.rec.get("saved_at")
        when = time.strftime("%m-%d %H:%M", time.localtime(t)) if t else "—"
        self.v_sub.set("学号 %s · 录入于 %s · 仅存本机" % (sn, when))
        self.lb_dot.configure(fg=OK)
        self._set_run_enabled(True)

    def _set_run_enabled(self, on):
        try:
            self.btn_run.configure(state="normal" if on else "disabled")
        except Exception:
            pass

    # ---------------- 自动获取（调试桥） ----------------
    def _ensure_bridge(self):
        """启动或复用调试桥，返回 CDP 客户端"""
        if self._cdp is not None:
            try:
                self._cdp.ping()
                return self._cdp
            except Exception:
                try:
                    self._bridge.close()
                except Exception:
                    pass
                self._bridge = self._cdp = None

        from wxkit.cdp import CDPClient
        from wxkit.wmpf import WmpfBridge

        self.say("正在定位微信小程序进程…")
        br = WmpfBridge(log=self.say)
        self.say("注入中，首次适配某个微信版本需要 1~3 分钟")
        br.start()
        self.say("注入完成。请在小程序里点左上角返回，再重新进入「步道乐跑」")
        self.say("（或关掉小程序后从微信「最近使用」重新打开）")
        self.root.after(0, lambda: self.v_status.set("请重新进入小程序以建立连接"))
        if not br.wait_client(timeout=180):
            try:
                br.close()
            except Exception:
                pass
            raise RuntimeError("小程序没有连上调试端口。请确认：\n"
                               "1. 微信里已打开「步道乐跑」小程序\n"
                               "2. 注入后在小程序里返回一次再重新进入\n"
                               "3. 没有被安全软件拦截")
        cdp = CDPClient(br)
        cdp.ping()
        self._bridge, self._cdp = br, cdp
        self.say("调试桥已就绪")
        return cdp

    def _drop_bridge(self):
        try:
            if self._bridge:
                self._bridge.close()
        except Exception:
            pass
        self._bridge = self._cdp = None

    def on_auto(self):
        if self.busy:
            messagebox.showinfo("提示", "正在执行其他任务")
            return
        if not messagebox.askokcancel(
                "自动获取登录态",
                "将向微信小程序进程注入调试桥，读取当前登录态。\n\n"
                "请先在微信里打开「步道乐跑」小程序并停留在前台，然后点确定。"):
            return
        self.busy = True
        self.v_status.set("正在获取登录态…")
        self.nb.select(self.tab_log)

        def work():
            try:
                from wxkit import auth
                cdp = self._ensure_bridge()
                self.say("读取小程序存储…")
                rec = auth.grab(cdp)
                self.say("取到 %s，正在验证…" % (rec.get("name") or rec.get("uid")))
                from core import account
                ok, msg, rec2 = account.verify(rec)
                if ok:
                    rec = rec2
                account.save(rec)
                self.rec = rec
                self.root.after(0, self._refresh_account)
                self.say("登录态已保存：" + msg)
                self.root.after(0, lambda: self.v_status.set(msg))
            except Exception as e:
                self.say("[x] %s" % e)
                self.root.after(0, lambda: self.v_status.set("获取失败"))
                self.root.after(0, lambda: messagebox.showerror("获取失败", str(e)))
            finally:
                self.busy = False
        threading.Thread(target=work, daemon=True).start()

    def on_renew(self):
        if self.busy:
            messagebox.showinfo("提示", "正在执行其他任务")
            return
        if not messagebox.askokcancel(
                "刷新登录态",
                "将调用小程序的 wx.login 换取新的登录态。\n"
                "原登录态会失效，已登录的其他设备需要重新登录。\n\n"
                "请先在微信里打开「步道乐跑」小程序并停留在前台。"):
            return
        self.busy = True
        self.v_status.set("正在刷新登录态…")
        self.nb.select(self.tab_log)

        def work():
            try:
                from wxkit import auth
                cdp = self._ensure_bridge()
                rec = auth.renew(cdp, log=self.say)
                from core import account
                account.save(rec)
                self.rec = rec
                self.root.after(0, self._refresh_account)
                self.say("新登录态已保存")
                self.root.after(0, lambda: self.v_status.set("登录态已刷新"))
            except Exception as e:
                self.say("[x] %s" % e)
                self.root.after(0, lambda: self.v_status.set("刷新失败"))
                self.root.after(0, lambda: messagebox.showerror("刷新失败", str(e)))
            finally:
                self.busy = False
        threading.Thread(target=work, daemon=True).start()

    def on_input(self):
        dlg = tk.Toplevel(self.root)
        dlg.title("录入登录态")
        dlg.geometry("640x420")
        dlg.configure(bg=BG)
        dlg.transient(self.root)
        dlg.grab_set()

        tk.Label(dlg, text="方式一：粘贴 loginData（推荐）", bg=BG, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(anchor="w", padx=16, pady=(14, 4))
        tk.Label(dlg, text="在小程序里打开「我的」页后，从调试工具或抓包中复制 storage 的 "
                           "user / loginData 整段 JSON 粘贴到下面。",
                 bg=BG, fg=DIM, font=UI, wraplength=590, justify="left").pack(anchor="w", padx=16)
        txt = tk.Text(dlg, height=9, font=MONO, bg="#ffffff", relief="flat",
                      highlightbackground=LINE, highlightthickness=1)
        txt.pack(fill="x", padx=16, pady=8)

        sep = tk.Frame(dlg, bg=LINE, height=1)
        sep.pack(fill="x", padx=16, pady=(6, 10))
        tk.Label(dlg, text="方式二：手动填 uid 与 access_token", bg=BG, fg="#1b2230",
                 font=("Microsoft YaHei UI", 10, "bold")).pack(anchor="w", padx=16)
        m = tk.Frame(dlg, bg=BG)
        m.pack(fill="x", padx=16, pady=6)
        tk.Label(m, text="uid", bg=BG, fg=DIM, font=UI).grid(row=0, column=0, sticky="w")
        e_uid = ttk.Entry(m, width=22)
        e_uid.grid(row=0, column=1, padx=(8, 20), sticky="w")
        tk.Label(m, text="token", bg=BG, fg=DIM, font=UI).grid(row=0, column=2, sticky="w")
        e_tok = ttk.Entry(m, width=34)
        e_tok.grid(row=0, column=3, padx=(8, 0), sticky="w")

        def do_save():
            raw = txt.get("1.0", "end").strip()
            try:
                if raw:
                    rec = account.parse_login_data(raw)
                else:
                    rec = account.from_manual(e_uid.get(), e_tok.get())
            except Exception as e:
                messagebox.showerror("录入失败", str(e), parent=dlg)
                return
            ok, msg, rec2 = account.verify(rec)
            if not ok:
                if not messagebox.askyesno(
                        "验证未通过", "%s\n\n仍要保存吗？" % msg, parent=dlg):
                    return
            else:
                rec = rec2
            account.save(rec)
            self.rec = rec
            self._refresh_account()
            self.say("登录态已保存：" + msg)
            dlg.destroy()

        bar = tk.Frame(dlg, bg=BG)
        bar.pack(fill="x", padx=16, pady=(10, 14))
        ttk.Button(bar, text="保存并验证", command=do_save).pack(side="right")
        ttk.Button(bar, text="取消", command=dlg.destroy).pack(side="right", padx=8)

    def on_verify(self):
        if not self.rec:
            messagebox.showinfo("提示", "还没有录入登录态")
            return

        def work():
            ok, msg, rec2 = account.verify(self.rec)
            if ok:
                account.save(rec2)
                self.rec = rec2
                self.root.after(0, self._refresh_account)
            self.say("验证：" + msg)
            self.root.after(0, lambda: self.v_status.set(msg))
            if not ok:
                self.root.after(0, lambda: messagebox.showwarning("登录态无效", msg))
        threading.Thread(target=work, daemon=True).start()

    def on_clear(self):
        if not messagebox.askyesno("确认", "清除本机保存的登录态？"):
            return
        account.clear()
        self.rec = None
        self._refresh_account()
        self.say("已清除登录态")

    # ---------------- 跑步 ----------------
    def on_run(self, auto=False):
        if self.busy:
            if not auto:
                messagebox.showinfo("提示", "正在执行，请稍候")
            return
        if not self.rec:
            if not auto:
                messagebox.showinfo("提示", "请先录入登录态")
            return

        cfg = {"mode": self.v_mode.get(), "rand": bool(self.v_rand.get()),
               "no_gyr": not bool(self.v_gyr.get())}
        d = self.v_dist.get().strip()
        if d and d not in ("自动",):
            try:
                cfg["distance"] = float(d) * 1000.0
            except ValueError:
                messagebox.showerror("参数错误", "距离要填数字（km）")
                return
        pc = self.v_pace.get().strip()
        if pc and pc not in ("自动",):
            try:
                cfg["pace"] = float(pc)
            except ValueError:
                messagebox.showerror("参数错误", "配速要填数字（秒/公里）")
                return

        self.busy = True
        self.cancel_flag = False
        self.btn_run.configure(state="disabled", text="执行中…")
        self.v_prog.set("准备中")
        self.nb.select(self.tab_log)
        self.say("开始跑步（%s）" % ("定向" if cfg["mode"] == "directed" else "自由"))

        def work():
            try:
                r = runner.run_once(self.rec, cfg, log=self.say,
                                    cancel=lambda: self.cancel_flag)
            except Exception as e:
                r = {"ok": False, "reason": "%s: %s" % (type(e).__name__, e)}
            self.root.after(0, lambda: self._run_done(r))
        threading.Thread(target=work, daemon=True).start()

    def _run_done(self, r):
        self.busy = False
        self.btn_run.configure(state="normal", text="开始跑步")
        if r.get("ok"):
            rid = r.get("record_id")
            self.v_prog.set("完成 · 记录 %s" % rid)
            self.v_status.set("跑步完成，记录号 %s" % rid)
            self.say("完成：%.2f km / %s 秒 / 记录 %s"
                     % (r.get("distance") or 0, r.get("used") or 0, rid))
            if r.get("status") not in (1, "1", None):
                self.say("记录状态 %s %s" % (r.get("status"), r.get("reason") or ""))
            self.root.after(2500, self.on_stats)
        else:
            self.v_prog.set("失败")
            self.v_status.set("失败：" + (r.get("reason") or ""))
            self.say("失败：" + (r.get("reason") or "未知"))

    # ---------------- 成绩 ----------------
    def on_stats(self):
        if not self.rec:
            messagebox.showinfo("提示", "请先录入登录态")
            return

        def work():
            d = stats.fetch(self.rec)
            self.root.after(0, lambda: self._show_stats(d))
        threading.Thread(target=work, daemon=True).start()

    def _show_stats(self, d):
        s = d.get("stats") or {}
        for v, key in zip(self.v_metrics,
                          ("total_num", "total_distance",
                           "total_score_num", "total_score_distance")):
            val = s.get(key)
            v.set("—" if val in (None, "") else str(val))
        self.tv.delete(*self.tv.get_children())
        for i, x in enumerate(d.get("recent") or []):
            st = str(x.get("status") or "")
            st_txt = {"0": "不计成绩", "11": "已完成", "14": "已完成"}.get(st, st or "—")
            self.tv.insert("", "end", tags=("odd",) if i % 2 else (), values=(
                x.get("date") or "—", x.get("typeTxt") or "—",
                x.get("dis") or 0,
                x.get("used") or "—", st_txt))
        if d.get("errors"):
            self.say("成绩获取提示：" + "；".join(d["errors"]))
        p = d.get("profile") or {}
        if p.get("name") and not self.rec.get("name"):
            self.rec["name"] = p["name"]
            account.save(self.rec)
            self._refresh_account()
        self.v_status.set("成绩已更新")

    # ---------------- 定时 ----------------
    def _timer_path(self):
        base = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        return os.path.join(base, "timer.json")

    def _load_timer(self):
        import json
        try:
            with open(self._timer_path(), encoding="utf-8") as f:
                return json.load(f)
        except Exception:
            return {"on": False, "morning": "06:30", "evening": "18:00",
                    "last_m": "", "last_e": ""}

    def _save_timer(self):
        import json
        try:
            with open(self._timer_path(), "w", encoding="utf-8") as f:
                json.dump(self._timer_cfg, f, ensure_ascii=False, indent=2)
        except Exception:
            pass

    def on_timer_toggle(self):
        self._timer_cfg["on"] = bool(self.v_timer.get())
        self._timer_cfg["morning"] = self.v_tm.get().strip() or "06:30"
        self._timer_cfg["evening"] = self.v_te.get().strip() or "18:00"
        self._save_timer()
        self._timer_on = self._timer_cfg["on"]
        self._refresh_timer_label()
        self.say("定时已%s" % ("启用" if self._timer_on else "关闭"))

    def on_timer_save(self):
        self.on_timer_toggle()

    def _refresh_timer_label(self):
        c = self._timer_cfg
        if not c.get("on"):
            self.v_tinfo.set("未启用")
            return
        today = time.strftime("%Y-%m-%d")
        m = "✔" if c.get("last_m") == today else "—"
        e = "✔" if c.get("last_e") == today else "—"
        self.v_tinfo.set("已启用 · 早 %s 晚 %s · 今日 早%s 晚%s"
                         % (c.get("morning"), c.get("evening"), m, e))

    def _due_slot(self):
        c = self._timer_cfg
        if not c.get("on"):
            return None
        now = time.localtime()
        hhmm = "%02d:%02d" % (now.tm_hour, now.tm_min)
        today = time.strftime("%Y-%m-%d")
        for key, last in (("morning", "last_m"), ("evening", "last_e")):
            tgt = str(c.get(key) or "")[:5]
            if not tgt or c.get(last) == today:
                continue
            try:
                th, tm = [int(x) for x in tgt.split(":")]
            except Exception:
                continue
            delta = (now.tm_hour * 60 + now.tm_min) - (th * 60 + tm)
            if 0 <= delta <= 2:      # 到点后 2 分钟内算命中
                return "m" if key == "morning" else "e"
        return None

    def _mark_slot(self, slot):
        today = time.strftime("%Y-%m-%d")
        self._timer_cfg["last_m" if slot == "m" else "last_e"] = today
        self._save_timer()
        self._refresh_timer_label()

    def _start_timer_loop(self):
        self._timer_on = bool(self._timer_cfg.get("on"))

    # ---------------- 托盘 / 关闭 ----------------
    def _on_close(self):
        self._drop_bridge()
        if self._timer_on:
            if not messagebox.askyesno(
                    "定时正在运行",
                    "关闭后定时将停止。要最小化到托盘继续运行吗？"):
                self.root.destroy()
                return
        self._to_tray()

    def _to_tray(self):
        try:
            self.root.withdraw()
        except Exception:
            pass
        if self._tray is not None:
            return
        try:
            import pystray
            from PIL import Image

            png = os.path.join(self._assets(), "icon.png")
            if os.path.isfile(png):
                img = Image.open(png).convert("RGBA").resize((64, 64), Image.LANCZOS)
            else:
                img = Image.new("RGBA", (64, 64), (30, 90, 170, 255))

            def show(icon=None, item=None):
                try:
                    self.root.deiconify()
                    self.root.lift()
                except Exception:
                    pass

            def quit_app(icon=None, item=None):
                self._drop_bridge()
                try:
                    if self._tray:
                        self._tray.stop()
                except Exception:
                    pass
                try:
                    self.root.after(0, self.root.destroy)
                except Exception:
                    pass

            menu = pystray.Menu(
                pystray.MenuItem("显示窗口", show, default=True),
                pystray.MenuItem("立即跑步", lambda i, it: (show(), self.on_run())),
                pystray.MenuItem("退出", quit_app))
            self._tray = pystray.Icon("cxlp", img, APP_TITLE, menu)
            threading.Thread(target=self._tray.run, daemon=True).start()
            self.say("已最小化到托盘，右键图标可恢复或退出")
        except Exception as e:
            self.say("托盘不可用：%s" % e)
