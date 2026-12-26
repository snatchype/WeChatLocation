using System;
using System.Runtime.InteropServices;

class PInfo {
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESSENTRY32 {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr hObject);

    static void Main(string[] args) {
        string filter = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        IntPtr h = CreateToolhelp32Snapshot(0x00000002, 0);
        if (h == new IntPtr(-1)) {
            Console.WriteLine("snapshot failed: " + Marshal.GetLastWin32Error());
            return;
        }
        PROCESSENTRY32 pe = new PROCESSENTRY32();
        pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
        if (Process32First(h, ref pe)) {
            do {
                if (filter == "" || pe.szExeFile.ToLowerInvariant().Contains(filter)) {
                    Console.WriteLine("{0}\tppid={1}\t{2}", pe.th32ProcessID, pe.th32ParentProcessID, pe.szExeFile);
                }
            } while (Process32Next(h, ref pe));
        }
        CloseHandle(h);
    }
}
