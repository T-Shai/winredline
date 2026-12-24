// Temperature sensors that work without administrator rights, whatever the PC.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

// ACPI thermal zones, exposed by Windows. The hottest one is used; some desktops have none.
class CpuSensor
{
    PerformanceCounter[] zones;

    public int Read()
    {
        if (zones == null)
        {
            const string cat = "Thermal Zone Information";
            zones = new PerformanceCounterCategory(cat).GetInstanceNames()
                .Select(n => new PerformanceCounter(cat, "High Precision Temperature", n, true)).ToArray();
        }
        int best = -1;
        foreach (PerformanceCounter z in zones)
        {
            int c = (int)Math.Round(z.NextValue() / 10.0 - 273.15);
            if (c > 0 && c < 130 && c > best) best = c;
        }
        return best;
    }
}

// NVIDIA cards through their driver; any other card through the interface Task Manager uses.
class GpuSensor
{
    public static bool SkipNvidia; // tests
    int source; // 0 = closed, 1 = NVIDIA, 2 = Windows
    IntPtr device;
    readonly List<uint> adapters = new List<uint>();

    public int Temp = -1, Load = -1, VramUsed = -1, VramTotal = -1;

    public bool Open()
    {
        Close();
        try
        {
            if (!SkipNvidia && Native.NvInit() == 0)
            {
                uint t;
                if (Native.NvDevice(0, out device) == 0 && Native.NvTemp(device, 0, out t) == 0) { source = 1; return true; }
                Native.NvShutdown();
            }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        try
        {
            Kmt.List(adapters);
            source = 2;
            if (Read()) return true;
        }
        catch (EntryPointNotFoundException) { }
        Close();
        return false;
    }

    public void Close()
    {
        if (source == 1) Native.NvShutdown();
        foreach (uint a in adapters) Kmt.Close(a);
        adapters.Clear();
        source = 0;
        Temp = Load = VramUsed = VramTotal = -1;
    }

    public bool Read()
    {
        if (source == 2)
        {
            int best = -1;
            foreach (uint a in adapters)
            {
                Kmt.Perf p = new Kmt.Perf();
                if (Kmt.Query(a, 62, ref p)) best = Math.Max(best, Sane(p.Temperature));
            }
            Temp = best;
            return best > 0;
        }
        uint t; Native.NvMem m; Native.NvUtil u;
        bool ok = Native.NvTemp(device, 0, out t) == 0;
        Temp = ok ? (int)t : -1;
        if (Native.NvMemInfo(device, out m) == 0) { VramTotal = (int)(m.Total >> 20); VramUsed = (int)(m.Used >> 20); }
        Load = Native.NvUtilization(device, out u) == 0 ? (int)u.Gpu : -1;
        return ok;
    }

    // Temperature at which this card slows itself down, 0 if unknown.
    public int Limit()
    {
        uint t;
        if (source == 1)
        {
            try { if (Native.NvThreshold(device, 1, out t) == 0 && t >= 75 && t <= 115) return (int)t; }
            catch (EntryPointNotFoundException) { }
        }
        int best = 0;
        foreach (uint a in adapters)
        {
            Kmt.Caps c = new Kmt.Caps();
            if (!Kmt.Query(a, 63, ref c)) continue;
            int v = Sane(c.TemperatureWarning);
            if (v < 75) v = Sane(c.TemperatureMax);
            if (v >= 75 && v > best) best = v;
        }
        return best;
    }

    static int Sane(uint tenths) { int c = (int)(tenths / 10); return c > 0 && c <= 115 ? c : -1; }
}

static class Kmt
{
    [StructLayout(LayoutKind.Sequential)] struct AdapterInfo { public uint Handle, LuidLow; public int LuidHigh; public uint Sources; public int Precise; }
    [StructLayout(LayoutKind.Sequential)] struct EnumArgs { public uint Count; public IntPtr Adapters; }
    [StructLayout(LayoutKind.Sequential)] struct QueryArgs { public uint Adapter; public int Type; public IntPtr Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)] struct CloseArgs { public uint Adapter; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Perf
    {
        public uint Index;
        public ulong MemFreq, MaxMemFreq, MaxMemFreqOc, MemBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerOverride;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct Caps
    {
        public uint Index;
        public ulong MaxMemBandwidth, MaxPcieBandwidth;
        public uint MaxFanRpm, TemperatureMax, TemperatureWarning;
    }

    [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref EnumArgs a);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref QueryArgs a);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref CloseArgs a);

    public static void List(List<uint> into)
    {
        int size = Marshal.SizeOf(typeof(AdapterInfo));
        EnumArgs a = new EnumArgs();
        if (D3DKMTEnumAdapters2(ref a) != 0 || a.Count == 0) return;
        a.Adapters = Marshal.AllocHGlobal(size * (int)a.Count);
        try
        {
            if (D3DKMTEnumAdapters2(ref a) != 0) return;
            for (int i = 0; i < a.Count; i++)
                into.Add(((AdapterInfo)Marshal.PtrToStructure(new IntPtr(a.Adapters.ToInt64() + i * size), typeof(AdapterInfo))).Handle);
        }
        finally { Marshal.FreeHGlobal(a.Adapters); }
    }

    public static bool Query<TData>(uint adapter, int type, ref TData data) where TData : struct
    {
        QueryArgs q = new QueryArgs();
        q.Adapter = adapter; q.Type = type;
        q.Size = (uint)Marshal.SizeOf(typeof(TData));
        q.Data = Marshal.AllocHGlobal((int)q.Size);
        try
        {
            Marshal.StructureToPtr(data, q.Data, false);
            if (D3DKMTQueryAdapterInfo(ref q) != 0) return false;
            data = (TData)Marshal.PtrToStructure(q.Data, typeof(TData));
            return true;
        }
        finally { Marshal.FreeHGlobal(q.Data); }
    }

    public static void Close(uint adapter) { CloseArgs c = new CloseArgs(); c.Adapter = adapter; D3DKMTCloseAdapter(ref c); }
}
