// Main window, tray icon and program startup.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(13, 13, 16), CardBg = Color.FromArgb(24, 24, 29), Line = Color.FromArgb(52, 52, 60),
        Ink = Color.FromArgb(236, 239, 244), Dim = Color.FromArgb(152, 152, 162), Green = Color.FromArgb(74, 212, 128),
        Amber = Color.FromArgb(255, 184, 44), Red = Color.FromArgb(255, 66, 54);
    const int W = 1112, H = 620;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "WinRedline";

    readonly Guard guard;
    readonly Config cfg;
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly float k;
    readonly Font fTitle, fBig, fText, fSmall, fBold;
    int drag = -1;
    bool dragKill, quitting, told, autostart;

    static RectangleF Col(int i, float y, float h) { return new RectangleF(20 + i * 272, y, 256, h); }
    static RectangleF CardR(int i) { return Col(i, 76, 320); }
    static RectangleF Track(int i) { RectangleF c = CardR(i); return new RectangleF(c.X + 24, c.Y + 242, c.Width - 48, 24); }
    static RectangleF CloseT(int i) { RectangleF c = CardR(i); return new RectangleF(c.Right - 58, c.Bottom - 38, 40, 22); }
    static RectangleF AppX(int i) { return new RectangleF(CardR(3).Right - 38, 76 + 44 + i * 31, 22, 22); }
    static RectangleF Grow(RectangleF r) { r.Inflate(6, 5); return r; }
    static readonly RectangleF AddB = new RectangleF(852, 344, 224, 36), SoundT = new RectangleF(1036, 452, 40, 22), AutoT = new RectangleF(1036, 480, 40, 22), LangB = new RectangleF(976, 507, 100, 26),
        DefB = new RectangleF(852, 548, 108, 36), LogB = new RectangleF(968, 548, 108, 36);

    public MainForm(Guard g)
    {
        guard = g; cfg = g.Cfg;
        // Screen scaling, reduced if the window would not fit.
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        using (Graphics gr = Graphics.FromHwnd(IntPtr.Zero)) k = Math.Min(gr.DpiX / 96f, Math.Min(area.Width / (W + 20f), area.Height / (H + 45f)));
        fTitle = F(22, FontStyle.Bold | FontStyle.Italic); fBig = F(24, FontStyle.Bold); fText = F(13, FontStyle.Regular);
        fSmall = F(12, FontStyle.Regular); fBold = F(13, FontStyle.Bold);
        Text = "WinRedline";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size((int)(W * k), (int)(H * k));
        BackColor = Bg;
        DoubleBuffered = true;
        Icon = MakeIcon();
        autostart = ReadAutostart();

        FillMenu();
        tray = new NotifyIcon();
        tray.Icon = Icon;
        tray.Text = "WinRedline";
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        tray.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowWindow(); };

        guard.Notice += OnNotice;
        timer.Interval = 1000;
        timer.Tick += delegate { Tick(); };
        timer.Start();
    }

    void FillMenu()
    {
        menu.Items.Clear();
        menu.Items.Add(L.T("Open WinRedline"), null, delegate { ShowWindow(); });
        menu.Items.Add(L.T("Open logs"), null, delegate { OpenLogs(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Quit (stops protection)"), null, delegate { quitting = true; Close(); });
    }

    Font F(float px, FontStyle st) { return new Font("Segoe UI", px * k, st, GraphicsUnit.Pixel); }

    static Icon MakeIcon()
    {
        using (Bitmap b = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(b))
            using (SolidBrush disc = new SolidBrush(Bg))
            using (Pen rim = new Pen(Ink, 3.5f), zone = new Pen(Red, 3.5f), needle = new Pen(Red, 3.5f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                needle.StartCap = needle.EndCap = LineCap.Round;
                g.FillEllipse(disc, 0, 0, 31.5f, 31.5f);
                g.DrawArc(rim, 4, 4, 24, 24, 150, 160);
                g.DrawArc(zone, 4, 4, 24, 24, 318, 72);
                g.DrawLine(needle, 16, 17, 21.5f, 11);
            }
            return Icon.FromHandle(b.GetHicon()); // a single icon, kept until the program ends
        }
    }

    public void Quit() { quitting = true; Close(); }

    public void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DarkTitle(this);
    }
    static void DarkTitle(Form f)
    {
        int on = 1;
        try { Native.DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch (DllNotFoundException) { }
    }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); guard.WindowVisible = Visible; }
    protected override void OnResize(EventArgs e) { base.OnResize(e); if (guard != null) guard.WindowVisible = Visible && WindowState != FormWindowState.Minimized; }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!told) { told = true; tray.ShowBalloonTip(4000, L.T("WinRedline is still running"), L.T("Click the WinRedline icon near the clock to reopen the window."), ToolTipIcon.Info); }
            return;
        }
        tray.Visible = false;
        base.OnFormClosing(e);
    }

    void OnNotice(string text, int level)
    {
        if (!IsHandleCreated) return;
        try
        {
            BeginInvoke((MethodInvoker)delegate
            {
                if (level > 0)
                {
                    if (cfg.Sound) (level == 1 ? System.Media.SystemSounds.Exclamation : System.Media.SystemSounds.Hand).Play();
                    tray.ShowBalloonTip(6000, "WinRedline", text, ToolTipIcon.Warning);
                }
                Invalidate();
            });
        }
        catch (InvalidOperationException) { }
    }

    void Tick()
    {
        Sample[] h = guard.History();
        if (h.Length > 0)
        {
            Sample s = h[h.Length - 1];
            string t = "WinRedline - " + L.T("free RAM {0}", Go(s.RamFree)) + (s.Cpu > 0 ? ", CPU " + s.Cpu + "°" : "") + (s.Gpu > 0 ? ", GPU " + s.Gpu + "°" : "");
            tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
        }
        if (Visible) Invalidate();
    }

    static string Go(int mb) { return L.T("{0:0.0} GB", mb / 1024.0); }
    static string Val(int i, int v) { return i == 0 ? L.T("{0} MB", v) : v + " °C"; }

    // --- actions ----------------------------------------------------------
    static bool ReadAutostart()
    {
        using (RegistryKey r = Registry.CurrentUser.OpenSubKey(RunKey)) return r != null && r.GetValue(RunName) != null;
    }
    void FlipAutostart()
    {
        try
        {
            using (RegistryKey r = Registry.CurrentUser.CreateSubKey(RunKey))
                if (autostart) r.DeleteValue(RunName, false);
                else r.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --tray");
        }
        catch (UnauthorizedAccessException) { }
        autostart = ReadAutostart();
    }
    void PickLanguage()
    {
        ContextMenuStrip m = new ContextMenuStrip();
        foreach (string code in L.Available())
        {
            string c = code;
            ToolStripMenuItem item = new ToolStripMenuItem(L.NameOf(c), null, delegate { SetLanguage(c); });
            item.Checked = c == L.Current;
            m.Items.Add(item);
        }
        m.Show(this, new Point((int)(LangB.X * k), (int)(LangB.Bottom * k)));
    }
    void SetLanguage(string code)
    {
        L.Use(code);
        cfg.Language = L.Current;
        cfg.Save();
        FillMenu();
        Tick();
    }
    void OpenLogs() { Process.Start("explorer.exe", "\"" + guard.Log.Dir + "\""); }

    void AddApps()
    {
        using (Picker p = new Picker(k, fText, cfg.Apps))
        {
            DarkTitle(p);
            if (p.ShowDialog(this) == DialogResult.OK)
                cfg.Apps = cfg.Apps.Concat(p.Chosen).Distinct(StringComparer.OrdinalIgnoreCase).Take(Config.MaxApps).ToArray();
        }
        cfg.Save();
    }

    void DragTo(float x)
    {
        RectangleF t = Track(drag);
        float f = Math.Max(0, Math.Min(1, (x - t.X) / t.Width));
        if (drag == 0) f = 1 - f; // memory: the right end is the least free memory, like the red zone of the dial
        int lo = Config.Lo[drag], st = Config.Step[drag], v = lo + (int)Math.Round(f * (Config.Hi[drag] - lo) / st) * st;
        if (dragKill) cfg.SetKill(drag, v); else cfg.SetWarn(drag, v);
        Invalidate();
    }
    static float Pos(int i, int v)
    {
        RectangleF t = Track(i);
        float f = Math.Max(0, Math.Min(1, (v - Config.Lo[i]) / (float)(Config.Hi[i] - Config.Lo[i])));
        return t.X + (i == 0 ? 1 - f : f) * t.Width;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        PointF p = new PointF(e.X / k, e.Y / k);
        for (int i = 0; i < 3; i++)
        {
            if (Grow(Track(i)).Contains(p))
            {
                // Grab the nearest handle.
                float w = Pos(i, cfg.Warn[i]), c = Pos(i, cfg.Kill[i]);
                dragKill = Math.Abs(p.X - c) < Math.Abs(p.X - w);
                drag = i;
                return;
            }
            if (Grow(CloseT(i)).Contains(p)) cfg.Close[i] = !cfg.Close[i];
        }
        string[] apps = cfg.Apps;
        for (int i = 0; i < apps.Length; i++)
            if (AppX(i).Contains(p)) { string gone = apps[i]; cfg.Apps = apps.Where(a => a != gone).ToArray(); break; }
        if (AddB.Contains(p) && apps.Length < Config.MaxApps) { AddApps(); Invalidate(); return; }
        if (Grow(SoundT).Contains(p)) { cfg.Sound = !cfg.Sound; if (cfg.Sound) System.Media.SystemSounds.Exclamation.Play(); }
        if (Grow(AutoT).Contains(p)) FlipAutostart();
        if (DefB.Contains(p)) cfg.Defaults(true);
        if (LogB.Contains(p)) OpenLogs();
        if (LangB.Contains(p)) PickLanguage();
        cfg.Save();
        Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        PointF p = new PointF(e.X / k, e.Y / k);
        if (drag >= 0) { DragTo(p.X); return; }
        bool hot = AddB.Contains(p) || LangB.Contains(p) || DefB.Contains(p) || LogB.Contains(p) || Grow(SoundT).Contains(p) || Grow(AutoT).Contains(p);
        for (int i = 0; i < 3; i++) hot |= Grow(Track(i)).Contains(p) || Grow(CloseT(i)).Contains(p);
        for (int i = 0; i < cfg.Apps.Length; i++) hot |= AppX(i).Contains(p);
        Cursor = hot ? Cursors.Hand : Cursors.Default;
    }
    protected override void OnMouseUp(MouseEventArgs e) { if (drag >= 0) { drag = -1; cfg.Save(); } }

    // --- drawing -----------------------------------------------------------
    static void Fill(Graphics g, RectangleF r, float d, Color c)
    {
        using (GraphicsPath p = new GraphicsPath())
        using (SolidBrush b = new SolidBrush(c))
        {
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            g.FillPath(b, p);
        }
    }
    // Fonts are already scaled to the screen: draw text without the transform.
    void Write(Graphics g, string t, Font f, Color c, float x, float y, float w, StringAlignment a)
    {
        GraphicsState st = g.Save();
        g.ResetTransform();
        using (SolidBrush b = new SolidBrush(c))
        using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
        {
            sf.Alignment = a;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            g.DrawString(t, f, b, new RectangleF(x * k, y * k, w * k, f.Height * 1.2f), sf);
        }
        g.Restore(st);
    }
    static void Toggle(Graphics g, RectangleF r, bool on)
    {
        Fill(g, r, r.Height, on ? Ink : Line);
        float d = r.Height - 6;
        using (SolidBrush b = new SolidBrush(on ? Bg : Dim)) g.FillEllipse(b, on ? r.Right - d - 3 : r.X + 3, r.Y + 3, d, d);
    }
    void Button(Graphics g, RectangleF r, string t, bool enabled)
    {
        Fill(g, r, 8, Line);
        Write(g, t, fBold, enabled ? Ink : Dim, r.X, r.Y + 9, r.Width, StringAlignment.Center);
    }
    static void Dot(Graphics g, Color c, float x, float y, float d) { using (SolidBrush b = new SolidBrush(c)) g.FillEllipse(b, x, y, d, d); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.ScaleTransform(k, k);
        Sample[] h = guard.History();
        Sample s = new Sample();
        if (h.Length > 0) s = h[h.Length - 1]; else { s.Cpu = s.Gpu = s.VramUsed = s.GpuLoad = -1; }
        Target[] open = guard.Targets;

        // Name, with the red line it is called after.
        float half = g.MeasureString("Win", fTitle, 999, StringFormat.GenericTypographic).Width / k;
        Write(g, "Win", fTitle, Ink, 20, 20, 200, StringAlignment.Near);
        Write(g, "Redline", fTitle, Red, 20 + half, 20, 200, StringAlignment.Near);
        using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(19, 0, W - 38, 1), Red, Color.FromArgb(0, Red), 0f)) g.FillRectangle(b, 20, 60, W - 40, 2);

        string st = guard.Closing ? L.T("Closing an app") : open.Length > 0 ? L.T("Protection on") : cfg.Apps.Length == 0 ? L.T("No app selected") : L.T("Waiting for your apps");
        Dot(g, guard.Closing ? Red : open.Length > 0 ? Green : cfg.Apps.Length == 0 ? Amber : Dim, 862, 30, 10);
        Write(g, st, fText, Ink, 878, 26, 214, StringAlignment.Near);

        float total = Math.Max(1, s.RamTotal);
        Card(g, 0, L.T("Memory"), Go(s.RamFree), L.T("free of {0}", Go(s.RamTotal)), h.Select(x => 1 - x.RamFree / total).ToArray(),
            s.RamTotal > 0 ? 1 - s.RamFree / total : -1, 1 - cfg.Warn[0] / total, 1 - cfg.Kill[0] / total);
        Card(g, 1, L.T("Processor"), s.Cpu > 0 ? s.Cpu + " °C" : "—", s.Cpu > 0 ? L.T("motherboard sensor") : L.T("sensor unavailable"), h.Select(x => Heat(x.Cpu)).ToArray(),
            Heat(s.Cpu), Heat(cfg.Warn[1]), Heat(cfg.Kill[1]));
        string vram = s.VramUsed >= 0 ? L.T("memory {0} / {1}", Go(s.VramUsed), Go(s.VramTotal)) + (s.GpuLoad >= 0 ? L.T(", load {0}%", s.GpuLoad) : "") : s.Gpu > 0 ? L.T("driver sensor") : L.T("sensor unavailable");
        Card(g, 2, L.T("Graphics card"), s.Gpu > 0 ? s.Gpu + " °C" : "—", vram, h.Select(x => Heat(x.Gpu)).ToArray(),
            Heat(s.Gpu), Heat(cfg.Warn[2]), Heat(cfg.Kill[2]));

        RectangleF a = CardR(3);
        Fill(g, a, 10, CardBg);
        Write(g, L.T("Apps to close"), fBold, Dim, a.X + 16, a.Y + 14, 220, StringAlignment.Near);
        string[] apps = cfg.Apps;
        if (apps.Length == 0) Write(g, L.T("None yet."), fText, Dim, a.X + 16, a.Y + 46, 220, StringAlignment.Near);
        for (int i = 0; i < apps.Length; i++)
        {
            float y = a.Y + 44 + i * 31;
            Target t = open.FirstOrDefault(o => o.App == apps[i]);
            Dot(g, t != null ? Green : Line, a.X + 18, y + 7, 8);
            Write(g, Target.LabelOf(apps[i]), fText, t != null ? Ink : Dim, a.X + 34, y + 1, 100, StringAlignment.Near);
            Write(g, t != null ? Go(t.Mb) : L.T("not running"), fText, Dim, a.X + 134, y + 1, 80, StringAlignment.Far);
            RectangleF x = AppX(i);
            using (Pen p = new Pen(Dim, 1.6f)) { g.DrawLine(p, x.X + 7, x.Y + 7, x.Right - 7, x.Bottom - 7); g.DrawLine(p, x.Right - 7, x.Y + 7, x.X + 7, x.Bottom - 7); }
        }
        Button(g, AddB, apps.Length < Config.MaxApps ? L.T("Add an app") : L.T("Limit reached"), apps.Length < Config.MaxApps);

        Fill(g, new RectangleF(20, 412, 800, 188), 10, CardBg);
        Write(g, L.T("Events"), fBold, Dim, 38, 426, 300, StringAlignment.Near);
        string[] ev = guard.Events();
        if (ev.Length == 0) Write(g, L.T("Nothing to report yet."), fText, Dim, 38, 456, 480, StringAlignment.Near);
        for (int i = 0; i < Math.Min(5, ev.Length); i++) Write(g, ev[i], fText, i == 0 ? Ink : Dim, 38, 456 + i * 27, 764, StringAlignment.Near);

        Fill(g, Col(3, 412, 188), 10, CardBg);
        Write(g, L.T("Options"), fBold, Dim, 852, 426, 200, StringAlignment.Near);
        Write(g, L.T("Warning sound"), fText, Ink, 852, 454, 180, StringAlignment.Near);
        Toggle(g, SoundT, cfg.Sound);
        Write(g, L.T("Start with Windows"), fText, Ink, 852, 482, 180, StringAlignment.Near);
        Toggle(g, AutoT, autostart);
        Write(g, L.T("Language"), fText, Ink, 852, 510, 110, StringAlignment.Near);
        Fill(g, LangB, 8, Line);
        Write(g, L.NameOf(L.Current), fText, Ink, LangB.X, LangB.Y + 3, LangB.Width, StringAlignment.Center);
        Button(g, DefB, L.T("Defaults"), true);
        Button(g, LogB, L.T("Logs"), true);
    }

    static float Heat(int c) { return c <= 0 ? -1 : Math.Max(0, Math.Min(1, (c - 30) / 80f)); } // dial from 30 to 110 degrees

    // One rev counter. Values go from 0 to 1 along the dial, -1 = unknown.
    void Card(Graphics g, int i, string title, string value, string sub, float[] hist, float now, float warn, float kill)
    {
        RectangleF c = CardR(i);
        Color red = cfg.Close[i] ? Red : Dim;
        Color col = now < 0 ? Dim : now >= kill ? red : now >= warn ? Amber : Ink;
        Fill(g, c, 10, CardBg);
        Write(g, title, fBold, Dim, c.X + 18, c.Y + 14, c.Width - 36, StringAlignment.Near);

        float x = c.X + c.Width / 2, y = c.Y + 126;
        Arc(g, x, y, 78, 0, warn, 7, Line);
        Arc(g, x, y, 78, warn, kill, 7, Amber);
        Arc(g, x, y, 78, kill, 1, 7, red);
        for (int n = 0; n <= 8; n++)
        {
            float f = n / 8f;
            using (Pen p = new Pen(f >= kill ? red : f >= warn ? Amber : Dim, 1.6f)) g.DrawLine(p, OnDial(x, y, 64, f), OnDial(x, y, 70, f));
        }
        if (now >= 0)
        {
            Arc(g, x, y, 78, 0, now, 3, Color.FromArgb(200, col));
            using (Pen p = new Pen(Red, 3.5f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Triangle; g.DrawLine(p, OnDial(x, y, 47, now), OnDial(x, y, 75, now)); }
        }
        Write(g, value, fBig, col, x - 60, y - 19, 120, StringAlignment.Center);
        Write(g, sub, fSmall, Dim, c.X + 8, c.Y + 174, c.Width - 16, StringAlignment.Center);

        // Last three minutes.
        RectangleF r = new RectangleF(c.X + 24, c.Y + 197, c.Width - 48, 18);
        List<PointF> pts = new List<PointF>();
        for (int n = 0; n < hist.Length; n++)
            if (hist[n] >= 0) pts.Add(new PointF(r.Right - (hist.Length - 1 - n) * r.Width / 179f, r.Bottom - hist[n] * r.Height));
        if (pts.Count > 1) using (Pen p = new Pen(Color.FromArgb(170, col), 1.5f)) { p.LineJoin = LineJoin.Round; g.DrawLines(p, pts.ToArray()); }

        Write(g, L.T("Warn at {0}", Val(i, cfg.Warn[i])), fText, Amber, c.X + 16, c.Y + 220, 120, StringAlignment.Near);
        Write(g, L.T("Close at {0}", Val(i, cfg.Kill[i])), fText, red, c.Right - 136, c.Y + 220, 120, StringAlignment.Far);
        RectangleF t = Track(i);
        float cy = t.Y + t.Height / 2, pw = Pos(i, cfg.Warn[i]), pk = Pos(i, cfg.Kill[i]);
        Bar(g, t.X, pw, cy, Line);
        Bar(g, pw, pk, cy, Color.FromArgb(150, Amber));
        Bar(g, pk, t.Right, cy, Color.FromArgb(150, red));
        Dot(g, Amber, pw - 8, cy - 8, 16);
        Dot(g, red, pk - 8, cy - 8, 16);
        Write(g, L.T("Close apps"), fText, cfg.Close[i] ? Ink : Dim, c.X + 16, c.Bottom - 37, 180, StringAlignment.Near);
        Toggle(g, CloseT(i), cfg.Close[i]);
    }

    // The dial runs clockwise over 240 degrees, starting at the lower left.
    static PointF OnDial(float x, float y, float r, float f)
    {
        double a = (150 + 240 * f) * Math.PI / 180;
        return new PointF(x + r * (float)Math.Cos(a), y + r * (float)Math.Sin(a));
    }
    static void Arc(Graphics g, float x, float y, float r, float from, float to, float width, Color c)
    {
        if (to - from > 0.001f) using (Pen p = new Pen(c, width)) g.DrawArc(p, x - r, y - r, 2 * r, 2 * r, 150 + 240 * from, 240 * (to - from));
    }
    static void Bar(Graphics g, float x1, float x2, float y, Color c) { if (x2 > x1) using (Pen p = new Pen(c, 4)) g.DrawLine(p, x1, y, x2, y); }

    public void SaveShots(string file)
    {
        Shot(this, file);
        Picker p = new Picker(k, fText, cfg.Apps);
        p.Show(this);
        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
        t.Interval = 7000;
        t.Tick += delegate { Shot(p, Path.ChangeExtension(file, null) + "-add.png"); Environment.Exit(0); };
        t.Start();
    }
    static void Shot(Form f, string file)
    {
        using (Bitmap b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(file); }
    }
}

