// WinRedlineSetup.exe: installs WinRedline for the current user, no administrator rights needed.
// The app and its languages are embedded. A copy of this program stays in the folder as Uninstall.exe.
// /S = no questions (add /desktop for a desktop shortcut). --uninstall = remove. The program files are the only thing removed without asking.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("WinRedline Setup")]
[assembly: AssemblyProduct("WinRedline")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Setup
{
    const string Version = "1.0.0", RunName = "WinRedline", FilePrefix = "file:";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WinRedline";
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Dir = Path.Combine(Local, @"Programs\WinRedline"), DataDir = Path.Combine(Local, "WinRedline");
    static readonly string App = Path.Combine(Dir, "WinRedline.exe"), Remover = Path.Combine(Dir, "Uninstall.exe");
    static readonly string StartLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "WinRedline.lnk");
    static readonly string DeskLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WinRedline.lnk");

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        bool silent = args.Contains("/S");
        try
        {
            if (args.Contains("--uninstall")) return Uninstall(silent, args.Contains("--moved"));
            if (silent) { Install(args.Contains("/desktop"), null); return 0; }
            Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception e)
        {
            if (!silent) MessageBox.Show("WinRedline setup could not finish:\n\n" + e.Message, "WinRedline", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // autostart: null = leave as it is.
    public static void Install(bool desktop, bool? autostart)
    {
        StopRunning();
        long size = 0;
        Assembly me = Assembly.GetExecutingAssembly();
        foreach (string name in Payload())
        {
            string to = Path.Combine(Dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            using (Stream s = me.GetManifestResourceStream(FilePrefix + name))
            using (FileStream f = File.Create(to)) { s.CopyTo(f); size += f.Length; }
        }
        if (!string.Equals(Application.ExecutablePath, Remover, StringComparison.OrdinalIgnoreCase)) File.Copy(Application.ExecutablePath, Remover, true);
        size += new FileInfo(Remover).Length;

        Link(StartLink);
        if (desktop) Link(DeskLink);
        if (autostart.HasValue)
            using (RegistryKey r = Registry.CurrentUser.CreateSubKey(RunKey))
                if (autostart.Value) r.SetValue(RunName, "\"" + App + "\" --tray");
                else r.DeleteValue(RunName, false);
        using (RegistryKey r = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            r.SetValue("DisplayName", "WinRedline");
            r.SetValue("DisplayVersion", Version);
            r.SetValue("Publisher", "WinRedline");
            r.SetValue("DisplayIcon", App);
            r.SetValue("InstallLocation", Dir);
            r.SetValue("UninstallString", "\"" + Remover + "\" --uninstall");
            r.SetValue("QuietUninstallString", "\"" + Remover + "\" --uninstall /S");
            r.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
            r.SetValue("NoModify", 1, RegistryValueKind.DWord);
            r.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    public static bool AutostartOn() { using (RegistryKey r = Registry.CurrentUser.OpenSubKey(RunKey)) return r != null && r.GetValue(RunName) != null; }
    public static void Launch() { Process.Start("explorer.exe", "\"" + App + "\""); }

    static IEnumerable<string> Payload()
    {
        return Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith(FilePrefix)).Select(n => n.Substring(FilePrefix.Length));
    }

    static int Uninstall(bool silent, bool moved)
    {
        // A program cannot delete its own file: carry on from a copy in the temporary folder.
        if (!moved)
        {
            if (!silent && MessageBox.Show("Remove WinRedline from this PC?", "WinRedline", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
            string tmp = Path.Combine(Path.GetTempPath(), "WinRedlineUninstall.exe");
            File.Copy(Application.ExecutablePath, tmp, true);
            Process.Start(new ProcessStartInfo(tmp, "--uninstall --moved" + (silent ? " /S" : "")) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            return 0;
        }
        StopRunning();
        // Languages added by the user stay; only what setup installed goes away.
        foreach (string name in Payload()) Delete(Path.Combine(Dir, name));
        Delete(Remover);
        RemoveIfEmpty(Path.Combine(Dir, "lang"));
        RemoveIfEmpty(Dir);
        Delete(StartLink);
        Delete(DeskLink);
        using (RegistryKey r = Registry.CurrentUser.CreateSubKey(RunKey)) r.DeleteValue(RunName, false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        if (!silent && Directory.Exists(DataDir)
            && MessageBox.Show("Also delete your WinRedline settings and logs?", "WinRedline", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            string logs = Path.Combine(DataDir, "logs");
            if (Directory.Exists(logs)) foreach (string f in Directory.GetFiles(logs, "readings-*.csv")) Delete(f);
            Delete(Path.Combine(logs, "events.log"));
            RemoveIfEmpty(logs);
            Delete(Path.Combine(DataDir, "winredline.ini"));
            RemoveIfEmpty(DataDir);
        }
        if (!silent) MessageBox.Show("WinRedline has been removed.", "WinRedline");
        return 0;
    }

    // Asks the installed copy to quit, then insists. Other copies are left alone.
    static void StopRunning()
    {
        List<Process> mine = Process.GetProcessesByName("WinRedline").Where(p => string.Equals(PathOf(p), App, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0) return;
        EventWaitHandle quit;
        if (EventWaitHandle.TryOpenExisting("WinRedlineQuit", out quit)) quit.Set();
        foreach (Process p in mine) if (!p.WaitForExit(5000)) { p.Kill(); p.WaitForExit(5000); }
    }
    static string PathOf(Process p)
    {
        try { return p.MainModule.FileName; }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    // The folder may be held for a moment by the uninstaller that has just handed over.
    static void Delete(string file)
    {
        for (int i = 0; File.Exists(file); i++)
        {
            try { File.Delete(file); return; }
            catch (UnauthorizedAccessException) { if (i > 20) throw; }
            catch (IOException) { if (i > 20) throw; }
            Thread.Sleep(200);
        }
    }
    static void RemoveIfEmpty(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
        catch (IOException) { }
    }

    static void Link(string file)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(t);
        object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { file });
        Type l = link.GetType();
        l.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { App });
        l.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Dir });
        l.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Closes heavy apps before the PC freezes" });
        l.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        Marshal.FinalReleaseComObject(link);
        Marshal.FinalReleaseComObject(shell);
    }
}

class SetupForm : Form
{
    static readonly Color Bg = Color.FromArgb(13, 13, 16), Ink = Color.FromArgb(236, 239, 244), Dim = Color.FromArgb(152, 152, 162), Accent = Color.FromArgb(214, 40, 30);
    readonly float k;

    public SetupForm()
    {
        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        Text = "WinRedline Setup";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size((int)(460 * k), (int)(300 * k));
        BackColor = Bg; ForeColor = Ink;
        Font = new Font("Segoe UI", 13 * k, GraphicsUnit.Pixel);

        Label title = Put(new Label(), "Install WinRedline", 24, 22, 412, 34);
        title.Font = new Font("Segoe UI", 21 * k, FontStyle.Bold, GraphicsUnit.Pixel);
        Label text = Put(new Label(), "Warns you when memory runs low or the PC gets too hot, then closes the apps you chose before everything freezes.", 24, 64, 412, 44);
        text.ForeColor = Dim;
        CheckBox auto = Put(new CheckBox(), "Start with Windows", 26, 122, 400, 26);
        auto.Checked = Setup.AutostartOn();
        CheckBox desk = Put(new CheckBox(), "Create a desktop shortcut", 26, 152, 400, 26);
        CheckBox open = Put(new CheckBox(), "Open WinRedline when done", 26, 182, 400, 26);
        open.Checked = true;
        Label note = Put(new Label(), "Installed for you only. Remove it from Windows Settings > Apps.", 24, 262, 412, 22);
        note.ForeColor = Dim;
        Button go = Put(new Button(), "Install", 306, 218, 130, 36);
        go.FlatStyle = FlatStyle.Flat;
        go.FlatAppearance.BorderSize = 0;
        go.BackColor = Accent; go.ForeColor = Color.White;
        go.Click += delegate
        {
            go.Enabled = false;
            try
            {
                Setup.Install(desk.Checked, auto.Checked);
                if (open.Checked) Setup.Launch(); else MessageBox.Show(this, "WinRedline is installed. You will find it in the Start menu.", "WinRedline");
                Close();
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "Could not install WinRedline:\n\n" + e.Message, "WinRedline", MessageBoxButtons.OK, MessageBoxIcon.Error);
                go.Enabled = true;
            }
        };
        AcceptButton = go;
    }

    TControl Put<TControl>(TControl c, string text, int x, int y, int w, int h) where TControl : Control
    {
        c.Text = text;
        c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
        Controls.Add(c);
        return c;
    }
}
