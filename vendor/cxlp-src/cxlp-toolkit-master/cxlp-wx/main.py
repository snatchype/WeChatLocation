# -*- coding: utf-8 -*-
"""
main.py —— 入口

    python main.py

依赖：requests、cryptography、pillow、pystray（后两个仅托盘需要）
"""
import os
import sys
import tkinter as tk

BASE = os.path.dirname(os.path.abspath(__file__))
if BASE not in sys.path:
    sys.path.insert(0, BASE)


def _dpi_aware():
    """让界面在高分屏上不发虚（失败不影响启动）"""
    try:
        import ctypes
        ctypes.windll.shcore.SetProcessDpiAwareness(1)
    except Exception:
        try:
            ctypes.windll.user32.SetProcessDPIAware()
        except Exception:
            pass


def main():
    _dpi_aware()
    root = tk.Tk()
    try:
        from ui.app import App
        App(root)
    except Exception:
        import traceback
        msg = traceback.format_exc()
        try:
            from tkinter import messagebox
            messagebox.showerror("启动失败", msg[:1200])
        except Exception:
            print(msg)
        raise
    root.mainloop()


if __name__ == "__main__":
    main()
