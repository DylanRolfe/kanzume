// Kanzume: blocks distracting sites until a self-set timer runs out.
// Kanzume.exe            timer window (no admin needed once installed)
// Kanzume.exe /install   copy to Program Files and register the SYSTEM task (admin)
// Kanzume.exe /uninstall remove everything; refused while a block is running (admin)
// Kanzume.exe /enforce   background enforcer, started by Task Scheduler as SYSTEM
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Kanzume")]
[assembly: System.Reflection.AssemblyProduct("Kanzume")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

static class Program
{
    public const int MaxMinutes = 24 * 60; // a block can't be cancelled, so keep mistakes short
    const string TaskName = "Kanzume";
    const string Begin = "# BEGIN Kanzume", End = "# END Kanzume";
    // Whole sites, used for the browser policies (these cover every subdomain).
    static readonly string[] Sites = { "instagram.com", "instagr.am", "snapchat.com", "tiktok.com", "youtube.com", "youtu.be", "youtube-nocookie.com", "youtubekids.com" };
    // The hosts file has no wildcards, so common subdomains are listed.
    static readonly string[] HostNames = (
        "instagram.com www.instagram.com m.instagram.com i.instagram.com help.instagram.com about.instagram.com instagr.am www.instagr.am " +
        "snapchat.com www.snapchat.com web.snapchat.com accounts.snapchat.com story.snapchat.com map.snapchat.com t.snapchat.com app.snapchat.com " +
        "tiktok.com www.tiktok.com m.tiktok.com vm.tiktok.com vt.tiktok.com us.tiktok.com " +
        "youtube.com www.youtube.com m.youtube.com music.youtube.com studio.youtube.com tv.youtube.com kids.youtube.com gaming.youtube.com " +
        "youtu.be www.youtu.be youtube-nocookie.com www.youtube-nocookie.com youtubekids.com www.youtubekids.com").Split(' ');

#if TEST
    static readonly string Dir = Environment.GetEnvironmentVariable("FL_TEST_DIR");
    static readonly string HostsPath = Path.Combine(Dir, "hosts");
    static readonly RegistryKey PolicyRoot = Registry.CurrentUser;
    static readonly string[] PolicyKeys = { @"Software\KanzumeTest\Chrome" };
    const double SecondsPerMinute = 1;
#else
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kanzume");
    static readonly string HostsPath = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");
    static readonly RegistryKey PolicyRoot = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
    static readonly string[] PolicyKeys = { @"SOFTWARE\Policies\Google\Chrome", @"SOFTWARE\Policies\Microsoft\Edge", @"SOFTWARE\Policies\BraveSoftware\Brave" };
    const double SecondsPerMinute = 60;
#endif
    static readonly string ExePath = Path.Combine(Dir, "Kanzume.exe");
    static readonly string StatePath = Path.Combine(Dir, "state.txt");
    static readonly string RequestPath = Path.Combine(Dir, "request.txt");
    static readonly string LogPath = Path.Combine(Dir, "log.txt");
    static string ShortcutPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Kanzume.lnk"); } }
    static readonly Encoding Raw = Encoding.GetEncoding(28591); // keeps every byte unchanged

    [DllImport("kernel32.dll")] static extern ulong GetTickCount64(); // counts sleep, ignores clock changes
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        if (mode == "/enforce") { try { Enforce(); return 0; } catch (Exception e) { Log(e.ToString()); return 1; } }
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        try
        {
            if (mode == "/install") { Install(); return 0; }
            if (mode == "/uninstall") { return Uninstall(); }
#if !TEST
            bool installed = File.Exists(ExePath);
            if (!installed || InstalledVersion() < typeof(Program).Assembly.GetName().Version)
            {
                string ask = installed ? "Update Kanzume to the new version? Windows will ask for admin approval." : "Kanzume needs admin approval once, to set itself up. Continue?";
                if (MessageBox.Show(ask, "Kanzume", MessageBoxButtons.OKCancel) != DialogResult.OK) return 0;
                if (RunElevated("/install") != 0) return 1;
            }
            // Always run the installed copy, so a pinned icon points at the right file.
            if (!string.Equals(Application.ExecutablePath, ExePath, StringComparison.OrdinalIgnoreCase)) { Process.Start(ExePath); return 0; }
#endif
            var form = new MainForm();
#if TEST
            if (mode == "/shot") { form.SaveShot(args[1], args[2], int.Parse(args[3])); return 0; }
            if (mode == "/parse")
            {
                var o = new StringBuilder();
                foreach (string x in args[2].Split('|')) o.AppendLine(x + " = " + MainForm.Parse(x));
                File.WriteAllText(args[1], o.ToString()); return 0;
            }
#endif
            Application.Run(form);
            return 0;
        }
        catch (Exception e) { MessageBox.Show(e.Message, "Kanzume"); return 1; }
    }

    // ---------- lock state ----------
    class State { public double Remaining; public DateTime Wall; public ulong Tick; public string Boot; }

    static string BootId()
    {
        object v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", "BootId", null);
        return v == null ? "?" : v.ToString();
    }

    static string ReadShared(string path)
    {
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var r = new StreamReader(f, Raw, false)) return r.ReadToEnd();
    }

    // Seconds left. Within one boot this uses uptime, so changing the clock does nothing.
    // After a restart it uses the clock, so time spent switched off counts.
    public static double ReadRemaining()
    {
        try
        {
            string[] p = ReadShared(StatePath).Trim().Split(';');
            if (p.Length != 4) return 0;
            double rem = double.Parse(p[0], CultureInfo.InvariantCulture);
            var wall = new DateTime(long.Parse(p[1]), DateTimeKind.Utc);
            ulong tick = ulong.Parse(p[2]), now = GetTickCount64();
            double gap = p[3] == BootId() && now >= tick ? (now - tick) / 1000.0 : Math.Max(0, (DateTime.UtcNow - wall).TotalSeconds);
            return Math.Max(0, Math.Min(rem, MaxMinutes * 60.0) - gap);
        }
        catch (Exception) { return 0; } // unreadable state means unlocked, never stuck
    }

    static void WriteState(FileStream f, State s)
    {
        byte[] b = Encoding.ASCII.GetBytes(string.Format(CultureInfo.InvariantCulture, "{0:0.0};{1};{2};{3}", s.Remaining, s.Wall.Ticks, s.Tick, s.Boot).PadRight(80));
        f.Position = 0; f.Write(b, 0, b.Length); f.SetLength(b.Length); f.Flush(true);
    }

    // The window can only ask for minutes. A request can lengthen a block, never shorten it.
    static double TakeRequest()
    {
        try
        {
            using (var f = new FileStream(RequestPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (f.Length == 0) return 0;
                var b = new byte[16]; int n = f.Read(b, 0, b.Length); f.SetLength(0);
                int m;
                if (!int.TryParse(Encoding.ASCII.GetString(b, 0, n).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out m)) return 0;
                return m >= 1 && m <= MaxMinutes ? m * SecondsPerMinute : 0;
            }
        }
        catch (IOException) { return 0; }
    }

    // ---------- enforcer ----------
    static void Enforce()
    {
        double rem = Math.Max(ReadRemaining(), TakeRequest());
        if (rem <= 0) { Unblock(); return; }

        string boot = BootId();
        FileStream hosts = null;
        using (var sf = new FileStream(StatePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            var s = new State { Remaining = rem, Wall = DateTime.UtcNow, Tick = GetTickCount64(), Boot = boot };
            WriteState(sf, s);
            Try(delegate { Protect(true); });
            ulong last = s.Tick; int loop = 0;
            while (rem > 0)
            {
                if (hosts == null)
                    Try(delegate
                    {
                        SetHosts(true);
                        hosts = new FileStream(HostsPath, FileMode.Open, FileAccess.Read, FileShare.Read); // nobody can edit it meanwhile
                    });
                if (loop++ % 10 == 0) Try(delegate { SetPolicies(true); });
                Thread.Sleep(1000);
                ulong now = GetTickCount64();
                rem -= (now - last) / 1000.0; last = now;
                double req = TakeRequest();
                DateTime wall = DateTime.UtcNow;
                bool clockMoved = Math.Abs((wall - s.Wall).TotalSeconds - (now - s.Tick) / 1000.0) > 2;
                if (req > rem || clockMoved || now - s.Tick > 10000)
                {
                    rem = Math.Max(rem, req);
                    s.Remaining = Math.Max(0, rem); s.Wall = wall; s.Tick = now;
                    WriteState(sf, s);
                }
            }
            sf.SetLength(0);
        }
        if (hosts != null) hosts.Dispose();
        Unblock();
    }

    static void Unblock()
    {
        Try(delegate { SetHosts(false); });
        Try(delegate { SetPolicies(false); });
        Try(delegate { Protect(false); });
    }

    static void Try(Action a) { try { a(); } catch (Exception e) { Log(e.Message); } }

    static void Log(string m)
    {
        try
        {
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 200000) File.Delete(LogPath);
            File.AppendAllText(LogPath, DateTime.Now.ToString("s") + " " + m + "\r\n");
        }
        catch (Exception) { }
    }

    static void SetHosts(bool block)
    {
        string old = File.Exists(HostsPath) ? Raw.GetString(File.ReadAllBytes(HostsPath)) : "";
        string text = Regex.Replace(old, "(?s)(\r\n)?" + Regex.Escape(Begin) + ".*?" + Regex.Escape(End) + "(\r\n)?", "");
        if (block)
        {
            var sb = new StringBuilder(text).Append("\r\n" + Begin + "\r\n");
            foreach (string h in HostNames) sb.Append("0.0.0.0 " + h + "\r\n:: " + h + "\r\n");
            text = sb.Append(End + "\r\n").ToString();
        }
        if (text == old) return;
        if (File.Exists(HostsPath)) File.SetAttributes(HostsPath, FileAttributes.Normal);
        File.WriteAllBytes(HostsPath, Raw.GetBytes(text));
#if !TEST
        Run("ipconfig.exe", "/flushdns");
#endif
    }

    // Chrome, Edge and Brave URLBlocklist policy. Values 9101+ are ours; others are left alone.
    static void SetPolicies(bool block)
    {
        foreach (string k in PolicyKeys)
        {
            string path = k + @"\URLBlocklist";
            if (block)
            {
                using (RegistryKey key = PolicyRoot.CreateSubKey(path))
                    for (int i = 0; i < Sites.Length; i++)
                        if ((key.GetValue((9101 + i).ToString()) as string) != Sites[i]) key.SetValue((9101 + i).ToString(), Sites[i]);
                continue;
            }
            bool empty;
            using (RegistryKey key = PolicyRoot.OpenSubKey(path, true))
            {
                if (key == null) continue;
                bool ours = false;
                for (int i = 0; i < Sites.Length; i++)
                    if ((key.GetValue((9101 + i).ToString()) as string) == Sites[i]) { key.DeleteValue((9101 + i).ToString()); ours = true; }
                empty = ours && key.ValueCount == 0 && key.SubKeyCount == 0;
            }
            if (!empty) continue;
            PolicyRoot.DeleteSubKey(path, false);
            using (RegistryKey parent = PolicyRoot.OpenSubKey(k)) empty = parent != null && parent.ValueCount == 0 && parent.SubKeyCount == 0;
            if (empty) PolicyRoot.DeleteSubKey(k, false);
        }
    }

    // While locked, admins can read but not change the app's files or its task. Relaxed when time is up.
    static void Protect(bool locked)
    {
#if !TEST
        string want = locked ? "locked" : "open", flag = Path.Combine(Dir, "protection.txt");
        if (!locked && File.Exists(flag) && File.ReadAllText(flag) == want) return;
        File.WriteAllText(flag, want);
        var sec = new DirectorySecurity();
        sec.SetSecurityDescriptorSddlForm("D:P(A;OICI;FA;;;SY)(A;OICI;" + (locked ? "0x1200a9" : "FA") + ";;;BA)(A;OICI;0x1200a9;;;BU)", AccessControlSections.Access);
        sec.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        Directory.SetAccessControl(Dir, sec);
        SetTaskSecurity(locked);
#endif
    }

    static void SetTaskSecurity(bool locked)
    {
        dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        svc.Connect();
        // Ordinary users may start the task (that is how the window begins a block), nothing else.
        svc.GetFolder("\\").GetTask(TaskName).SetSecurityDescriptor("D:P(A;;FA;;;SY)(A;;" + (locked ? "GRGX" : "FA") + ";;;BA)(A;;GRGX;;;AU)", 0x10);
    }

    // ---------- window actions ----------
    public static void StartBlock(int minutes)
    {
        using (var f = new FileStream(RequestPath, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            byte[] b = Encoding.ASCII.GetBytes(minutes.ToString(CultureInfo.InvariantCulture));
            f.SetLength(0); f.Write(b, 0, b.Length);
        }
#if TEST
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, "/enforce") { UseShellExecute = false });
#else
        Run("schtasks.exe", "/run /tn " + TaskName); // if this fails, the task's one-minute trigger picks it up
#endif
    }

    static int Run(string exe, string args)
    {
        var i = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), args) { UseShellExecute = false, CreateNoWindow = true };
        using (Process p = Process.Start(i)) { p.WaitForExit(); return p.ExitCode; }
    }

    static int RunElevated(string arg)
    {
        try
        {
            using (Process p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, arg) { Verb = "runas", UseShellExecute = true })) { p.WaitForExit(); return p.ExitCode; }
        }
        catch (System.ComponentModel.Win32Exception) { return 1; }
    }

    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Kanzume";

    static Version InstalledVersion()
    {
        try { return System.Reflection.AssemblyName.GetAssemblyName(ExePath).Version; } catch (Exception) { return new Version(0, 0); }
    }

    // Windows lets a running exe be renamed but not overwritten.
    static void ReplaceExe()
    {
        int me = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcessesByName("Kanzume"))
            if (p.Id != me && p.MainWindowHandle != IntPtr.Zero) { p.CloseMainWindow(); p.WaitForExit(3000); }
        string old = ExePath + "." + DateTime.Now.Ticks + ".old";
        if (File.Exists(ExePath)) File.Move(ExePath, old);
        try { File.Copy(Application.ExecutablePath, ExePath); }
        catch (Exception) { if (File.Exists(old) && !File.Exists(ExePath)) File.Move(old, ExePath); throw; }
        foreach (string f in Directory.GetFiles(Dir, "*.old")) { try { File.Delete(f); } catch (Exception) { } }
    }

    static void Install()
    {
        if (ReadRemaining() > 0) throw new Exception("A block is running. Try again when it ends.");
        Directory.CreateDirectory(Dir);
        if (!string.Equals(Application.ExecutablePath, ExePath, StringComparison.OrdinalIgnoreCase)) ReplaceExe();
        File.WriteAllText(RequestPath, "");
        FileSecurity fs = File.GetAccessControl(RequestPath);
        fs.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.Read | FileSystemRights.Write, AccessControlType.Allow));
        File.SetAccessControl(RequestPath, fs);

        string xml = Path.Combine(Dir, "task.xml");
        File.WriteAllText(xml, @"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers>
    <BootTrigger><Enabled>true</Enabled></BootTrigger>
    <TimeTrigger><Repetition><Interval>PT1M</Interval></Repetition><StartBoundary>2020-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger>
  </Triggers>
  <Principals><Principal id=""Author""><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
  </Settings>
  <Actions Context=""Author""><Exec><Command>""" + System.Security.SecurityElement.Escape(ExePath) + @"""</Command><Arguments>/enforce</Arguments></Exec></Actions>
</Task>", Encoding.Unicode);
        if (Run("schtasks.exe", "/create /f /tn " + TaskName + " /xml \"" + xml + "\"") != 0) throw new Exception("Windows refused to create the background task.");
        SetTaskSecurity(false);

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = shell.CreateShortcut(ShortcutPath);
        link.TargetPath = ExePath; link.Save();

        using (RegistryKey k = PolicyRoot.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "Kanzume"); k.SetValue("DisplayIcon", ExePath);
            k.SetValue("DisplayVersion", typeof(Program).Assembly.GetName().Version.ToString(2));
            k.SetValue("UninstallString", "\"" + ExePath + "\" /uninstall");
            k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
        }
    }

    static int Uninstall()
    {
        if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return RunElevated("/uninstall");
        if (ReadRemaining() > 0) { MessageBox.Show("A block is running. You can uninstall when it ends.", "Kanzume"); return 1; }
        Run("schtasks.exe", "/delete /f /tn " + TaskName);
        SetHosts(false); SetPolicies(false);
        File.Delete(ShortcutPath);
        PolicyRoot.DeleteSubKey(UninstallKey, false);
        MessageBox.Show("Kanzume is removed.", "Kanzume");
        // This exe can't delete itself while running, so the folder goes a moment after it closes.
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"" + Dir + "\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
        return 0;
    }
}

