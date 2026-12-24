// Settings, stored in winredline.ini next to the program.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

class Config
{
    // Metric indexes: 0 = free memory (MB), 1 = processor (C), 2 = graphics card (C).
    public static readonly string[] Keys = { "ram", "cpu", "gpu" };
    public static readonly int[] Lo = { 300, 75, 70 }, Hi = { 4000, 105, 105 }, Step = { 100, 1, 1 };
    public const int MaxApps = 6;

    public string File;
    public readonly int[] Warn = new int[3], Kill = new int[3];
    public readonly bool[] Close = new bool[3];
    public int RamSeconds = 3, TempSeconds = 20;
    public bool Sound = true;
    public string Language = "en";
    public volatile string[] Apps = new string[0];

    public Config() { Defaults(false); }

    // probe: ask the graphics card for its own limit.
    public void Defaults(bool probe)
    {
        Native.MemStatus m = new Native.MemStatus();
        m.Length = (uint)Marshal.SizeOf(typeof(Native.MemStatus));
        Native.GlobalMemoryStatusEx(ref m);
        int total = (int)(m.TotalPhys >> 20);
        // Warn at 10% free memory, close at 5%.
        Warn[0] = Clamp(total / 1000 * 100, 800, 4000);
        Kill[0] = Clamp(total / 2000 * 100, 400, 2000);
        // Processor: Windows does not give the limit. Intel chips slow down at about 100, AMD at about 95.
        int cpuMax = (Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "").Contains("AMD") ? 95 : 100;
        Warn[1] = cpuMax - 5; Kill[1] = cpuMax - 1;
        // Graphics card: just under the temperature where it slows itself down.
        int gpuMax = 0;
        if (probe)
        {
            GpuSensor s = new GpuSensor();
            if (s.Open()) { gpuMax = s.Limit(); s.Close(); }
        }
        // Some drivers report a physical maximum instead: stay below it.
        gpuMax = gpuMax == 0 ? 95 : Math.Min(gpuMax, 97);
        Kill[2] = Clamp(gpuMax - 2, Lo[2] + 5, Hi[2]);
        Warn[2] = Kill[2] - 5;
        Close[0] = Close[1] = Close[2] = true;
    }

    public static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }

    // The warning always comes before closing.
    public void SetWarn(int i, int v) { Warn[i] = i == 0 ? Clamp(v, Kill[0] + Step[0], Hi[0]) : Clamp(v, Lo[i], Kill[i] - Step[i]); }
    public void SetKill(int i, int v) { Kill[i] = i == 0 ? Clamp(v, Lo[0], Warn[0] - Step[0]) : Clamp(v, Warn[i] + Step[i], Hi[i]); }

    public static Config Load(string path, bool clamp)
    {
        Config c = new Config();
        c.File = path;
        if (!System.IO.File.Exists(path)) { c.Defaults(true); c.Save(); }
        else
            foreach (string line in System.IO.File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq < 1 || line.TrimStart().StartsWith("#")) continue;
                string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
                if (key == "apps")
                {
                    c.Apps = val.Split(';').Select(a => a.Trim()).Where(a => a.Length > 0 && !Guard.IsProtected(Path.GetFileNameWithoutExtension(a)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxApps).ToArray();
                    continue;
                }
                if (key == "language") { c.Language = val; continue; }
                int v;
                if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) continue;
                for (int i = 0; i < 3; i++)
                {
                    if (key == Keys[i] + "_warn") c.Warn[i] = v;
                    if (key == Keys[i] + "_close") c.Kill[i] = v;
                    if (key == Keys[i] + "_close_apps") c.Close[i] = v != 0;
                }
                if (key == "ram_seconds") c.RamSeconds = Clamp(v, 1, 30);
                if (key == "temp_seconds") c.TempSeconds = Clamp(v, 2, 120);
                if (key == "sound") c.Sound = v != 0;
            }
        if (clamp)
            for (int i = 0; i < 3; i++)
            {
                c.Kill[i] = i == 0 ? Clamp(c.Kill[0], Lo[0], Hi[0] - Step[0]) : Clamp(c.Kill[i], Lo[i] + Step[i], Hi[i]);
                c.SetWarn(i, c.Warn[i]);
            }
        return c;
    }

    public void Save()
    {
        List<string> l = new List<string>();
        l.Add("# WinRedline settings. Read at startup; the window changes them too.");
        l.Add("# ram = MB free, cpu and gpu = degrees C. *_seconds = how long over the limit before closing.");
        l.Add("apps=" + string.Join(";", Apps));
        for (int i = 0; i < 3; i++)
        {
            l.Add(Keys[i] + "_warn=" + Warn[i]);
            l.Add(Keys[i] + "_close=" + Kill[i]);
            l.Add(Keys[i] + "_close_apps=" + (Close[i] ? 1 : 0));
        }
        l.Add("ram_seconds=" + RamSeconds);
        l.Add("temp_seconds=" + TempSeconds);
        l.Add("sound=" + (Sound ? 1 : 0));
        l.Add("language=" + Language);
        try { System.IO.File.WriteAllLines(File, l.ToArray()); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
