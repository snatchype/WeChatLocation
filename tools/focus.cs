using System;
using System.Runtime.InteropServices;
class Focus {
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int n);
  [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a,uint b,bool attach);
  [DllImport("user32.dll")] static extern void SwitchToThisWindow(IntPtr h, bool altTab);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x,int y,int cx,int cy,uint flags);
  [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  static void Main(string[] args){
    SetProcessDPIAware();
    IntPtr h=(IntPtr)Int64.Parse(args[0]);
    IntPtr fg=GetForegroundWindow(); uint fpid; uint ft=GetWindowThreadProcessId(fg,out fpid); uint ct=GetCurrentThreadId();
    AttachThreadInput(ct,ft,true);
    ShowWindow(h,9); SetWindowPos(h,(IntPtr)(-1),0,0,0,0,0x0001|0x0002|0x0040); ShowWindow(h,9); BringWindowToTop(h); SetForegroundWindow(h); SwitchToThisWindow(h,true);
    AttachThreadInput(ct,ft,false);
    Console.WriteLine("fg="+GetForegroundWindow().ToInt64());
  }
}
