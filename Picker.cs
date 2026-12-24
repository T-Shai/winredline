// Picks the apps to watch, showing their RAM and graphics card use.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

// Windows per-process counters, the same ones Task Manager uses.
class GpuUse
{
    Dictionary<string, CounterSample> before = new Dictionary<string, CounterSample>();

    static int Pid(string instance)
    {
        string[] p = instance.Split('_');
        int id;
        return p.Length > 1 && int.TryParse(p[1], out id) ? id : -1;
    }

    public static Dictionary<int, int> MemoryMb()
    {
        Dictionary<int, int> r = new Dictionary<int, int>();
        try
        {
            InstanceDataCollection c = new PerformanceCounterCategory("GPU Process Memory").ReadCategory()["Dedicated Usage"];
            foreach (InstanceData d in c.Values) Add(r, Pid(d.InstanceName), (int)(d.RawValue >> 20));
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        return r;
    }

    // 3D load since the previous call: empty on the first call.
    public Dictionary<int, int> LoadPercent()
    {
        Dictionary<int, float> sum = new Dictionary<int, float>();
        Dictionary<string, CounterSample> now = new Dictionary<string, CounterSample>();
        try
        {
            InstanceDataCollection c = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Utilization Percentage"];
            foreach (InstanceData d in c.Values)
            {
                if (d.InstanceName.IndexOf("engtype_3d", StringComparison.OrdinalIgnoreCase) < 0) continue;
                now[d.InstanceName] = d.Sample;
                CounterSample old;
                if (!before.TryGetValue(d.InstanceName, out old)) continue;
                int id = Pid(d.InstanceName);
                float f;
                sum.TryGetValue(id, out f);
                sum[id] = f + CounterSample.Calculate(old, d.Sample);
            }
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        before = now;
        return sum.ToDictionary(x => x.Key, x => Math.Min(100, (int)Math.Round(x.Value)));
    }

    static void Add(Dictionary<int, int> d, int k, int v) { int o; d.TryGetValue(k, out o); d[k] = o + v; }
}

class Picker : Form
{
    class Use { public string App, Label; public int Ram, GpuMem, GpuLoad; }

    public string[] Chosen = new string[0];
    readonly DataGridView grid = new DataGridView();
    readonly string[] already;
    volatile bool stop;

    public Picker(float k, Font font, string[] watched)
    {
        already = watched;
        Color bg = Color.FromArgb(13, 13, 16), card = Color.FromArgb(24, 24, 29), ink = Color.FromArgb(236, 239, 244), line = Color.FromArgb(52, 52, 60);
        Text = L.T("Add apps");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size((int)(560 * k), (int)(500 * k));
        BackColor = bg; ForeColor = ink; Font = font;

        Label title = new Label();
        title.Text = L.T("Click a column to sort. Ctrl + click to select several.");
        title.SetBounds((int)(16 * k), (int)(14 * k), (int)(528 * k), (int)(24 * k));

        grid.SetBounds((int)(16 * k), (int)(44 * k), (int)(528 * k), (int)(388 * k));
        grid.BackgroundColor = card; grid.GridColor = line; grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ReadOnly = true; grid.RowHeadersVisible = false;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = grid.AllowUserToResizeColumns = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = (int)(32 * k);
        grid.RowTemplate.Height = (int)(28 * k);
        grid.DefaultCellStyle.BackColor = card; grid.DefaultCellStyle.ForeColor = ink;
        grid.DefaultCellStyle.SelectionBackColor = line; grid.DefaultCellStyle.SelectionForeColor = ink;
        grid.ColumnHeadersDefaultCellStyle.BackColor = line; grid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = line;
        AddColumn(L.T("App"), typeof(string), 208 * k, null);
        AddColumn("RAM", typeof(int), 100 * k, L.T("#,0 MB"));
        AddColumn(L.T("GPU memory"), typeof(int), 112 * k, L.T("#,0 MB"));
        AddColumn("GPU", typeof(int), 84 * k, "0 '%'");
        grid.CellDoubleClick += delegate(object o, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) Take(); };

        Button browse = Make(L.T("Choose a file…"), 16, 170, k, line, ink);
        browse.Click += delegate { Browse(); };
        Button add = Make(L.T("Add"), 424, 120, k, Color.FromArgb(214, 40, 30), Color.White);
        add.Click += delegate { Take(); };
        AcceptButton = add;
        Controls.AddRange(new Control[] { title, grid, browse, add });
    }

    void AddColumn(string name, Type type, float width, string format)
    {
        DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn();
        c.HeaderText = name; c.ValueType = type; c.Width = (int)width;
        c.SortMode = DataGridViewColumnSortMode.Programmatic;
        if (format != null)
        {
            c.DefaultCellStyle.Format = format;
            c.DefaultCellStyle.Alignment = c.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        }
        grid.Columns.Add(c);
    }

    int sortCol = 1;
    void Sort() { grid.Sort(grid.Columns[sortCol], sortCol == 0 ? ListSortDirection.Ascending : ListSortDirection.Descending); }

    static Button Make(string text, int x, int w, float k, Color back, Color fore)
    {
        Button b = new Button();
        b.Text = text;
        b.SetBounds((int)(x * k), (int)(448 * k), (int)(w * k), (int)(36 * k));
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.BackColor = back; b.ForeColor = fore;
        return b;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        grid.ColumnHeaderMouseClick += delegate(object o, DataGridViewCellMouseEventArgs a) { sortCol = a.ColumnIndex; Sort(); };
        Thread t = new Thread(Refresher);
        t.IsBackground = true;
        t.Start();
    }
    protected override void OnFormClosed(FormClosedEventArgs e) { stop = true; base.OnFormClosed(e); }

    void Refresher()
    {
        GpuUse gpu = new GpuUse();
        while (!stop)
        {
            List<Use> uses = Collect(gpu);
            try { if (!stop) Invoke((MethodInvoker)delegate { Fill(uses); }); }
            catch (InvalidOperationException) { return; }
            for (int i = 0; i < 20 && !stop; i++) Thread.Sleep(100);
        }
    }

    List<Use> Collect(GpuUse gpu)
    {
        Dictionary<int, int> mem = GpuUse.MemoryMb(), load = gpu.LoadPercent();
        Dictionary<string, Use> all = new Dictionary<string, Use>(StringComparer.OrdinalIgnoreCase);
        foreach (Process p in Process.GetProcesses())
            using (p)
            {
                string n = p.ProcessName;
                // Session 0 = Windows services.
                if (p.SessionId == 0 || Guard.IsProtected(n)) continue;
                string app = n + ".exe";
                if ((n.Equals("javaw", StringComparison.OrdinalIgnoreCase) || n.Equals("java", StringComparison.OrdinalIgnoreCase)) && Guard.IsMinecraft(p.Id) == true) app = "minecraft";
                if (already.Contains(app, StringComparer.OrdinalIgnoreCase)) continue;
                Use u;
                if (!all.TryGetValue(app, out u)) all[app] = u = new Use { App = app, Label = Target.LabelOf(app) };
                int v;
                u.Ram += (int)(p.WorkingSet64 >> 20);
                if (mem.TryGetValue(p.Id, out v)) u.GpuMem += v;
                if (load.TryGetValue(p.Id, out v)) u.GpuLoad = Math.Min(100, u.GpuLoad + v);
            }
        return all.Values.Where(u => u.Ram >= 50 || u.GpuMem >= 20 || u.GpuLoad > 0).ToList();
    }

    void Fill(List<Use> uses)
    {
        HashSet<string> selected = new HashSet<string>(grid.SelectedRows.Cast<DataGridViewRow>().Select(r => (string)r.Tag));
        int top = grid.FirstDisplayedScrollingRowIndex;
        Dictionary<string, Use> left = uses.ToDictionary(u => u.App, StringComparer.OrdinalIgnoreCase);
        for (int i = grid.Rows.Count - 1; i >= 0; i--)
        {
            Use u;
            string app = (string)grid.Rows[i].Tag;
            if (left.TryGetValue(app, out u)) { grid.Rows[i].SetValues(u.Label, u.Ram, u.GpuMem, u.GpuLoad); left.Remove(app); }
            else grid.Rows.RemoveAt(i);
        }
        foreach (Use u in left.Values) grid.Rows[grid.Rows.Add(u.Label, u.Ram, u.GpuMem, u.GpuLoad)].Tag = u.App;
        Sort();
        foreach (DataGridViewRow r in grid.Rows) r.Selected = selected.Contains((string)r.Tag);
        if (top > 0 && top < grid.Rows.Count) grid.FirstDisplayedScrollingRowIndex = top;
    }

    void Take()
    {
        Chosen = grid.SelectedRows.Cast<DataGridViewRow>().Select(r => (string)r.Tag).ToArray();
        if (Chosen.Length > 0) DialogResult = DialogResult.OK;
    }

    void Browse()
    {
        using (OpenFileDialog d = new OpenFileDialog())
        {
            d.Filter = L.T("Apps") + " (*.exe)|*.exe";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            string n = Path.GetFileNameWithoutExtension(d.FileName);
            if (Guard.IsProtected(n)) { MessageBox.Show(this, L.T("Windows needs this program, so WinRedline cannot close it."), "WinRedline"); return; }
            Chosen = new string[] { n + ".exe" };
            DialogResult = DialogResult.OK;
        }
    }
}
