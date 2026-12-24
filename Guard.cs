// Watching and deciding: finds the chosen apps, reads the sensors, closes the hungriest one.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

class Target
{
    public string App;   // "minecraft" or "name.exe"
    public string Label;
    public Process[] Procs = new Process[0];
    public int Mb, GpuMb;

    public static string LabelOf(string app)
    {
        if (app == "minecraft") return "Minecraft";
        string n = app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app.Substring(0, app.Length - 4) : app;
        return n.Length > 0 ? char.ToUpper(n[0]) + n.Substring(1) : app;
    }
}

class Guard
{
    public readonly Config Cfg;
    public readonly Journal Log;
    public volatile bool WindowVisible;
    public event Action<string, int> Notice; // text, level: 0 = info, 1 = warning, 2 = closing

    readonly object sync = new object();
    readonly List<Sample> history = new List<Sample>();
    readonly List<string> events = new List<string>();
    const int HistoryMax = 180;

    volatile Target[] targets = new Target[0]; // chosen apps that are running
    volatile bool closing;
    volatile int cpu = -1, gpu = -1, gpuLoad = -1, vramUsed = -1, vramTotal = -1;
    long gpuTick; // Stopwatch, last driver reply
    volatile bool gpuActive;
    readonly HashSet<int> notGame = new HashSet<int>(), refused = new HashSet<int>();
    static readonly Regex GameArgs = new Regex(@"--gameDir|--assetIndex|net\.minecraft\.client", RegexOptions.IgnoreCase);