// The underlined time. Click it, or press Enter on it, to type a new one.
class TimeText : Control
{
    public string[] Lines = new string[0];
    public float LineHeight;
    public TimeText()
    {
        SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = true; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.PushButton;
    }
    protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        for (int i = 0; i < Lines.Length; i++)
        {
            float w = MainForm.DrawLine(e.Graphics, Lines[i], Font, ForeColor, 0, i * LineHeight);
            float t = Math.Max(2, LineHeight / 17);
            using (var b = new SolidBrush(ForeColor)) e.Graphics.FillRectangle(b, 0, (i + 1) * LineHeight + t, w, Focused ? t : t * 0.6f);
        }
    }
}

class MainForm : Form
{
    enum View { Set, Confirm, Starting, Locked }
    static readonly Color Pale = Color.FromArgb(0xE3, 0xED, 0xE4), Deep = Color.FromArgb(0x0E, 0x3B, 0x2E);
    const string Hint = "Try 45 min, 1h 30m or 3 hours";
    readonly float S; // display scale
    readonly Font big, body;
    readonly TimeText time = new TimeText();
    readonly TextBox edit = new TextBox();
    readonly Button go, back;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    int minutes = 60;
    View view = View.Set;
    DateTime giveUp;
    string[] lines = new string[0];
    string sub = "";

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    public MainForm()
    {
        using (Graphics g = CreateGraphics()) S = g.DpiX / 96f;
        AutoScaleMode = AutoScaleMode.None; DoubleBuffered = true;
        Text = "Kanzume"; ClientSize = new Size(P(360), P(420));
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        using (Stream i = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico")) if (i != null) Icon = new Icon(i);
        big = Pick(48, "Segoe UI Variable Display Semib", "Segoe UI Semibold");
        body = Pick(15, "Segoe UI Variable Text", "Segoe UI");

        go = MakeButton(); back = MakeButton();
        time.Font = big; time.LineHeight = P(53); time.AccessibleName = "Block length";
        time.Click += delegate { BeginEdit(); };
        time.KeyDown += delegate(object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { BeginEdit(); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Up) Step(1);
            else if (e.KeyCode == Keys.Down) Step(-1);
        };
        time.MouseWheel += delegate(object o, MouseEventArgs e) { Step(Math.Sign(e.Delta)); };
        edit.Visible = false; edit.BorderStyle = BorderStyle.None; edit.Font = Pick(34, "Segoe UI Variable Display Semib", "Segoe UI Semibold");
        edit.BackColor = Pale; edit.ForeColor = Deep; edit.MaxLength = 30; edit.AccessibleName = "Block length";
        edit.TextChanged += delegate { int m = Parse(edit.Text); SetSub(m > 0 ? Free(m * 60) : m < 0 ? "The longest block is 24 hours" : Hint); };
        edit.KeyDown += delegate(object o, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (Parse(edit.Text) > 0) { EndEdit(true); go.Focus(); } }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndEdit(false); time.Focus(); }
        };
        edit.LostFocus += delegate { EndEdit(true); };
        go.Click += delegate
        {
            if (view == View.Set) { Show(View.Confirm); back.Focus(); }
            else if (view == View.Confirm) Start();
        };
        back.Click += delegate { Show(View.Set); time.Focus(); };
        Controls.Add(time); Controls.Add(edit); Controls.Add(go); Controls.Add(back);
        ActiveControl = go;

