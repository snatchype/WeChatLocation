using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

class Wins {
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    static void Main(string[] args) {
        bool all = args.Length > 0 && args[0] == "--all";
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            bool vis = IsWindowVisible(h);
            if (!all && !vis) return true;
            StringBuilder t = new StringBuilder(512);
            StringBuilder c = new StringBuilder(256);
            GetWindowText(h, t, t.Capacity);
            GetClassName(h, c, c.Capacity);
            if (!all && t.Length == 0) return true;
            uint pid; GetWindowThreadProcessId(h, out pid);
            RECT r; GetWindowRect(h, out r);
            Console.WriteLine("{0}\tvis={1}\tpid={2}\t{3}x{4}+{5}+{6}\tclass={7}\ttitle={8}", h.ToInt64(), vis, pid, r.Right-r.Left, r.Bottom-r.Top, r.Left, r.Top, c, t);
            return true;
        }, IntPtr.Zero);
    }
}