    // Closing these would break the session or Windows: never accepted, even typed by hand in the file.
    static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso", "svchost", "fontdrvhost",
        "dwm", "explorer", "sihost", "taskhostw", "ctfmon", "conhost", "dllhost", "runtimebroker", "spoolsv", "audiodg", "msmpeng",
        "startmenuexperiencehost", "shellexperiencehost", "searchhost", "textinputhost", "applicationframehost", "logonui",
        "systemsettings", "nvdisplay.container", "winredline" };
    public static bool IsProtected(string processName) { return Protected.Contains(processName); }

    public Guard(Config c, Journal j) { Cfg = c; Log = j; }

    public Target[] Targets { get { return targets; } }
    public bool Closing { get { return closing; } }
    public Sample[] History() { lock (sync) return history.ToArray(); }
    public string[] Events() { lock (sync) return events.ToArray(); }

    public void Start()
    {
        Spawn(WatchLoop, ThreadPriority.Highest);
        Spawn(CpuLoop, ThreadPriority.Normal);
        Spawn(GpuLoop, ThreadPriority.Normal);
        Spawn(FindLoop, ThreadPriority.Normal);
    }
    static void Spawn(ThreadStart f, ThreadPriority p)
    {
        Thread t = new Thread(f);
        t.IsBackground = true;
        t.Priority = p;
        t.Start();
    }

    void Say(string text, int level)
    {
        Log.Event(text);
        lock (sync)
        {
            events.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "   " + text);
            if (events.Count > 20) events.RemoveAt(20);
        }
        Action<string, int> n = Notice;
        if (n != null) n(text, level);
    }

    // --- finding the apps ----------------------------------------
    void FindLoop()
    {
        while (true)
        {
            try { Find(); }
            catch (Exception e) { Log.Event("Looking for apps: " + e.Message); }
            Thread.Sleep(targets.Length > 0 ? 2000 : 4000);
        }
    }

    void Find()
    {
        string[] apps = Cfg.Apps;
        Target[] old = targets;
        Dictionary<string, List<Process>> found = new Dictionary<string, List<Process>>();
        HashSet<int> alive = new HashSet<int>();
        foreach (Process p in Process.GetProcesses())
        {
            alive.Add(p.Id);
            string app = Match(p, apps);
            bool kept = false;
            if (app != null)
            {
                Target before = old.FirstOrDefault(t => t.App == app);
                Process known = before == null ? null : before.Procs.FirstOrDefault(q => q.Id == p.Id && !Exited(q));
                Process use = known ?? p;
                if (known != null || Hold(p, app))
                {
                    if (!found.ContainsKey(app)) found[app] = new List<Process>();
                    found[app].Add(use);
                    kept = known == null;
                }
            }
            if (!kept) p.Dispose();
        }
        notGame.IntersectWith(alive);
        refused.IntersectWith(alive);

        List<Target> now = new List<Target>();
        foreach (string app in apps)
        {
            Target before = old.FirstOrDefault(t => t.App == app);
            if (!found.ContainsKey(app)) continue;
            Target n = new Target();
            n.App = app; n.Label = Target.LabelOf(app); n.Procs = found[app].ToArray();
            n.Mb = Measure(n);
            now.Add(n);
            if (before == null) Say(L.T("{0} detected, now protected", n.Label), 0);
        }
        if (now.Count > 1)
        {
            Dictionary<int, int> gpuMb = GpuUse.MemoryMb();
            foreach (Target t in now) { int v; foreach (Process p in t.Procs) if (gpuMb.TryGetValue(p.Id, out v)) t.GpuMb += v; }
        }
        targets = now.ToArray();
        foreach (Target t in old)
            if (!found.ContainsKey(t.App) && apps.Contains(t.App)) Say(L.T("{0} has closed", t.Label), 0);
    }

    // Holding the process open avoids closing another program that reuses its id.
    bool Hold(Process p, string app)
    {
        try { IntPtr h = p.Handle; return !p.HasExited; }
        catch (InvalidOperationException) { return false; }
        catch (Win32Exception)
        {
            if (refused.Add(p.Id)) Say(L.T("Windows denies access to {0} (running as administrator?)", Target.LabelOf(app)), 0);
            return false;
        }
    }

    string Match(Process p, string[] apps)
    {
        string name = p.ProcessName;
        if (IsProtected(name)) return null;
        foreach (string a in apps)
        {
            if (a != "minecraft") { if (string.Equals(a, name + ".exe", StringComparison.OrdinalIgnoreCase)) return a; continue; }
            if (!name.Equals("javaw", StringComparison.OrdinalIgnoreCase) && !name.Equals("java", StringComparison.OrdinalIgnoreCase)) continue;
            Target mc = targets.FirstOrDefault(t => t.App == "minecraft");
            if (mc != null && mc.Procs.Any(q => q.Id == p.Id && !Exited(q))) return a;
            if (notGame.Contains(p.Id)) continue;
            bool? game = IsMinecraft(p.Id);
            if (game == true) return a;
            if (game == false) notGame.Add(p.Id);
        }
        return null;
    }

    // Every Java program is called javaw.exe: Minecraft is the one told apart by its arguments. null = unknown.
    public static bool? IsMinecraft(int pid)
    {
        string args = CommandLine(pid);
        if (args == null) return null;
        return GameArgs.IsMatch(args);
    }

    // The command line holds the player's session token: it is tested, never kept.
    static string CommandLine(int pid)
    {
        using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
            foreach (ManagementObject o in s.Get())
                using (o) return o["CommandLine"] as string;
        return null;
    }

    static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
        catch (Win32Exception) { return true; }
    }

    static int Measure(Target t)
    {
        long sum = 0;
        foreach (Process p in t.Procs)
        {
            try
            {
                Native.ProcMem m = new Native.ProcMem();
                m.Size = (uint)Marshal.SizeOf(typeof(Native.ProcMem));
                if (!Exited(p) && Native.K32GetProcessMemoryInfo(p.Handle, ref m, m.Size)) sum += (long)m.WorkingSet.ToUInt64();
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
        return (int)(sum >> 20);
    }

    // --- sensors ----------------------------------------------------------
    void CpuLoop()
    {
        CpuSensor sensor = new CpuSensor();
        bool told = false;
        while (true)
        {
            try { cpu = sensor.Read(); }
            catch (Exception e)
            {
                if (!told) { told = true; Log.Event("Processor sensor: " + e.Message); }
                cpu = -1;
                sensor = new CpuSensor();
                Thread.Sleep(60000);
            }
            Thread.Sleep(1000);
        }
    }

    void GpuLoop()
    {
        GpuSensor sensor = new GpuSensor();
        bool open = false;
        while (true)
        {
            // With no watched app and no window, let the card sleep (battery).
            bool want = targets.Length > 0 || WindowVisible;
            if (want && !open)
            {
                open = sensor.Open();
                if (!open) { Thread.Sleep(20000); continue; }
                Interlocked.Exchange(ref gpuTick, Stopwatch.GetTimestamp());
                gpuActive = true;
            }
            else if (!want && open) { sensor.Close(); open = gpuActive = false; }
            if (open && sensor.Read()) Interlocked.Exchange(ref gpuTick, Stopwatch.GetTimestamp());
            gpu = sensor.Temp; gpuLoad = sensor.Load; vramTotal = sensor.VramTotal; vramUsed = sensor.VramUsed;
            Thread.Sleep(1000);
        }
    }

    // --- decision ---------------------------------------------------------
    class Rule { public double Over; public bool Warned; }

    void WatchLoop()
    {
        Rule ram = new Rule(), cpuR = new Rule(), gpuR = new Rule();
        bool gpuLost = false;
        long last = Stopwatch.GetTimestamp();
        DateTime nextIdleLog = DateTime.MinValue, nextSample = DateTime.MinValue;
        while (true)
        {
            long now = Stopwatch.GetTimestamp();
            double dt = Math.Min(2.0, (now - last) / (double)Stopwatch.Frequency);
            last = now;
            Sample s = Read();

            Target biggest = null;
            foreach (Target t in targets)
            {
                t.Mb = Measure(t);
                s.AppsMb += t.Mb;
                if (t.Mb > 0 && (biggest == null || t.Mb > biggest.Mb)) biggest = t;
            }

            // Graphics card too hot: close whichever app uses it most.
            Target hungriest = biggest;
            foreach (Target t in targets) if (t.Mb > 0 && (hungriest == null || t.GpuMb > hungriest.GpuMb)) hungriest = t;

            if (s.Time >= nextSample)
            {
                nextSample = s.Time.AddMilliseconds(950);
                lock (sync) { history.Add(s); if (history.Count > HistoryMax) history.RemoveAt(0); }
                if (biggest != null || s.Time >= nextIdleLog) { Log.Measure(s); nextIdleLog = s.Time.AddSeconds(30); }
            }

            if (biggest == null) { ram = new Rule(); cpuR = new Rule(); gpuR = new Rule(); gpuLost = false; }
            else if (closing) { ram.Over = cpuR.Over = gpuR.Over = 0; }
            else
            {
                int free = Math.Min(s.RamFree, s.CommitFree);
                Check(biggest, ram, dt, free < Cfg.Kill[0], free < Cfg.Warn[0], free > Cfg.Warn[0] + 300,
                    Cfg.RamSeconds, Cfg.Close[0], L.T("memory almost full, {0} MB free", free), true);
                Check(biggest, cpuR, dt, s.Cpu >= Cfg.Kill[1], s.Cpu >= Cfg.Warn[1], s.Cpu < Cfg.Warn[1] - 4,
                    Cfg.TempSeconds, Cfg.Close[1], L.T("processor at {0} °C", s.Cpu), false);
                bool stale = s.GpuAge > 5;
                Check(hungriest, gpuR, dt, !stale && s.Gpu >= Cfg.Kill[2], !stale && s.Gpu >= Cfg.Warn[2], s.Gpu < Cfg.Warn[2] - 4,
                    Cfg.TempSeconds, Cfg.Close[2], L.T("graphics card at {0} °C", s.Gpu), false);
                if (stale && !gpuLost) { gpuLost = true; Say(L.T("The graphics card has not responded for {0} s", s.GpuAge), 1); }
                if (!stale) gpuLost = false;
            }
            // The lower the memory, the more often we look.
            Thread.Sleep(biggest != null && s.RamFree < Cfg.Kill[0] + 1000 ? 250 : 1000);
        }
    }

    Sample Read()
    {
        Native.MemStatus m = new Native.MemStatus();
        m.Length = (uint)Marshal.SizeOf(typeof(Native.MemStatus));
        Native.GlobalMemoryStatusEx(ref m);
        Sample s = new Sample();
        s.Time = DateTime.Now;
        s.RamFree = (int)(m.AvailPhys >> 20);
        s.RamTotal = (int)(m.TotalPhys >> 20);
        s.CommitFree = (int)(m.AvailPage >> 20);
        s.Cpu = cpu; s.Gpu = gpu; s.GpuLoad = gpuLoad; s.VramUsed = vramUsed; s.VramTotal = vramTotal;
        s.GpuAge = gpuActive ? (int)((Stopwatch.GetTimestamp() - Interlocked.Read(ref gpuTick)) / Stopwatch.Frequency) : -1;
        return s;
    }

    void Check(Target victim, Rule r, double dt, bool over, bool warn, bool calm, int seconds, bool close, string what, bool urgent)
    {
        r.Over = over ? r.Over + dt : 0;
        if (warn && !r.Warned) { r.Warned = true; Say(L.T("Warning: {0}", what), 1); }
        else if (calm) r.Warned = false;
        if (over && close && !closing && r.Over >= seconds)
        {
            closing = true;
            Say(L.T("Closing {0}: {1}", victim.Label, what), 2);
            Thread t = new Thread(delegate() { CloseApp(victim, urgent); });
            t.IsBackground = true;
            t.Priority = ThreadPriority.Highest;
            t.Start();
        }
    }

    // Ask nicely first (the app can save), then force it if that drags on.
    void CloseApp(Target v, bool urgent)
    {
        try
        {
            bool asked = false;
            foreach (Process p in v.Procs)
                try { p.Refresh(); asked |= p.CloseMainWindow(); } catch (InvalidOperationException) { }
            Stopwatch w = Stopwatch.StartNew();
            while (asked && !v.Procs.All(Exited))
            {
                Sample s = Read();
                int free = Math.Min(s.RamFree, s.CommitFree);
                bool critical = urgent && free < Cfg.Kill[0] / 3;
                bool stillLow = urgent && free < Cfg.Kill[0];
                if (critical || w.Elapsed.TotalSeconds > (stillLow ? 10 : 60)) break;
                Thread.Sleep(200);
            }
            bool forced = false;
            foreach (Process p in v.Procs)
            {
                if (Exited(p)) continue;
                try { p.Kill(); forced = true; }
                catch (InvalidOperationException) { }
                catch (Win32Exception e) { if (!Exited(p)) Say(L.T("Could not close {0}: {1}", v.Label, e.Message), 2); }
            }
            if (forced) Say(L.T("{0} was too slow to close, so it was forced to stop", v.Label), 2);
        }
        finally
        {
            Thread.Sleep(3000); // let the memory come back before judging again
            closing = false;
        }
    }
}
