// WinRedline: access to Windows and the NVIDIA driver, and the on-disk log.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("WinRedline")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MemStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt;
    }
    [StructLayout(LayoutKind.Sequential)] public struct NvMem { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] public struct NvUtil { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)]
    public struct ProcMem
    {
        public uint Size, PageFaults;
        public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged, Pagefile, PeakPagefile;
    }
    [DllImport("kernel32.dll")] public static extern bool K32GetProcessMemoryInfo(IntPtr p, ref ProcMem m, uint size);

    [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MemStatus m);
    [DllImport("kernel32.dll")] public static extern bool SetProcessWorkingSetSizeEx(IntPtr p, IntPtr min, IntPtr max, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")] public static extern int NvInit();
    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")] public static extern int NvShutdown();
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")] public static extern int NvDevice(uint i, out IntPtr d);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")] public static extern int NvTemp(IntPtr d, int sensor, out uint t);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperatureThreshold")] public static extern int NvThreshold(IntPtr d, int kind, out uint t);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")] public static extern int NvMemInfo(IntPtr d, out NvMem m);
    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")] public static extern int NvUtilization(IntPtr d, out NvUtil u);
}

struct Sample
{
    public DateTime Time;
    public int RamFree, RamTotal, CommitFree, AppsMb;
    public int Cpu, Gpu, GpuLoad, VramUsed, VramTotal; // -1 = unknown
    public int GpuAge;                                   // seconds since the driver last replied
}

class Journal
{
    // Written from its own thread: a busy disk must not block the watching.
    readonly string dir;
    readonly Queue<KeyValuePair<string, string>> queue = new Queue<KeyValuePair<string, string>>();
    const string Header = "time;free_ram_mb;free_commit_mb;apps_mb;cpu_c;gpu_c;gpu_load_pct;vram_mb;gpu_silent_s";
    public string Dir { get { return dir; } }

    public Journal(string d)
    {
        dir = d;
        Directory.CreateDirectory(dir);
        try
        {
            foreach (string f in Directory.GetFiles(dir, "readings-*.csv"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f);
        }
        catch (IOException) { }
        Thread t = new Thread(Run);
        t.IsBackground = true;
        t.Start();
    }

    void Push(string file, string line)
    {
        lock (queue)
        {
            if (queue.Count < 2000) queue.Enqueue(new KeyValuePair<string, string>(file, line));
            Monitor.Pulse(queue);
        }
    }

    public void Measure(Sample s)
    {
        Push("readings-" + s.Time.ToString("yyyy-MM-dd") + ".csv", string.Join(";", new string[] {
            s.Time.ToString("HH:mm:ss"), s.RamFree.ToString(), s.CommitFree.ToString(), s.AppsMb.ToString(),
            N(s.Cpu), N(s.Gpu), N(s.GpuLoad), N(s.VramUsed), N(s.GpuAge) }));
    }
    static string N(int v) { return v < 0 ? "" : v.ToString(); }
    public void Event(string text) { Push("events.log", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text); }

    void Run()
    {
        while (true)
        {
            KeyValuePair<string, string> item;
            lock (queue)
            {
                while (queue.Count == 0) Monitor.Wait(queue);
                item = queue.Dequeue();
            }
            try
            {
                string p = System.IO.Path.Combine(dir, item.Key);
                bool fresh = !File.Exists(p);
                // WriteThrough: the last line survives a forced power-off.
                using (FileStream fs = new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough))
                {
                    string text = (fresh && item.Key.EndsWith(".csv") ? Header + "\r\n" : "") + item.Value + "\r\n";
                    byte[] b = new UTF8Encoding(fresh).GetBytes(text);
                    if (fresh) fs.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
                    fs.Write(b, 0, b.Length);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