        Tick();
        timer.Interval = 500; timer.Tick += delegate { Tick(); }; timer.Start();
    }

    int P(float v) { return (int)Math.Round(v * S); }

    Font Pick(float px, params string[] names)
    {
        foreach (string n in names)
        {
            var f = new Font(n, px * S, FontStyle.Regular, GraphicsUnit.Pixel);
            if (string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase)) return f;
            f.Dispose();
        }
        return new Font("Segoe UI", px * S, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    Button MakeButton()
    {
        var b = new Button { FlatStyle = FlatStyle.Flat, Font = Pick(16, "Segoe UI Semibold"), Height = P(46), Top = P(346), Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0;
        return b;
    }

    public static float DrawLine(Graphics g, string text, Font font, Color color, float x, float y)
    {
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using (var b = new SolidBrush(color)) g.DrawString(text, font, b, x, y, StringFormat.GenericTypographic);
        return g.MeasureString(text, font, 10000, StringFormat.GenericTypographic).Width;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        for (int i = 0; i < lines.Length; i++) DrawLine(e.Graphics, lines[i], big, ForeColor, P(28), P(24) + i * P(53));
        DrawLine(e.Graphics, sub, body, ForeColor, P(29), view == View.Locked ? P(370) : P(314));
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); PaintTitleBar(); }

    // Windows 11 can match the title bar to the window. Windows 10 ignores this.
    void PaintTitleBar()
    {
        if (!IsHandleCreated) return;
        int back = ColorTranslator.ToWin32(BackColor), fore = ColorTranslator.ToWin32(ForeColor);
        try { DwmSetWindowAttribute(Handle, 35, ref back, 4); DwmSetWindowAttribute(Handle, 36, ref fore, 4); } catch (Exception) { }
    }

    // "1h 30m", "45 min", "1 day", "1:30". Returns 0 if it isn't a time with a unit, -1 if it is over the limit.
    public static int Parse(string text)
    {
        text = text.Trim().ToLowerInvariant();
        double total = 0;
        Match c = Regex.Match(text, @"^(\d{1,3}):([0-5]\d)$");
        if (c.Success) total = int.Parse(c.Groups[1].Value) * 60 + int.Parse(c.Groups[2].Value);
        else
        {
            const string part = @"(\d{1,5}(?:\.\d{1,2})?)\s*(days?|d|hours?|hrs?|h|minutes?|mins?|m)";
            if (!Regex.IsMatch(text, "^" + part + @"(?:(?:\s|,|and)*" + part + ")*$")) return 0;
            foreach (Match m in Regex.Matches(text, part))
                total += double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * (m.Groups[2].Value[0] == 'd' ? 1440 : m.Groups[2].Value[0] == 'h' ? 60 : 1);
        }
        total = Math.Round(total);
        return total > Program.MaxMinutes ? -1 : total >= 1 ? (int)total : 0;
    }

    static string[] Words(int m)
    {
        var w = new System.Collections.Generic.List<string>();
        int[] n = { m / 1440, m / 60 % 24, m % 60 }; string[] u = { "day", "hour", "minute" };
        for (int i = 0; i < 3; i++) if (n[i] > 0) w.Add(n[i] + " " + u[i] + (n[i] == 1 ? "" : "s"));
        return w.ToArray();
    }

    static string Free(double seconds)
    {
        DateTime t = DateTime.Now.AddSeconds(seconds); int d = (t.Date - DateTime.Today).Days;
        return "Free again " + (d == 0 ? "at " + t.ToString("t") : d == 1 ? "tomorrow at " + t.ToString("t") : t.ToString("dddd d MMMM") + ", " + t.ToString("t"));
    }

    void SetSub(string t) { if (sub != t) { sub = t; Invalidate(); } }

    void SetLines(string[] l) { if (string.Join("\n", l) != string.Join("\n", lines)) { lines = l; Invalidate(); } }

    void Step(int dir)
    {
        if (view != View.Set || dir == 0) return;
        int step = minutes + dir > 240 ? 60 : 15;
        minutes = Math.Max(15, Math.Min(Program.MaxMinutes, (dir > 0 ? minutes / step + 1 : (minutes - 1) / step) * step));
        Show(View.Set);
    }

    void BeginEdit()
    {
        if (view != View.Set) return;
        edit.SetBounds(P(28), P(24) + 2 * P(53) + P(6), P(312), edit.PreferredHeight);
        edit.Text = string.Join(" ", Words(minutes));
        time.Visible = false; edit.Visible = true; edit.Focus(); edit.SelectAll();
        SetSub(Hint);
    }

    void EndEdit(bool keep)
    {
        if (!edit.Visible) return;
        int m = Parse(edit.Text);
        if (keep && m > 0) minutes = m;
        edit.Visible = false;
        Show(View.Set);
    }

    void Show(View v)
    {
        view = v;
        bool dark = v == View.Locked;
        if (BackColor != (dark ? Deep : Pale) || ForeColor != (dark ? Pale : Deep)) { BackColor = dark ? Deep : Pale; ForeColor = dark ? Pale : Deep; PaintTitleBar(); }
        if (v != View.Locked)
        {
            string[] w = Words(minutes);
            var all = new System.Collections.Generic.List<string>(v == View.Set ? new[] { "Block it", "all for" } : new[] { "No undo", "for" });
            if (v != View.Set) all.AddRange(w);
            SetLines(all.ToArray()); SetSub(Free(minutes * 60));
            time.Lines = w; time.BackColor = Pale; time.ForeColor = Deep; time.AccessibleDescription = string.Join(" ", w);
            time.SetBounds(P(28), P(24) + 2 * P(53), P(312), w.Length * P(53) + P(10)); time.Invalidate();
        }
        time.Visible = v == View.Set && !edit.Visible;
        go.Visible = v != View.Locked; go.Enabled = v != View.Starting;
        go.Text = v == View.Set ? "Block" : v == View.Confirm ? "Yes, block" : "Starting..."; 
        go.BackColor = Deep; go.ForeColor = Pale; go.SetBounds(P(28), P(346), v == View.Set ? P(104) : P(136), P(46));
        back.Visible = v == View.Confirm; back.Text = "Go back"; back.BackColor = Pale; back.ForeColor = Deep; back.SetBounds(P(176), P(346), P(104), P(46));
        AccessibleDescription = string.Join(" ", lines) + ". " + sub;
    }

    void Tick()
    {
        double left = Program.ReadRemaining();
        if (left > 0)
        {
            edit.Visible = false;
            if (view != View.Locked) Show(View.Locked);
            var w = new System.Collections.Generic.List<string>(left > 60 ? Words((int)Math.Ceiling(left / 60)) : new[] { Math.Ceiling(left) + (Math.Ceiling(left) == 1 ? " second" : " seconds") });
            w.Add("to go");
            SetLines(w.ToArray()); SetSub(Free(left));
        }
        else if (view == View.Locked) Show(View.Set);
        else if (view == View.Starting) { if (DateTime.Now > giveUp) { Show(View.Set); MessageBox.Show(this, "The block didn't start. Restart your PC, or reinstall Kanzume, then try again.", "Kanzume"); } }
        else if (!edit.Visible) Show(view); // keeps "Free again" up to date
    }

    void Start()
    {
        try { Program.StartBlock(minutes); giveUp = DateTime.Now.AddSeconds(75); Show(View.Starting); }
        catch (Exception e) { Show(View.Set); MessageBox.Show(this, "Couldn't start the block: " + e.Message, "Kanzume"); }
    }

#if TEST
    public void SaveShot(string path, string what, int m)
    {
        minutes = m; StartPosition = FormStartPosition.Manual; Show(); Tick();
        if (what == "edit") BeginEdit();
        if (what == "confirm") go.PerformClick();
        Application.DoEvents();
        using (var b = new Bitmap(Width, Height)) { DrawToBitmap(b, new Rectangle(0, 0, Width, Height)); b.Save(path); }
    }
#endif
}