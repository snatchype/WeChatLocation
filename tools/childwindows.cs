using System;
using System.Text;
using System.Runtime.InteropServices;

class ChildWindows
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    static IntPtr parent;
    static void Main(string[] args)
    {
        if (args.Length < 1) return;
        parent = new IntPtr(long.Parse(args[0]));
        EnumChildWindows(parent, new EnumProc(Cb), IntPtr.Zero);
    }
    static bool Cb(IntPtr h, IntPtr l)
    {
        StringBuilder t = new StringBuilder(512);
        StringBuilder c = new StringBuilder(256);
        GetWindowText(h, t, t.Capacity);
        GetClassName(h, c, c.Capacity);
        RECT r;
        GetWindowRect(h, out r);
        Console.WriteLine("{0}\t{1}\t{2}\t{3},{4},{5},{6}\tvis={7}", h.ToInt64(), c, t, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, IsWindowVisible(h));
        return true;
    }
}