static class Program
{
    static string Arg(string[] a, string name)
    {
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    // Installed: settings and logs go to the user's folder. Portable: next to the program, if winredline.ini is there.
    static string SettingsFile()
    {
        string here = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "winredline.ini");
        if (File.Exists(here)) return here;
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinRedline");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "winredline.ini");
    }

    // Shows what this PC exposes, to help someone whose sensors are missing.
    static void DumpSensors(string file)
    {
        List<string> o = new List<string>();
        try { o.Add("cpu " + new CpuSensor().Read()); } catch (Exception e) { o.Add("cpu " + e.Message); }
        foreach (bool skip in new bool[] { false, true })
        {
            GpuSensor.SkipNvidia = skip;
            GpuSensor s = new GpuSensor();
            bool ok = s.Open() && s.Read();
            o.Add("gpu " + (skip ? "windows" : "nvidia first") + ": found=" + ok + " temp=" + s.Temp + " limit=" + s.Limit() + " load=" + s.Load + " vram=" + s.VramUsed + "/" + s.VramTotal);
            s.Close();
        }
        File.WriteAllLines(file, o.ToArray());
    }

    // --sensors file: writes the sensor readings and exits. --quit: closes the running copy.
    // --tray: start without a window. For tests: --config file (unrestricted limits), --capture image.png
    [STAThread]
    static void Main(string[] args)
    {
        string config = Arg(args, "--config"), capture = Arg(args, "--capture");
        string sensors = Arg(args, "--sensors");
        if (sensors != null) { DumpSensors(sensors); return; }
        if (Array.IndexOf(args, "--quit") >= 0)
        {
            EventWaitHandle q;
            if (EventWaitHandle.TryOpenExisting("WinRedlineQuit", out q)) q.Set();
            return;
        }
        string path = config != null ? Path.GetFullPath(config) : SettingsFile();

        Mutex mutex = null;
        EventWaitHandle wake = null, quit = null;
        if (config == null)
        {
            bool first;
            mutex = new Mutex(true, "WinRedlineSingleInstance", out first);
            wake = new EventWaitHandle(false, EventResetMode.AutoReset, "WinRedlineWake");
            quit = new EventWaitHandle(false, EventResetMode.AutoReset, "WinRedlineQuit");
            if (!first) { wake.Set(); return; } // already running: show its window
        }

        Native.SetProcessDPIAware();
        Application.EnableVisualStyles();
        Journal log = new Journal(Path.Combine(Path.GetDirectoryName(path), "logs"));
        AppDomain.CurrentDomain.UnhandledException += delegate(object o, UnhandledExceptionEventArgs e) { log.Event("Error: " + e.ExceptionObject); Thread.Sleep(300); };

        // Stay responsive when memory runs out: high priority and memory kept in RAM.
        Process me = Process.GetCurrentProcess();
        me.PriorityClass = ProcessPriorityClass.High;
        if (!Native.SetProcessWorkingSetSizeEx(me.Handle, new IntPtr(40L << 20), new IntPtr(200L << 20), 1))
            log.Event("Memory reservation refused, harmless");

        Config cfg = Config.Load(path, config == null);
        L.Use(cfg.Language);
        Guard guard = new Guard(cfg, log);
        MainForm form = new MainForm(guard);
        IntPtr handle = form.Handle; // creates the window even when hidden, so it can receive alerts
        log.Event("WinRedline started");
        guard.Start();
        if (Array.IndexOf(args, "--tray") < 0) form.ShowWindow();

        if (wake != null)
        {
            Thread t = new Thread(delegate() { 
                while (true)
                {
                    if (WaitHandle.WaitAny(new WaitHandle[] { wake, quit }) == 1) { form.BeginInvoke((MethodInvoker)form.Quit); return; }
                    form.BeginInvoke((MethodInvoker)form.ShowWindow);
                }
            });
            t.IsBackground = true;
            t.Start();
        }
        if (capture != null)
        {
            System.Windows.Forms.Timer c = new System.Windows.Forms.Timer();
            c.Interval = 14000;
            c.Tick += delegate { c.Stop(); form.SaveShots(capture); };
            c.Start();
        }
        form.FormClosed += delegate { log.Event("WinRedline stopped"); Thread.Sleep(300); Application.Exit(); };
        Application.Run();
        GC.KeepAlive(mutex);
    }
}
