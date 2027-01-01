using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

[assembly: AssemblyTitle("Odysseus Companion")]
[assembly: AssemblyVersion("0.1.25.0")]
[assembly: AssemblyProduct("Odysseus Companion (unofficial)")]
[assembly: AssemblyCompany("Luiz Pellizzaro")]
[assembly: AssemblyCopyright("Copyright 2027 Luiz Pellizzaro")]

public static partial class Tray
{
    static string Url = "http://127.0.0.1:7000";
    static int port = 7000;
    static bool docker;
    static string container = "", repo = "", appDir = "";
    static StreamWriter log;
    static readonly object gate = new object();

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits {
        public long PerProcessTime, PerJobTime; public uint Flags;
        public UIntPtr MinSet, MaxSet; public uint ActiveProcesses;
        public UIntPtr Affinity; public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits {
        public BasicLimits Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr a, string name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref ExtendedLimits info, int len);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    static bool PortOpen()
    {
        using (var c = new TcpClient())
        {
            try { var r = c.BeginConnect("127.0.0.1", port, null, null);
                  return r.AsyncWaitHandle.WaitOne(500) && c.Connected; }
            catch { return false; }
        }
    }

    static void Write(object s, DataReceivedEventArgs e)
    {
        if (e.Data == null) return;
        lock (gate) { log.WriteLine(e.Data); }
    }

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    static readonly Color Back = Color.FromArgb(31, 33, 40);
    static readonly Color Hover = Color.FromArgb(49, 52, 63);
    static readonly Color Line = Color.FromArgb(58, 61, 72);
    static readonly Color Fore = Color.FromArgb(232, 234, 240);
    static readonly Color Dim = Color.FromArgb(132, 137, 150);
    static readonly Color Accent = Color.FromArgb(224, 108, 117);

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        { e.Graphics.Clear(Back); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        { using (var p = new Pen(Line)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            int d = 10;
            using (var path = new GraphicsPath())
            using (var brush = new SolidBrush(Hover))
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, path);
            }
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            Color c = e.Item.Tag is Color ? (Color)e.Item.Tag : (e.Item.Enabled ? Fore : Dim);
            var r = new Rectangle(16, 0, e.Item.Width - 20, e.Item.Height);
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, r, c,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (!(e.Item.Tag is bool)) return;
            bool on = (bool)e.Item.Tag;
            float k = e.Graphics.DpiX / 96f;
            var t = new RectangleF(e.Item.Width - 48 * k, (e.Item.Height - 16 * k) / 2, 32 * k, 16 * k);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(t, t.Height / 2))
            using (var brush = new SolidBrush(on ? Accent : Line)) e.Graphics.FillPath(brush, path);
            using (var knob = new SolidBrush(Fore))
                e.Graphics.FillEllipse(knob, on ? t.Right - 14 * k : t.X + 2 * k, t.Y + 2 * k, 12 * k, 12 * k);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        { using (var p = new Pen(Line)) e.Graphics.DrawLine(p, 12, e.Item.Height / 2, e.Item.Width - 12, e.Item.Height / 2); }
    }

    class Model { public int Pid, Parent; public string Exe, Command; }

    // llama-server processes, and the Python llama.cpp server.
    static List<Model> Running()
    {
        var list = new List<Model>();
        try
        {
            var q = "SELECT ProcessId, ParentProcessId, ExecutablePath, CommandLine FROM Win32_Process " +
                    "WHERE Name = 'llama-server.exe' OR (Name LIKE 'python%' AND CommandLine LIKE '%llama_cpp.server%')";
            using (var search = new ManagementObjectSearcher(q))
                foreach (ManagementObject o in search.Get())
                {
                    var m = new Model();
                    m.Pid = Convert.ToInt32(o["ProcessId"]);
                    m.Parent = Convert.ToInt32(o["ParentProcessId"]);
                    m.Exe = o["ExecutablePath"] as string;
                    m.Command = o["CommandLine"] as string;
                    if (m.Exe != null && m.Command != null) list.Add(m);
                }
        }
        catch { }
        return list;
    }

    static string Arguments(Model m)
    {
        string c = m.Command.Trim();
        int end;
        if (c.StartsWith("\"")) end = c.IndexOf('"', 1) + 1;
        else if (c.StartsWith(m.Exe, StringComparison.OrdinalIgnoreCase)) end = m.Exe.Length;
        else end = c.IndexOf(' ');
        return end <= 0 ? "" : c.Substring(end).Trim();
    }

    // Saved form: one "program<TAB>arguments" line per server.
    static List<string> Lines(List<Model> models)
    {
        var lines = new List<string>();
        foreach (var m in models)
        {
            // A venv's python.exe starts a second copy of itself; keep only the first.
            if (models.Exists(delegate(Model p) { return p.Pid == m.Parent; })) continue;
            lines.Add(m.Exe + "\t" + Arguments(m));
        }
        return lines;
    }

    static void Remember(string file, List<Model> models, bool exact)
    {
        var now = Lines(models);
        if (now.Count == 0) return;
        if (!exact && File.Exists(file))
        {
            // If one of several servers has crashed, keep the full saved set.
            var saved = new List<string>(File.ReadAllLines(file));
            if (now.Count < saved.Count && now.TrueForAll(delegate(string l) { return saved.Contains(l); })) return;
        }
        try { File.WriteAllLines(file, now.ToArray()); } catch { }
    }

    static string Name(List<Model> models)
    {
        var lines = Lines(models);
        if (lines.Count > 1) return lines.Count + " models running";
        var match = System.Text.RegularExpressions.Regex.Match(lines[0], "(?:-m|--model)[ =]+(?:\"([^\"]+)\"|(\\S+))");
        if (!match.Success) return "Model running";
        return Path.GetFileNameWithoutExtension(match.Groups[1].Value + match.Groups[2].Value);
    }

    static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    // ---------- usage numbers ----------
    public class Stats
    {
        public bool Server;
        public string Model = "Model stopped";
        public bool ModelOn;
        public float Gpu = -1, VramUsed, VramTotal, Temp = -1, Power = -1, Cpu, RamUsed, RamTotal, DiskFree, Speed = -1;
        public object Copy() { return MemberwiseClone(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    class MemoryStatus
    {
        public uint Length = 64, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    static long lastIdle, lastTotal;

    static float Number(string text)
    {
        float v;
        return float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : -1;
    }

    static bool noNvidia;

    // The card with the most memory of its own, from what its driver writes to the registry.
    public static string FindCard(out float gigabytes)
    {
        string name = ""; gigabytes = 0;
        try
        {
            using (var cards = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                foreach (string sub in cards.GetSubKeyNames())
                {
                    if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                    try
                    {
                        using (var card = cards.OpenSubKey(sub))
                        {
                            object size = card.GetValue("HardwareInformation.qwMemorySize");
                            float gb = size is long ? (long)size / 1073741824f : 0;
                            if (gb > gigabytes) { gigabytes = gb; name = card.GetValue("DriverDesc") as string ?? ""; }
                        }
                    }
                    catch { }
                }
        }
        catch { }
        return name;
    }

    // Windows' own counters, the ones Task Manager shows; they work for AMD and Intel too.
    static void ReadAnyGpu(Stats s)
    {
        float total;
        if (FindCard(out total) == "") return;
        var engines = new Dictionary<string, float>();
        using (var search = new ManagementObjectSearcher("SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine WHERE UtilizationPercentage > 0"))
            foreach (ManagementObject o in search.Get())
            {
                string name = Convert.ToString(o["Name"]);
                int at = name.IndexOf("luid");
                string engine = at < 0 ? name : name.Substring(at); // the same engine, whichever program uses it
                float sum;
                engines.TryGetValue(engine, out sum);
                engines[engine] = sum + Convert.ToSingle(o["UtilizationPercentage"]);
            }
        float busy = 0, used = 0;
        foreach (float v in engines.Values) busy = Math.Max(busy, v);
        using (var search = new ManagementObjectSearcher("SELECT DedicatedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory"))
            foreach (ManagementObject o in search.Get()) used = Math.Max(used, Convert.ToSingle(o["DedicatedUsage"]) / 1073741824f);
        s.VramUsed = used; s.VramTotal = total; s.Gpu = Math.Min(100, busy);
    }

    static void ReadGpu(Stats s)
    {
        if (noNvidia) { try { ReadAnyGpu(s); } catch { } return; }
        try
        {
            var info = new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits");
            info.UseShellExecute = false; info.CreateNoWindow = true; info.RedirectStandardOutput = true;
            using (var p = Process.Start(info))
            {
                string line = p.StandardOutput.ReadLine();
                p.WaitForExit(3000);
                if (line == null) return;
                var f = line.Split(',');
                if (f.Length < 5) return;
                s.Gpu = Number(f[0]); s.VramUsed = Number(f[1]) / 1024f; s.VramTotal = Number(f[2]) / 1024f;
                s.Temp = Number(f[3]); s.Power = Number(f[4]);
            }
        }
        catch (System.ComponentModel.Win32Exception) { noNvidia = true; } // no NVIDIA driver on this PC
        catch { }
    }

    // Last generation speed that llama-server wrote to a log.
    static float ReadSpeed(string dir)
    {
        try
        {
            var files = new List<FileInfo>();
            var own = new FileInfo(Path.Combine(dir, "tray-model.log"));
            if (own.Exists) files.Add(own);
            var temp = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "odysseus-tmux"));
            if (temp.Exists) files.AddRange(temp.GetFiles("*.log"));
            files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
            for (int i = 0; i < files.Count && i < 4; i++)
                using (var f = new FileStream(files[i].FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    f.Seek(Math.Max(0, f.Length - 65536), SeekOrigin.Begin);
                    var found = Regex.Matches(new StreamReader(f).ReadToEnd(), @"(?<!prompt )eval time\s*=.*?([\d.]+) tokens per second");
                    if (found.Count > 0) return Number(found[found.Count - 1].Groups[1].Value);
                }
        }
        catch { }
        return -1;
    }

    static void Collect(string dir, Stats s, bool slow)
    {
        s.Server = PortOpen();
        ReadGpu(s);
        var memory = new MemoryStatus();
        if (GlobalMemoryStatusEx(memory))
        {
            s.RamTotal = memory.TotalPhys / 1073741824f;
            s.RamUsed = (memory.TotalPhys - memory.AvailPhys) / 1073741824f;
        }
        long idle, kernel, user;
        if (GetSystemTimes(out idle, out kernel, out user))
        {
            long total = kernel + user;
            if (lastTotal != 0 && total > lastTotal) s.Cpu = 100f * (1f - (float)(idle - lastIdle) / (total - lastTotal));
            lastIdle = idle; lastTotal = total;
        }
        if (!slow) return;
        if (docker) FindContainer();
        var models = Running();
        var inside = ContainerModels();
        if (models.Count > 0) Remember(Path.Combine(dir, "tray-model.txt"), models, false);
        if (inside.Count > 0) SaveContainerModels(inside, false);
        s.ModelOn = models.Count + inside.Count > 0;
        s.Model = !s.ModelOn ? "Model stopped" : models.Count > 0 ? Name(models) : ContainerName(inside);
        s.Speed = !s.ModelOn ? -1 : models.Count > 0 ? ReadSpeed(dir) : ContainerSpeed();
        try { s.DiskFree = new DriveInfo(Path.GetPathRoot(dir)).AvailableFreeSpace / 1073741824f; } catch { }
    }

    // ---------- desktop widget ----------
    public const int WidgetWidth = 260, WidgetHeight = 262, CompactHeight = 94;

    public static void DrawWidget(Graphics g, Stats s, bool compact)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Back);
        using (var title = UiFont(15f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var text = UiFont(12f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fore = new SolidBrush(Fore))
        using (var dim = new SolidBrush(Dim))
        using (var accent = new SolidBrush(Accent))
        using (var track = new SolidBrush(Hover))
        using (var right = new StringFormat { Alignment = StringAlignment.Far })
        using (var cut = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
        {
            g.DrawString("Odysseus", title, fore, 16, 12);
            g.DrawString(s.Server ? "online" : "offline", text, s.Server ? accent : dim, new RectangleF(16, 15, 206, 18), right);
            // Arrow that collapses or expands the widget.
            using (var pen = new Pen(Dim, 2))
                g.DrawLines(pen, compact ? new PointF[] { new PointF(232, 20), new PointF(237, 25), new PointF(242, 20) }
                                         : new PointF[] { new PointF(232, 25), new PointF(237, 20), new PointF(242, 25) });
            g.DrawString(s.Model, text, s.ModelOn ? fore : dim, new RectangleF(16, 36, 228, 18), cut);
            float y = 62;
            if (compact)
            {
                var n = CultureInfo.InvariantCulture;
                g.DrawString(s.Gpu >= 0 ? "VRAM " + s.VramUsed.ToString("0.0", n) + " / " + s.VramTotal.ToString("0.0", n) + " GB" : "No GPU data", text, dim, 16, y);
                g.DrawString(s.Speed >= 0 ? s.Speed.ToString("0.0", n) + " tok/s" : "", text, fore, new RectangleF(16, y, 228, 18), right);
                using (var p = Round(new RectangleF(16, 82, 228, 4), 2)) g.FillPath(track, p);
                float used = s.Gpu >= 0 && s.VramTotal > 0 ? 228 * Math.Min(1, s.VramUsed / s.VramTotal) : 0;
                if (used >= 4) using (var p = Round(new RectangleF(16, 82, used, 4), 2)) g.FillPath(accent, p);
                return;
            }
            Action<string, string, float> bar = delegate(string label, string value, float part)
            {
                g.DrawString(label, text, dim, 16, y);
                g.DrawString(value, text, fore, new RectangleF(16, y, 228, 18), right);
                using (var p = Round(new RectangleF(16, y + 19, 228, 6), 3)) g.FillPath(track, p);
                float w = 228 * Math.Max(0, Math.Min(1, part));
                if (w >= 6) using (var p = Round(new RectangleF(16, y + 19, w, 6), 3)) g.FillPath(accent, p);
                y += 35;
            };
            var c = CultureInfo.InvariantCulture;
            bool gpu = s.Gpu >= 0;
            bar("GPU", gpu ? s.Gpu.ToString("0", c) + "%" : "no data", s.Gpu / 100f);
            bar("VRAM", gpu ? s.VramUsed.ToString("0.0", c) + " / " + s.VramTotal.ToString("0.0", c) + " GB" : "-", gpu && s.VramTotal > 0 ? s.VramUsed / s.VramTotal : 0);
            bar("RAM", s.RamUsed.ToString("0.0", c) + " / " + s.RamTotal.ToString("0.0", c) + " GB", s.RamTotal > 0 ? s.RamUsed / s.RamTotal : 0);
            bar("CPU", s.Cpu.ToString("0", c) + "%", s.Cpu / 100f);
            Action<string, string> row = delegate(string label, string value)
            {
                g.DrawString(label, text, dim, 16, y);
                g.DrawString(value, text, fore, new RectangleF(16, y, 228, 18), right);
                y += 19;
            };
            row("GPU heat and power", (s.Temp >= 0 ? s.Temp.ToString("0", c) + " \u00B0C" : "-") + "   " + (s.Power >= 0 ? s.Power.ToString("0", c) + " W" : "-"));
            row("Last reply speed", s.Speed >= 0 ? s.Speed.ToString("0.0", c) + " tok/s" : "-");
            row("Free disk space", s.DiskFree.ToString("0", c) + " GB");
        }
    }

    [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string name);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

    class Widget : Form
    {
        public Stats Data = new Stats();
        readonly float scale;
        Point grab, origin;
        bool held, moved;
        public bool InSteps = true;
        public Action Toggle, Moved;
        bool compact;
        public Widget(float scale, bool onTop, bool compact)
        {
            this.compact = compact;
            this.scale = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            TopMost = onTop;
            ClientSize = new Size((int)(WidgetWidth * scale), (int)((compact ? CompactHeight : WidgetHeight) * scale));
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000; return p; } // no Alt-Tab, no focus
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);
            if (TopMost) return;
            // Owned by the desktop, so "show desktop" leaves it visible.
            SetWindowLongPtr(Handle, -8, FindWindow("Progman", null));
            SetWindowPos(Handle, new IntPtr(1), 0, 0, 0, 0, 0x13);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.ScaleTransform(scale, scale);
            DrawWidget(e.Graphics, Data, compact);
        }
        public bool OnArrow(Point p) { return p.X > 224 * scale && p.Y < 34 * scale; }

        // Folds or unfolds this same window, so its top left corner stays put.
        public void Fold(bool on, int wantedY)
        {
            compact = on;
            ClientSize = new Size((int)(WidgetWidth * scale), (int)((compact ? CompactHeight : WidgetHeight) * scale));
            var screen = Screen.FromPoint(Location).WorkingArea;
            Top = Math.Max(screen.Top, Math.Min(wantedY, screen.Bottom - Height));
            Invalidate();
        }

        // One coordinate, counted in steps from the nearer screen edge.
        public static int Snap(int at, int size, int low, int high, int step)
        {
            int last = high - size;
            bool near = at + size / 2 < (low + high) / 2;
            int steps = (int)Math.Round((near ? at - low : last - at) / (double)step);
            return Math.Max(low, Math.Min(near ? low + steps * step : last - steps * step, last));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            held = true; moved = false;
            grab = Cursor.Position; origin = Location;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!held || e.Button != MouseButtons.Left) return;
            var mouse = Cursor.Position;
            int dx = mouse.X - grab.X, dy = mouse.Y - grab.Y;
            // A small shake during a click is not a drag.
            if (!moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
            moved = true;
            var at = new Point(origin.X + dx, origin.Y + dy);
            if (InSteps)
            {
                var screen = Screen.FromPoint(mouse).WorkingArea;
                int step = Math.Max(1, (int)Math.Round(8 * scale));
                at.X = Snap(at.X, Width, screen.Left, screen.Right, step);
                at.Y = Snap(at.Y, Height, screen.Top, screen.Bottom, step);
            }
            Location = at;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!held || e.Button != MouseButtons.Left) return;
            held = false;
            if (moved) { if (Moved != null) Moved(); }
            else if (OnArrow(e.Location) && Toggle != null) Toggle();
        }
    }

    // ---------- settings and install ----------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    static bool StartsWithWindows()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("OdysseusTray") != null;
    }
    static void SetStartsWithWindows(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue("OdysseusTray", "\"" + Application.ExecutablePath + "\" --startup");
            else k.DeleteValue("OdysseusTray", false);
        }
    }

    static int Setting(Dictionary<string, int> all, string key, int fallback)
    {
        int v; return all.TryGetValue(key, out v) ? v : fallback;
    }

    static bool finishShown, openAfter = true;

    // Setup ends in one window. Already had Odysseus: show that last page on its own.
    static int Prepare()
    {
        string found = Locate(true);
        if (found == null) return restartFirst ? 3 : 1;
        if (!finishShown)
        {
            docker = found.StartsWith("docker|");
            repo = found.Substring(found.IndexOf('|') + 1);
            ResolveUrl();
            using (var window = new SetupWizard(repo, Url))
            {
                window.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                window.ShowDialog();
                openAfter = window.OpenNow;
            }
        }
        return openAfter ? 0 : 2; // setup reads this to decide whether to open the app
    }

    // Shows a small window while something slow runs, so that the screen never seems stuck.
    public static void WhileBusy(string text, Action work)
    {
        float k;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        Exception problem = null;
        using (var form = new Form { Text = Title, FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false,
            StartPosition = FormStartPosition.CenterScreen, BackColor = Back, ForeColor = Fore, Font = UiFont(10.5f), AutoScaleMode = AutoScaleMode.None })
        {
            form.ClientSize = new Size((int)(420 * k), (int)(142 * k));
            var title = new SmoothLabel { Text = "Checking your PC", Font = UiFont(16f, FontStyle.Bold), UseCompatibleTextRendering = true };
            title.SetBounds((int)(22 * k), (int)(18 * k), (int)(380 * k), (int)(36 * k));
            var note = new Label { Text = text, ForeColor = Dim };
            note.SetBounds((int)(25 * k), (int)(58 * k), (int)(380 * k), (int)(24 * k));
            var bar = new BusyBar();
            bar.SetBounds((int)(26 * k), (int)(98 * k), (int)(368 * k), (int)(10 * k));
            form.Controls.AddRange(new Control[] { title, note, bar });
            bool done = false;
            form.FormClosing += delegate(object o, FormClosingEventArgs e) { if (!done && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            form.Shown += delegate
            {
                int dark = 1; DwmSetWindowAttribute(form.Handle, 20, ref dark, 4);
                form.TopMost = true; form.TopMost = false; form.Activate();
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { work(); } catch (Exception ex) { problem = ex; }
                    form.BeginInvoke((Action)delegate { done = true; form.Close(); });
                });
            };
            form.ShowDialog();
        }
        if (problem != null) throw new InvalidOperationException(problem.Message, problem);
    }

    static bool restartFirst; // WSL 2 waits for a restart

    static bool RunSetup(out bool inDocker)
    {
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "odysseus");
        WhileBusy("Looking for the programs Odysseus needs.", delegate { SetupWizard.found = SetupWizard.Look(); });
        using (var wizard = new SetupWizard(home))
        {
            wizard.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            wizard.ShowDialog();
            if (wizard.Succeeded) { finishShown = true; openAfter = wizard.OpenNow; }
            inDocker = wizard.UsesDocker && (wizard.Succeeded || wizard.NeedsRestart);
            return wizard.Succeeded;
        }
    }


    // ---------- running other programs ----------
    static string Run(string exe, string args, string dir, string input, int timeout, out int code)
    {
        code = -1;
        try
        {
            var info = new ProcessStartInfo(exe, args);
            info.UseShellExecute = false; info.CreateNoWindow = true;
            info.RedirectStandardOutput = true; info.RedirectStandardError = true;
            info.RedirectStandardInput = input != null;
            if (dir != null) info.WorkingDirectory = dir;
            var output = new StringBuilder();
            using (var p = new Process())
            {
                p.StartInfo = info;
                p.OutputDataReceived += delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) lock (output) output.Append(e.Data + "\n"); };
                p.ErrorDataReceived += delegate { };
                p.Start();
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                if (input != null) { p.StandardInput.Write("\n" + input.Replace("\r", "")); p.StandardInput.Close(); }
                if (!p.WaitForExit(timeout)) { try { p.Kill(); } catch { } return ""; }
                p.WaitForExit();
                code = p.ExitCode;
            }
            lock (output) return output.ToString().Trim();
        }
        catch { return ""; }
    }

    static string Docker(string args, string input, int timeout)
    {
        int code;
        string text = Run("docker", args, Directory.Exists(repo) ? repo : null, input, timeout, out code);
        return code == 0 ? text : "";
    }

    const string FindArgs = "ps -a --filter label=com.docker.compose.service=odysseus --format \"{{.ID}}|{{.State}}|{{.Label \\\"com.docker.compose.project.working_dir\\\"}}\"";

    static void FindContainer()
    {
        container = "";
        foreach (string line in Docker(FindArgs, null, 15000).Split('\n'))
        {
            var f = line.Split('|');
            if (f.Length < 3 || f[2] == "") continue;
            if (repo != "" && !string.Equals(Path.GetFullPath(f[2]), Path.GetFullPath(repo), StringComparison.OrdinalIgnoreCase)) continue;
            if (f[1] == "running") container = f[0];
        }
    }

    // ---------- models inside the Docker container ----------
    const string Each = @"for p in /proc/[0-9]*; do
  a=$(tr '\000' '\n' < $p/cmdline 2>/dev/null) || continue
  first=$(printf '%s\n' ""$a"" | head -n 1)
  case ""${first##*/}"" in
    llama-server) ;;
    python*) printf '%s\n' ""$a"" | grep -qx llama_cpp.server || continue ;;
    *) continue ;;
  esac
";
    const string ListScript = Each + @"  m=$(printf '%s\n' ""$a"" | grep -A1 -x -e -m -e --model | sed -n 2p)
  echo ""${p#/proc/}|$(awk '/^Uid:/{u=$2} /^Gid:/{g=$2} END{print u"":""g}' $p/status)|$m""
done
";
    // Saves each server's arguments, environment and folder, and writes start.sh.
    const string SaveScript = Each + @"  list=""$list ${p#/proc/}""
done
[ -n ""$list"" ] || exit 0
umask 077
d=/app/data/tray-model
rm -rf $d; mkdir -p $d
i=0
for n in $list; do
  i=$((i+1))
  cat /proc/$n/cmdline > $d/$i.cmd && cat /proc/$n/environ > $d/$i.env || continue
  readlink /proc/$n/cwd > $d/$i.cwd
  printf 'cd ""$(cat %s/%s.cwd)"" 2>/dev/null; cat %s/%s.env %s/%s.cmd | xargs -0 sh -c '\''exec env -i ""$@"" >>/tmp/tray-model.log 2>&1'\'' sh &\n' $d $i $d $i $d $i >> $d/start.sh
done
echo wait >> $d/start.sh
";

    static List<string[]> ContainerModels()
    {
        var list = new List<string[]>();
        if (!docker || container == "") return list;
        foreach (string line in Docker("exec -i " + container + " sh -s", ListScript, 15000).Split('\n'))
        {
            var f = line.Split(new char[] { '|' }, 3);
            if (f.Length == 3) list.Add(f);
        }
        return list;
    }

    static string containerSaved = "";
    static void SaveContainerModels(List<string[]> models, bool exact)
    {
        var names = new List<string>();
        foreach (var m in models) names.Add(m[2]);
        names.Sort();
        string key = string.Join(";", names.ToArray());
        // Keep the larger saved set if one of several servers has crashed.
        if (!exact && (key == containerSaved || containerSaved.Split(';').Length > names.Count)) return;
        Docker("exec -i -u " + models[0][1] + " " + container + " sh -s", SaveScript, 15000);
        containerSaved = key;
        File.WriteAllText(Path.Combine(appDir, "docker-model-user.txt"), models[0][1]);
    }

    static string ContainerName(List<string[]> models)
    {
        if (models.Count > 1) return models.Count + " models running";
        return models[0][2] == "" ? "Model running" : models[0][2].Substring(models[0][2].LastIndexOf('/') + 1).Replace(".gguf", "");
    }

    static float ContainerSpeed()
    {
        string line = Docker("exec -i " + container + " sh -s",
            "tail -q -n 300 /tmp/tray-model.log /tmp/odysseus-tmux/*.log 2>/dev/null | grep 'eval time' | grep -v 'prompt eval' | tail -n 1\n", 10000);
        var found = Regex.Match(line, @"([\d.]+) tokens per second");
        return found.Success ? Number(found.Groups[1].Value) : -1;
    }

    // ---------- finding the installation ----------
    static bool Installed(string dir)
    {
        if (!File.Exists(Path.Combine(dir, "launch-windows.ps1")) || !File.Exists(Path.Combine(dir, "venv\\Scripts\\python.exe"))) return false;
        return File.Exists(Path.Combine(dir, "venv\\.requirements_hash")) || File.Exists(Path.Combine(dir, "tray-installed"))
            || File.Exists(Path.Combine(dir, "data\\app.db"));
    }

    // Returns "native|folder", "docker|folder" or null.
    static string Detect()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var folders = new List<string>();
        foreach (string sub in new string[] { "odysseus", "Downloads\\odysseus", "Documents\\odysseus", "Documents\\GitHub\\odysseus", "Desktop\\odysseus" })
            folders.Add(Path.Combine(user, sub));
        folders.Add("C:\\odysseus");

        string stopped = null;
        foreach (string line in Docker(FindArgs, null, 15000).Split('\n'))
        {
            var f = line.Split('|');
            if (f.Length < 3 || !Directory.Exists(f[2])) continue;
            if (f[1] == "running") return "docker|" + f[2];
            stopped = "docker|" + f[2];
        }
        foreach (string folder in folders)
            if (Installed(folder)) return "native|" + folder;
        return stopped;
    }

    static string Locate(bool duringSetup)
    {
        string config = Path.Combine(appDir, "install.txt");
        if (File.Exists(config))
        {
            var saved = File.ReadAllText(config).Trim().Split('|');
            if (saved.Length == 2 && Directory.Exists(saved[1]) && (saved[0] == "docker" || Installed(saved[1]))) return saved[0] + "|" + saved[1];
        }
        string found = null;
        WhileBusy("Looking for Odysseus on this PC.", delegate { found = Detect(); });
        while (found == null)
        {
            var answer = Box.Show("Odysseus is not on this PC yet.\n\nInstall it now. If you already have it, choose its folder.",
                Title, MessageBoxButtons.YesNoCancel, "Install Odysseus", "Choose folder", "Cancel");
            if (answer == DialogResult.Cancel) return null;
            if (answer == DialogResult.No)
                using (var pick = new FolderBrowserDialog())
                {
                    pick.Description = "Choose the folder that holds Odysseus";
                    if (pick.ShowDialog() != DialogResult.OK) continue;
                    if (Installed(pick.SelectedPath)) found = "native|" + pick.SelectedPath;
                    else if (File.Exists(Path.Combine(pick.SelectedPath, "docker-compose.yml"))) found = "docker|" + pick.SelectedPath;
                    else Box.Show("That folder does not hold a fully installed Odysseus.", Title);
                }
            else if (answer == DialogResult.Yes)
            {
                string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "odysseus");
                bool inDocker;
                if (!RunSetup(out inDocker)) { if (inDocker) { restartFirst = true; return null; } }
                else if (inDocker) found = "docker|" + home;
                else if (Installed(home)) found = "native|" + home;
            }
        }
        if (found != null)
        {
            File.WriteAllText(config, found);
            if (!duringSetup) Box.Show("Connected. This app now controls the Odysseus that " + (found.StartsWith("docker") ? "runs in Docker" : "runs directly on Windows") + " from:\n" + found.Split('|')[1] +
                "\n\nFind the tray icon next to the clock; click the ^ arrow if it hides.", Title);
        }
        return found;
    }

    static void ResolveUrl()
    {
        port = docker ? 7011 : 7000;
        if (docker)
        {
            string env = Path.Combine(repo, ".env");
            if (File.Exists(env))
                foreach (string line in File.ReadAllLines(env))
                {
                    int v;
                    if (line.StartsWith("APP_PORT=") && int.TryParse(line.Substring(9).Trim(), out v)) port = v;
                }
            var m = Regex.Match(Docker("compose port odysseus 7000", null, 15000), @":(\d+)$");
            if (m.Success) port = int.Parse(m.Groups[1].Value);
        }
        Url = "http://127.0.0.1:" + port;
    }

    // ---------- the native server ----------
    static Process server;
    static IntPtr job;

    static void StartNativeServer()
    {
        string launcher = File.ReadAllText(Path.Combine(repo, "launch-windows.ps1"));
        if (File.Exists(Path.Combine(repo, "tray-nobrowser")) || File.Exists(Path.Combine(repo, "launch-nobrowser.ps1")))
            launcher = Regex.Replace(launcher, @"(?m)^\$browserBin = & \$venvPy scripts\\install_agent_browser\.py[^\r\n]*", "$$browserBin = $$null");
        // The copy does not stop when a program writes to the error stream.
        string script = Path.Combine(repo, "launch-tray.ps1");
        File.WriteAllText(script, launcher.Replace("$ErrorActionPreference = \"Stop\"", "$ErrorActionPreference = \"Continue\""), new UTF8Encoding(true));

        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\"");
        psi.WorkingDirectory = repo;
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        psi.EnvironmentVariables["ODYSSEUS_NO_OPEN"] = "1";
        psi.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        server = new Process();
        server.StartInfo = psi;
        server.OutputDataReceived += Write;
        server.ErrorDataReceived += Write;
        server.Start();
        AssignProcessToJobObject(job, server.Handle);
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
    }

    static void StopNativeServer()
    {
        int code;
        var ids = new List<int>();
        if (server != null && !server.HasExited) ids.Add(server.Id);
        else
            using (var search = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE Name LIKE 'python%' AND CommandLine LIKE '%uvicorn app:app%'"))
                foreach (ManagementObject o in search.Get()) ids.Add(Convert.ToInt32(o["ProcessId"]));
        foreach (int id in ids) Run("taskkill", "/PID " + id + " /T /F", null, null, 20000, out code);
        server = null;
    }

    // Returns an error message, or null when it worked.
    static string StartDocker()
    {
        int code;
        Run("docker", "info", null, null, 20000, out code);
        if (code != 0)
        {
            string desktop = SetupWizard.FindDockerDesktop();
            if (desktop != null) Process.Start(desktop);
            for (int i = 0; i < 40 && code != 0; i++) { Thread.Sleep(3000); Run("docker", "info", null, null, 10000, out code); }
            if (code != 0) return "Docker is not running.";
        }
        Run("docker", "compose up -d", repo, null, 600000, out code);
        if (code != 0) return "docker compose up failed. Run it in the odysseus folder to see why.";
        FindContainer();
        return null;
    }

    // ---------- log window ----------
    class LogWindow : Form
    {
        static readonly Dictionary<string, LogWindow> open = new Dictionary<string, LogWindow>();

        public static void Open(string title, Func<string> read)
        {
            LogWindow w;
            if (open.TryGetValue(title, out w) && !w.IsDisposed) { w.Activate(); return; }
            w = new LogWindow(title, read);
            open[title] = w;
            w.Show();
        }

        LogWindow(string title, Func<string> read)
        {
            float k;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            Text = title;
            BackColor = Back; ForeColor = Fore;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size((int)(860 * k), (int)(500 * k));
            var box = new TextBox { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both,
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(20, 21, 26), ForeColor = Fore,
                Font = new Font("Consolas", 9.5f), MaxLength = 0 };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = (int)(44 * k), Padding = new Padding((int)(8 * k)) };
            var follow = new DarkCheck { Text = "Keep updating (untick to read or select)", Checked = true, AutoSize = true, Font = UiFont(9.5f) };
            var copy = new RoundButton { Text = "Copy all", BackColor = Hover, AutoSize = true, Font = UiFont(9f) };
            copy.Click += delegate { if (box.TextLength > 0) Clipboard.SetText(box.Text); };
            bar.Controls.Add(follow); bar.Controls.Add(copy);
            Controls.Add(box); Controls.Add(bar);

            bool reading = false;
            string last = null;
            Action refresh = delegate
            {
                if (reading || !IsHandleCreated || (!follow.Checked && last != null)) return;
                reading = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string text;
                    try { text = read(); } catch (Exception ex) { text = "Could not read the log: " + ex.Message; }
                    text = Regex.Replace(text ?? "", @"\x1B\[[0-9;?]*[A-Za-z]", "").Replace("\r", "").Replace("\n", "\r\n");
                    if (text.Trim().Length == 0) text = "Nothing logged yet.";
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            reading = false;
                            if (text == last || (!follow.Checked && last != null)) return;
                            // Adding only the new lines keeps the window still.
                            if (last != null && text.StartsWith(last, StringComparison.Ordinal)) box.AppendText(text.Substring(last.Length));
                            else box.Text = text;
                            last = text;
                            box.SelectionStart = box.TextLength; box.ScrollToCaret();
                        });
                    }
                    catch { reading = false; }
                });
            };
            var timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += delegate { refresh(); };
            Shown += delegate { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); refresh(); timer.Start(); };
            FormClosed += delegate { timer.Dispose(); };
        }
    }

    static string Tail(string path)
    {
        if (!File.Exists(path)) return "";
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            f.Seek(Math.Max(0, f.Length - 150000), SeekOrigin.Begin);
            return new StreamReader(f).ReadToEnd();
        }
    }

    // ---------- Ajax model setup ----------
    const string HubRepo = "pewdsiepie/Ajax-9B-GGUF";

    const string RegisterScript = @"import sys
sys.path.insert(0, '.')
from core.database import init_db
from routes.cookbook_helpers import ServeRequest
from routes.cookbook.endpoint_registration import _auto_register_llm_endpoint
port, remote = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else None)
req = ServeRequest(repo_id='pewdsiepie/Ajax-9B-GGUF', cmd='llama-server --alias Ajax --port ' + port)
init_db()
print('REGISTERED' if _auto_register_llm_endpoint(req, remote) else 'FAILED')
";

    static string FindLlama()
    {
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            try { if (folder.Trim() != "" && File.Exists(Path.Combine(folder.Trim(), "llama-server.exe"))) return Path.Combine(folder.Trim(), "llama-server.exe"); }
            catch { }
        string winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft\\WinGet");
        string link = Path.Combine(winget, "Links\\llama-server.exe");
        if (File.Exists(link)) return link;
        string packages = Path.Combine(winget, "Packages");
        if (Directory.Exists(packages))
            foreach (string d in Directory.GetDirectories(packages, "ggml.llamacpp*"))
                if (File.Exists(Path.Combine(d, "llama-server.exe"))) return Path.Combine(d, "llama-server.exe");
        return null;
    }

    static int FreePort()
    {
        for (int p = 8080; p < 8100; p++)
            try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, p); l.Start(); l.Stop(); return p; }
            catch { }
        return 8080;
    }

    static HttpWebRequest Web(string url, string token)
    {
        var r = (HttpWebRequest)WebRequest.Create(url);
        r.UserAgent = "OdysseusTray";
        r.ReadWriteTimeout = 60000;
        if (token != null) r.Headers["Authorization"] = "Bearer " + token;
        return r;
    }

    // Downloads one file; continues a partial download if one exists.
    static void Download(string url, string path, string token, Action<long, long> progress, Func<bool> cancelled)
    {
        if (File.Exists(path)) return;
        string part = path + ".part";
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        var request = Web(url, token);
        if (have > 0) request.AddRange(have);
        HttpWebResponse answer;
        try { answer = (HttpWebResponse)request.GetResponse(); }
        catch (WebException ex)
        {
            var reply = ex.Response as HttpWebResponse;
            if (have == 0 || reply == null || (int)reply.StatusCode != 416) throw;
            File.Delete(part); // the saved piece does not fit the file; start over
            Download(url, path, token, progress, cancelled);
            return;
        }
        using (var response = answer)
        {
            if (response.StatusCode != HttpStatusCode.PartialContent) have = 0;
            long total = response.ContentLength + have, done = have;
            using (var from = response.GetResponseStream())
            using (var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (cancelled()) throw new OperationCanceledException();
                    to.Write(buffer, 0, n);
                    done += n;
                    progress(done, total);
                }
            }
            if (response.ContentLength >= 0 && done != total) throw new IOException("The download stopped early. Press Download again to continue.");
        }
        File.Move(part, path);
    }

    public class ModelSetup : Form
    {
        readonly RadioButton small, large;
        readonly RadioButton longChats, onCard, onCpu;
        readonly Panel memory, place;
        readonly Label state;
        readonly RoundBar bar;
        readonly Button go, later;
        volatile bool cancel, working;

        public ModelSetup(Action done)
        {
            float k;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            Text = "Get the Ajax model";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Back; ForeColor = Fore;
            Font = UiFont(10.5f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)(440 * k), (int)(504 * k));
            Action<Control, int, int, int, int> put = delegate(Control c, int x, int y, int w, int h)
            {
                c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
                Controls.Add(c);
            };
            put(new SmoothLabel { Text = "Get the Ajax model", Font = UiFont(18f, FontStyle.Bold), UseCompatibleTextRendering = true }, 24, 14, 420, 42);
            put(Section("Choose a model"), 24, 60, 392, 26);
            small = new DarkRadio { Text = "Standard, about 7 GB (recommended)", Checked = true };
            large = new DarkRadio { Text = "Better answers, about 11 GB" };
            var skip = new DarkRadio { Text = "Skip, download nothing now" };
            put(small, 26, 88, 392, 26);
            put(large, 26, 116, 392, 26);
            put(skip, 26, 144, 392, 26);
            var question = Section("Choose how much one chat remembers");
            put(question, 24, 188, 396, 26);
            memory = new Panel();
            longChats = new DarkRadio { Text = "A lot (recommended)", Checked = true };
            var shortChats = new DarkRadio { Text = "Less, to save memory" };
            longChats.SetBounds((int)(2 * k), 0, (int)(390 * k), (int)(26 * k));
            shortChats.SetBounds((int)(2 * k), (int)(28 * k), (int)(390 * k), (int)(26 * k));
            memory.Controls.Add(longChats); memory.Controls.Add(shortChats);
            put(memory, 24, 216, 394, 56);
            var where = Section("Choose what runs it");
            put(where, 24, 284, 396, 26);
            place = new Panel();
            float gb;
            string card = FindCard(out gb);
            onCard = new DarkRadio { Text = card == "" ? "Graphics card" : card + ", " + gb.ToString("0") + " GB" };
            onCpu = new DarkRadio { Text = "Processor and RAM, slower" };
            // The smaller model takes about 7 GB.
            onCpu.Checked = card != "" && gb < 7.5f; onCard.Checked = !onCpu.Checked;
            onCard.SetBounds((int)(2 * k), 0, (int)(390 * k), (int)(26 * k));
            onCpu.SetBounds((int)(2 * k), (int)(28 * k), (int)(390 * k), (int)(26 * k));
            place.Controls.Add(onCard); place.Controls.Add(onCpu);
            put(place, 24, 312, 394, 56);
            bar = new RoundBar { Visible = false };
            put(bar, 26, 384, 388, 8);
            state = new Label();
            put(state, 24, 400, 394, 40);
            go = new RoundButton { Text = "Download", BackColor = Accent, ForeColor = Back };
            later = new RoundButton { Text = "Cancel", BackColor = Hover, Visible = false };
            put(go, 306, 452, 110, 34);
            put(later, 186, 452, 110, 34);
            later.Click += delegate { Close(); };
            skip.CheckedChanged += delegate
            {
                question.Visible = memory.Visible = where.Visible = place.Visible = !skip.Checked;
                go.Text = skip.Checked ? "Continue" : "Download";
                state.Text = skip.Checked ? "Get it later: right-click the tray icon." : "";
            };
            FormClosing += delegate(object o, FormClosingEventArgs e)
            {
                if (working && e.CloseReason == CloseReason.UserClosing && Box.Show("Stop downloading? Next time it continues where it stopped.", Title,
                        MessageBoxButtons.YesNo, "Stop", "Keep downloading") != DialogResult.Yes) { e.Cancel = true; return; }
                cancel = true;
            };
            Shown += delegate { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); };
            go.Click += delegate
            {
                if (working) return;
                if (skip.Checked) { Close(); return; }
                if (Running().Count > 0 || ContainerModels().Count > 0)
                {
                    Box.Show("A model is still running. Right-click the tray icon, choose Stop model, then press Download again.", Title);
                    return;
                }
                string llama = FindLlama();
                if (llama == null)
                {
                    if (Box.Show("You need llama.cpp, a free program, to run the model.\n\nInstall it now?",
                            Title, MessageBoxButtons.YesNo, "Install llama.cpp", "Cancel") != DialogResult.Yes) return;
                }
                working = true; cancel = false;
                go.Enabled = small.Enabled = large.Enabled = skip.Enabled = memory.Enabled = place.Enabled = false;
                later.Visible = bar.Visible = true;
                bool q8 = large.Checked;
                int ctx = longChats.Checked ? 65536 : 32768;
                bool cpu = onCpu.Checked;
                var worker = new Thread(delegate() { Work(llama, q8, ctx, cpu, done); });
                worker.IsBackground = true;
                worker.Start();
            };
        }

        void Say(string text, int value)
        {
            try { BeginInvoke((Action)delegate { state.Text = text; if (value >= 0) bar.Value = value; }); }
            catch { }
        }

        void Work(string llama, bool q8, int ctx, bool cpu, Action done)
        {
            try
            {
                if (llama == null)
                {
                    if (!SetupWizard.HaveWinget())
                    {
                        Say("Installing winget first. This takes a while...", -1);
                        int wingetExit;
                        Run("powershell.exe", SetupWizard.GetWinget, null, null, 900000, out wingetExit);
                        if (!SetupWizard.HaveWinget()) throw new IOException(SetupWizard.NoWinget);
                    }
                    Say("Installing llama.cpp. This takes a few minutes...", -1);
                    int installed;
                    Run(SetupWizard.WingetPath(), "install --id ggml.llamacpp -e --source winget --silent --disable-interactivity --accept-source-agreements --accept-package-agreements", null, null, 1200000, out installed);
                    llama = FindLlama();
                    if (llama == null) throw new IOException("llama.cpp is still missing. Restart your PC and try again.");
                }
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
                string token = null;
                string env = Path.Combine(repo, ".env");
                if (File.Exists(env))
                    foreach (string line in File.ReadAllLines(env))
                        if (line.StartsWith("HF_TOKEN=") && line.Length > 12) token = line.Substring(9).Trim().Trim('"');
                Say("Contacting Hugging Face...", 0);
                string sha;
                // The model is public, so a wrong or expired token must not block the download.
                if (token != null)
                    try { Web("https://huggingface.co/api/whoami-v2", token).GetResponse().Close(); }
                    catch (WebException ex)
                    {
                        var reply = ex.Response as HttpWebResponse;
                        if (reply != null && reply.StatusCode == HttpStatusCode.Unauthorized) token = null;
                    }
                using (var response = Web("https://huggingface.co/api/models/" + HubRepo, token).GetResponse())
                {
                    var m = Regex.Match(new StreamReader(response.GetResponseStream()).ReadToEnd(), "\"sha\":\"([0-9a-f]{40})\"");
                    if (!m.Success) throw new IOException("Hugging Face gave an unexpected answer. Try again later.");
                    sha = m.Groups[1].Value;
                }
                // The same place Hugging Face tools use, so Odysseus Cookbook sees the files too.
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache\\huggingface\\hub\\models--pewdsiepie--Ajax-9B-GGUF");
                string folder = Path.Combine(root, "snapshots\\" + sha);
                Directory.CreateDirectory(folder);
                Directory.CreateDirectory(Path.Combine(root, "refs"));
                File.WriteAllText(Path.Combine(root, "refs\\main"), sha);
                string model = q8 ? "ajax-base-Q8_0.gguf" : "ajax-base-Q4_K_M.gguf";
                string[] files = { model, "ajax-adapter-f32.gguf", "mmproj-ajax-f16.gguf" };
                double need = (q8 ? 11.1 : 7.1) * 1e9;
                if (!File.Exists(Path.Combine(folder, model)) && new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace < need + 2e9)
                    throw new IOException("Your disk is too full. Free at least " + (q8 ? "13" : "9") + " GB and try again.");
                for (int i = 0; i < files.Length; i++)
                {
                    int part = i + 1;
                    int shown = -1;
                    Download("https://huggingface.co/" + HubRepo + "/resolve/" + sha + "/" + files[i], Path.Combine(folder, files[i]), token,
                        delegate(long got, long total)
                        {
                            int v = total > 0 ? (int)(got * 1000 / total) : 0;
                            if (v == shown) return;
                            shown = v;
                            Say("Downloading part " + part + " of 3: " + (got / 1e9).ToString("0.00") + " of " + (total / 1e9).ToString("0.00") + " GB", v);
                        }, delegate { return cancel; });
                }

                Say("Saving how to start the model...", 1000);
                int port = FreePort();
                string f = folder + "\\";
                string args = "--model \"" + f + model + "\" --lora \"" + f + "ajax-adapter-f32.gguf\" --slot-save-path \"" + folder + "\"" +
                    " --mmproj \"" + f + "mmproj-ajax-f16.gguf\" --image-max-tokens 1024 --jinja --host 127.0.0.1 --port " + port +
                    (cpu ? " --device none -ngl 0 --no-mmproj-offload" : " -ngl 99") + " -c " + ctx + " --temp 1.0 --spec-type draft-mtp --spec-draft-n-max 3 --alias Ajax";
                File.WriteAllText(Path.Combine(appDir, "tray-model.txt"), llama + "\t" + args + "\r\n");
                File.Delete(Path.Combine(appDir, "docker-model-user.txt"));

                Say("Adding the model to Odysseus...", 1000);
                int code;
                string result = "";
                if (docker)
                {
                    FindContainer();
                    if (container != "")
                    {
                        string user = Docker("exec " + container + " sh -c \"echo ${PUID:-1000}:${PGID:-1000}\"", null, 15000);
                        result = Docker("exec -i -w /app -u " + user + " " + container + " python - " + port + " host.docker.internal", RegisterScript, 120000);
                    }
                }
                else result = Run(Path.Combine(repo, "venv\\Scripts\\python.exe"), "- " + port, repo, RegisterScript, 120000, out code);
                string message = result.Contains("REGISTERED")
                    ? "All done. Right-click the tray icon and choose Start model, then pick Ajax in Odysseus."
                    : "Downloaded, but it could not be added automatically. In Odysseus, connect a model using this address: http://" +
                      (docker ? "host.docker.internal" : "localhost") + ":" + port + "/v1";
                BeginInvoke((Action)delegate
                {
                    state.Text = message; later.Text = "Close"; working = false;
                    Box.Show(message, Title);
                    if (done != null) done();
                });
            }
            catch (OperationCanceledException) { working = false; }
            catch (Exception ex)
            {
                working = false;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        state.Text = ex is WebException ? "Could not reach Hugging Face. Check your internet and try again." : "Problem: " + ex.Message;
                        go.Enabled = small.Enabled = large.Enabled = memory.Enabled = place.Enabled = true;
                        foreach (Control c in Controls) if (c is RadioButton) c.Enabled = true;
                        later.Text = "Close";
                    });
                }
                catch { }
            }
        }
    }

    // ---------- removing everything ----------
    static bool LooksLikeOdysseus(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
        string full = Path.GetFullPath(dir).TrimEnd('\\');
        if (full.Length <= 3 || string.Equals(full, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase)) return false;
        return File.Exists(Path.Combine(full, "app.py")) &&
            (File.Exists(Path.Combine(full, "launch-windows.ps1")) || File.Exists(Path.Combine(full, "docker-compose.yml")));
    }

    static List<string> AjaxFolders()
    {
        var list = new List<string>();
        string hub = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache\\huggingface\\hub");
        if (Directory.Exists(hub)) list.AddRange(Directory.GetDirectories(hub, "models--pewdsiepie--Ajax*"));
        return list;
    }

    static void RemoveFolder(string path, List<string> left)
    {
        if (!Directory.Exists(path)) return;
        int code;
        Run("cmd.exe", "/c rmdir /s /q \"" + path + "\"", Path.GetTempPath(), null, 600000, out code);
        if (Directory.Exists(path)) left.Add(path);
    }

    static readonly string[] ExtraNames = { "Git", "Python 3.12", "llama.cpp", "FFmpeg", "winget", "Browser and download caches", "Docker Desktop, with all its containers" };

    static bool WingetHas(string package)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft\\WinGet\\Packages");
        return Directory.Exists(folder) && Directory.GetDirectories(folder, package + "*").Length > 0;
    }

    // Removes the ticked programs. winget goes last, because it removes the others.
    // One line of the list shown after an uninstall.
    public class Checked { public string Name, Status; public int State; } // 0 removed, 1 still here, 2 was not there
    public static List<Checked> report;

    static bool ExtraThere(int i)
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        switch (i)
        {
            case 0: return SetupWizard.FindGit() != null;
            case 1: return SetupWizard.FindPython() != null;
            case 2: return FindLlama() != null;
            case 3: return WingetHas("Gyan.FFmpeg");
            case 4: return SetupWizard.HaveWinget();
            case 5: return Directory.Exists(Path.Combine(user, ".agent-browser")) || Directory.Exists(Path.Combine(local, "pip\\Cache")) ||
                           Directory.Exists(Path.Combine(Path.GetTempPath(), "fastembed_cache"));
            default: return SetupWizard.FindDockerDesktop() != null;
        }
    }

    static bool AnyShortcut()
    {
        foreach (var place in new Environment.SpecialFolder[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
            if (File.Exists(LinkPath(place, AppName))) return true;
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey)) return run != null && run.GetValue("OdysseusTray") != null;
    }

    static bool AppListed() { using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey)) return key != null; }

    static bool ContainerThere() { FindContainer(); return container != ""; }

    // Everything this uninstall should take away, each with a way to see whether it is there.
    static List<KeyValuePair<string, Func<bool>>> ToRemove(bool everything, bool wasDocker, bool[] chosen)
    {
        var all = new List<KeyValuePair<string, Func<bool>>>();
        Action<string, Func<bool>> add = delegate(string name, Func<bool> there) { all.Add(new KeyValuePair<string, Func<bool>>(name, there)); };
        if (everything)
        {
            add("Odysseus, with chats and settings", delegate { return Directory.Exists(repo); });
            if (wasDocker) add("Odysseus containers", ContainerThere);
            add("Ajax model", delegate { return AjaxFolders().Count > 0; });
        }
        add("Tray app and widget", AppListed);
        add("Shortcuts and startup entry", AnyShortcut);
        foreach (int i in new int[] { 0, 1, 2, 3, 5, 6, 4 })
        {
            int which = i;
            if (chosen[i]) add(i == 6 ? "Docker Desktop" : ExtraNames[i], delegate { return ExtraThere(which); });
        }
        return all;
    }

    // Looks at every item again; slow uninstallers get a little more time.
    static List<Checked> CheckRemoved(List<KeyValuePair<string, Func<bool>>> items, bool[] had, List<string> left)
    {
        var list = new List<Checked>();
        var end = DateTime.UtcNow.AddSeconds(30);
        for (int i = 0; i < items.Count; i++)
        {
            bool still = had[i] && items[i].Value();
            while (still && DateTime.UtcNow < end) { Thread.Sleep(1000); still = items[i].Value(); }
            bool program = Array.IndexOf(ExtraNames, items[i].Key) >= 0 && items[i].Key != ExtraNames[5] || items[i].Key == "Docker Desktop";
            list.Add(new Checked { Name = items[i].Key, State = still ? 1 : had[i] ? 0 : 2,
                Status = still ? (program ? "Still here. Open Settings, Apps" : "Still here") : had[i] ? "Removed" : "Was not there" });
        }
        foreach (string path in left) list.Add(new Checked { Name = path, State = 1, Status = "Delete by hand" });
        return list;
    }

    static void RemoveExtras(bool[] chosen, List<string> left, Action<string> say)
    {
        int code;
        int[] slots = { 0, 1, 2, 3, 6 };
        string[] ids = { "Git.Git", "Python.Python.3.12", "ggml.llamacpp", "Gyan.FFmpeg", "Docker.DockerDesktop" };
        for (int i = 0; i < ids.Length; i++)
        {
            string name = i == 4 ? "Docker Desktop" : ExtraNames[slots[i]];
            if (!chosen[slots[i]] || !ExtraThere(slots[i])) continue;
            say("Removing " + name + "; accept the Windows prompt if one appears");
            Run(SetupWizard.WingetPath(), "uninstall --id " + ids[i] + " -e --silent --disable-interactivity --accept-source-agreements --source winget", Path.GetTempPath(), null, 600000, out code);
            // Some uninstallers go on after winget returns.
            for (int wait = 0; wait < 30 && ExtraThere(slots[i]); wait++) Thread.Sleep(code == 0 ? 2000 : 100);
        }
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (chosen[5])
        {
            say("Deleting the browser and download caches");
            RemoveFolder(Path.Combine(user, ".agent-browser"), left);
            RemoveFolder(Path.Combine(local, "pip\\Cache"), left);
            RemoveFolder(Path.Combine(Path.GetTempPath(), "fastembed_cache"), left);
        }
        if (chosen[4])
        {
            say("Removing winget");
            if (SetupWizard.HaveWinget())
            {
                Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Get-AppxPackage Microsoft.DesktopAppInstaller | Remove-AppxPackage\"", Path.GetTempPath(), null, 300000, out code);
            }
            // What setup adds to PowerShell to install winget.
            RemoveFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WindowsPowerShell\\Modules\\Microsoft.WinGet.Client"), left);
            RemoveFolder(Path.Combine(local, "PackageManagement\\ProviderAssemblies\\nuget"), left);
        }
    }

    // 0 = cancel, 1 = tray and widget only, 2 = everything
    public static Form RemoveForm(string folder, out RadioButton all, out CheckBox sure, out CheckBox[] extras)
    {
        float k;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        var form = new Form { Text = "Uninstall", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen, BackColor = Back, ForeColor = Fore, Font = UiFont(10.5f), AutoScaleMode = AutoScaleMode.None };
        Action<Control, int, int, int, int> put = delegate(Control c, int x, int y, int w, int h)
        {
            c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
            form.Controls.Add(c);
        };
        put(new SmoothLabel { Text = "What should we remove?", Font = UiFont(18f, FontStyle.Bold), UseCompatibleTextRendering = true }, 24, 16, 460, 42);
        // One uninstall takes everything; keeping Odysseus is the other choice.
        bool found = folder != null;
        var everything = new DarkRadio { Text = "Remove everything", Checked = found, Enabled = found, Font = UiFont(11.5f, FontStyle.Bold) };
        put(everything, 26, 74, 460, 26);
        var what = new Label { Text = !found ? "Could not find an Odysseus folder." :
            "Deletes Odysseus, the tray icon, the widget, your chats, account, settings, the Ajax model and this folder for good:\n" + folder +
            "\nIf you use Docker, it also deletes containers, images and stored data.", ForeColor = Dim, Font = form.Font };
        // A long folder name wraps, so everything below moves with the text.
        int shift = (int)(what.GetPreferredSize(new Size((int)(440 * k), 0)).Height / k) + 12 - 120;
        put(what, 46, 102, 440, shift + 112);
        form.ClientSize = new Size((int)(500 * k), (int)((588 + shift) * k));
        var agree = new DarkCheck { Text = "I understand I cannot undo this", Enabled = found };
        put(Section("Also remove shared programs"), 44, 222 + shift, 440, 26);
        put(new Label { Text = "Other apps on this PC may need them.", ForeColor = Dim }, 46, 248 + shift, 440, 22);
        extras = new CheckBox[ExtraNames.Length];
        for (int i = 0; i < extras.Length; i++)
        {
            extras[i] = new DarkCheck { Text = ExtraNames[i] };
            put(extras[i], 46 + i % 2 * 190, 274 + shift + i / 2 * 28, i == 6 ? 440 : i % 2 == 0 ? 180 : 250, 26);
        }
        var ticks = extras;
        put(agree, 46, 400 + shift, 440, 26);
        var only = new DarkRadio { Text = "Keep Odysseus", Checked = !found, Font = UiFont(11.5f, FontStyle.Bold) };
        put(only, 26, 448 + shift, 460, 26);
        put(new Label { Text = "Removes only the tray icon and widget. Your chats and models stay.", ForeColor = Dim }, 46, 476 + shift, 440, 22);
        var go = new RoundButton { Text = "Uninstall", DialogResult = DialogResult.OK, BackColor = Accent, ForeColor = Back };
        var cancel = new RoundButton { Text = "Cancel", DialogResult = DialogResult.Cancel, BackColor = Hover };
        put(go, 262, 532 + shift, 110, 34);
        put(cancel, 382, 532 + shift, 94, 34);
        form.CancelButton = cancel;
        go.Enabled = !found; // "everything" waits for the tick
        everything.CheckedChanged += delegate { agree.Enabled = everything.Checked; agree.Checked = false; go.Enabled = !everything.Checked;
            // An Odysseus that stays still needs these programs.
            foreach (var c in ticks) { c.Enabled = everything.Checked; if (!c.Enabled) c.Checked = false; }
        };
        agree.CheckedChanged += delegate { go.Enabled = !everything.Checked || agree.Checked; };
        all = everything; sure = agree;
        return form;
    }

    // A bar that keeps moving, for work with no known length.
    class BusyBar : Control
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 30 };
        int at;
        public BusyBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            timer.Tick += delegate { at = (at + 12) % 1300; Invalidate(); };
            timer.Start();
        }
        protected override void Dispose(bool all) { timer.Dispose(); base.Dispose(all); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent == null ? Back : Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f))
            {
                using (var track = new SolidBrush(Hover)) g.FillPath(track, path);
                g.SetClip(path);
                using (var moving = new SolidBrush(Accent)) g.FillRectangle(moving, Width * (at - 300) / 1000f, 0, Width * 0.3f, Height);
            }
        }
    }

    // The checked items, with a mark and a word for each; scrolls when it gets long.
    static Panel ReportList(List<Checked> items, float k, Font font)
    {
        var outer = new Panel { AutoScroll = true };
        var rows = new SmoothPanel { Size = new Size((int)(436 * k), (int)(items.Count * 26 * k)) };
        rows.Paint += delegate(object o, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                float x = 3 * k, y = i * 26 * k + 6 * k;
                using (var pen = new Pen(item.State == 1 ? Accent : item.State == 0 ? Good : Dim, 2 * k))
                {
                    if (item.State == 0) g.DrawLines(pen, new PointF[] { new PointF(x, y + 7 * k), new PointF(x + 4 * k, y + 11 * k), new PointF(x + 12 * k, y + 2 * k) });
                    else if (item.State == 1) { g.DrawLine(pen, x + k, y + 2 * k, x + 11 * k, y + 12 * k); g.DrawLine(pen, x + 11 * k, y + 2 * k, x + k, y + 12 * k); }
                    else g.DrawLine(pen, x + k, y + 7 * k, x + 11 * k, y + 7 * k);
                }
                int top = (int)(i * 26 * k), high = (int)(26 * k), word = (int)((item.State == 1 ? 220 : 110) * k);
                TextRenderer.DrawText(g, item.Status, font, new Rectangle(rows.Width - word, top, word, high), item.State == 1 ? Accent : Dim,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, item.Name, font, new Rectangle((int)(24 * k), top, rows.Width - word - (int)(28 * k), high), item.State == 2 ? Dim : Fore,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis);
            }
        };
        outer.Controls.Add(rows);
        return outer;
    }

    static readonly Color Good = Color.FromArgb(120, 190, 140);

    public class RemovalWindow : Form
    {
        public bool Succeeded { get; private set; }
        bool running = true;

        public RemovalWindow(Func<Action<string>, string> work, Point place)
        {
            float k;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            Text = "Uninstall"; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = true;
            StartPosition = FormStartPosition.Manual; Location = place;
            BackColor = Back; ForeColor = Fore; Font = UiFont(10.5f); AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size((int)(500 * k), (int)(422 * k));
            Action<Control, int, int, int, int> put = delegate(Control c, int x, int y, int w, int h)
            {
                c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
                Controls.Add(c);
            };
            var title = new SmoothLabel { Text = "Uninstalling", Font = UiFont(18f, FontStyle.Bold), UseCompatibleTextRendering = true };
            put(title, 24, 112, 452, 42);
            var bar = new BusyBar();
            put(bar, 27, 170, 446, 10);
            var now = new Label { Text = "Starting" };
            put(now, 24, 196, 452, 24);
            var keep = new Label { Text = "Keep this window open.", ForeColor = Dim, Font = UiFont(9.5f) };
            put(keep, 24, 224, 452, 22);
            var close = new RoundButton { Text = "Close", BackColor = Accent, ForeColor = Back, Visible = false };
            put(close, 366, 366, 110, 34);
            close.Click += delegate { Close(); };
            FormClosing += delegate(object o, FormClosingEventArgs e) { if (running && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            Shown += delegate
            {
                int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                var worker = new Thread(delegate()
                {
                    string result; bool good = true;
                    try { result = work(delegate(string step) { BeginInvoke((Action)delegate { now.Text = step; }); }); }
                    catch (Exception ex) { result = ex.Message; good = false; }
                    BeginInvoke((Action)delegate
                    {
                        running = false; Succeeded = good;
                        title.Text = good ? "Uninstall finished" : "Uninstall stopped";
                        title.Top = (int)(24 * k);
                        bar.Visible = false; keep.Visible = false;
                        bool list = good && report != null;
                        now.SetBounds((int)(24 * k), (int)((list ? 64 : 84) * k), (int)(452 * k), (int)((list ? 24 : 264) * k));
                        now.Text = result;
                        if (list)
                        {
                            // Grow for a long list; only an unusual one scrolls.
                            int more = Math.Max(0, Math.Min(report.Count, 15) * 26 - 256);
                            ClientSize = new Size(ClientSize.Width, (int)((422 + more) * k));
                            close.Top = (int)((366 + more) * k);
                            put(ReportList(report, k, Font), 24, 98, 456, 258 + more);
                        }
                        close.Visible = true; AcceptButton = close; close.Focus();
                    });
                });
                worker.SetApartmentState(ApartmentState.STA); // shortcuts need it
                worker.Start();
            };
        }
    }

    // Throws when nothing may be deleted.
    static void RemoveOdysseus(bool wasDocker, List<string> left, Action<string> say)
    {
        bool usesDocker = false;
        int ready;
        say("Checking Docker");
        Run("docker", "info", null, null, 30000, out ready);
        if (wasDocker && ready != 0)
        {
            throw new InvalidOperationException("Docker is not running. Start Docker Desktop, then run the uninstaller again. Nothing from Odysseus got deleted.");
        }
        foreach (string line in Docker(FindArgs, null, 20000).Split('\n'))
        {
            var f = line.Split('|');
            if (f.Length >= 3 && f[2] != "" && string.Equals(Path.GetFullPath(f[2]), Path.GetFullPath(repo), StringComparison.OrdinalIgnoreCase)) usesDocker = true;
        }
        if (usesDocker)
        {
            int code;
            say("Removing Odysseus from Docker; this takes a few minutes");
            Run("docker", "compose down --volumes --rmi all", repo, null, 600000, out code);
            if (code != 0) throw new InvalidOperationException("Docker could not remove Odysseus. Start Docker Desktop and run the uninstaller again. Nothing else got deleted.");
        }
        say("Stopping Odysseus");
        string prefix = Path.GetFullPath(repo).TrimEnd('\\') + "\\";
        using (var search = new ManagementObjectSearcher("SELECT ProcessId, Name, CommandLine, ExecutablePath FROM Win32_Process"))
            foreach (ManagementObject o in search.Get())
            {
                string name = (o["Name"] as string ?? "").ToLowerInvariant();
                if (name != "python.exe" && name != "pythonw.exe" && name != "chroma.exe" && name != "llama-server.exe") continue;
                string text = (o["ExecutablePath"] as string ?? "") + " " + (o["CommandLine"] as string ?? "");
                if (text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("models--pewdsiepie--Ajax", StringComparison.OrdinalIgnoreCase) < 0) continue;
                try { var p = Process.GetProcessById(Convert.ToInt32(o["ProcessId"])); p.Kill(); p.WaitForExit(5000); } catch { }
            }
        Thread.Sleep(1500);
        say("Deleting the Odysseus folder");
        RemoveFolder(repo, left);
        say("Deleting the Ajax model");
        foreach (string d in AjaxFolders()) RemoveFolder(d, left);
        RemoveFolder(Path.Combine(Path.GetTempPath(), "odysseus-tmux"), left);
        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Start Odysseus.cmd")); } catch { }
    }

    // A small semibold heading above a group.
    static Label Section(string text)
    {
        return new SmoothLabel { Text = text, Font = UiFont(11.5f, FontStyle.Bold), UseCompatibleTextRendering = true, UseMnemonic = false };
    }

    // ---------- rounded buttons and message boxes ----------
    // Round and square options that stay readable when greyed out; Windows draws those near black.
    class DarkRadio : RadioButton
    {
        public DarkRadio() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnPaint(PaintEventArgs e) { PaintOption(e.Graphics, this, true, Checked, Focused && ShowFocusCues); }
    }

    class DarkCheck : CheckBox
    {
        public DarkCheck() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
        protected override void OnPaint(PaintEventArgs e) { PaintOption(e.Graphics, this, false, Checked, Focused && ShowFocusCues); }
    }

    static void PaintOption(Graphics g, ButtonBase c, bool round, bool chosen, bool focused)
    {
        g.Clear(c.Parent == null ? Back : c.Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = g.DpiX / 96f, size = 14 * k;
        var box = new RectangleF(1, (c.Height - size) / 2, size, size);
        Color mark = c.Enabled ? Accent : Dim;
        using (var path = Round(box, round ? size / 2 : 3 * k))
        {
            using (var fill = new SolidBrush(chosen && !round ? mark : Hover)) g.FillPath(fill, path);
            using (var edge = new Pen(focused ? Fore : chosen ? mark : Dim, 1.3f * k)) g.DrawPath(edge, path);
        }
        if (chosen && round)
            using (var dot = new SolidBrush(mark)) g.FillEllipse(dot, box.X + 3.5f * k, box.Y + 3.5f * k, size - 7 * k, size - 7 * k);
        if (chosen && !round)
            using (var tick = new Pen(Back, 2 * k))
                g.DrawLines(tick, new PointF[] { new PointF(box.X + 3 * k, box.Y + 7 * k), new PointF(box.X + 6 * k, box.Y + 10 * k), new PointF(box.X + 11 * k, box.Y + 4 * k) });
        int left = (int)(size + 8 * k);
        DrawText(g, c.Text, c.Font, c.Enabled ? Fore : Dim, new Rectangle(left, 0, c.Width - left, c.Height), ContentAlignment.MiddleLeft);
    }

    class RoundButton : Button
    {
        bool over;
        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent == null ? Back : Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = !Enabled ? Hover : over ? ControlPaint.Light(BackColor, 0.15f) : BackColor;
            var area = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
            using (var path = Round(area, 6 * g.DpiX / 96f))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (Focused && ShowFocusCues) using (var pen = new Pen(Fore)) g.DrawPath(pen, path);
            }
            DrawText(g, Text, Font, Enabled ? ForeColor : Dim, ClientRectangle, ContentAlignment.MiddleCenter);
        }
    }

    class RoundBar : Control
    {
        int amount;
        public int Value { get { return amount; } set { int v = Math.Max(0, Math.Min(1000, value)); if (v != amount) { amount = v; Invalidate(); } } }
        public RoundBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? Back : Parent.BackColor);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var area = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var path = Round(area, area.Height / 2))
            using (var brush = new SolidBrush(Hover)) e.Graphics.FillPath(brush, path);
            area.Width = area.Width * amount / 1000f;
            if (area.Width < area.Height) return;
            using (var path = Round(area, area.Height / 2))
            using (var brush = new SolidBrush(Accent)) e.Graphics.FillPath(brush, path);
        }
    }

    static class Box
    {
        public static DialogResult Show(string text, string title) { return Show(text, title, MessageBoxButtons.OK); }

        public static DialogResult Show(string text, string title, MessageBoxButtons buttons, params string[] labels)
        {
            using (var form = Make(text, title, buttons, labels)) return form.ShowDialog();
        }

        public static Form Make(string text, string title, MessageBoxButtons buttons, params string[] labels)
        {
            float k;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            var form = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen, BackColor = Back, ForeColor = Fore, Font = UiFont(10.5f),
                AutoScaleMode = AutoScaleMode.None, TopMost = true };
            var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size((int)(420 * k), 0), Location = new Point((int)(24 * k), (int)(22 * k)) };
            form.Controls.Add(label);
            int height = label.PreferredHeight;
            form.ClientSize = new Size((int)(468 * k), height + (int)(100 * k));
            string[] names = buttons == MessageBoxButtons.OK ? new string[] { "OK" }
                : buttons == MessageBoxButtons.YesNo ? new string[] { "Yes", "No" } : new string[] { "Yes", "No", "Cancel" };
            DialogResult[] results = buttons == MessageBoxButtons.OK ? new DialogResult[] { DialogResult.OK }
                : new DialogResult[] { DialogResult.Yes, DialogResult.No, DialogResult.Cancel };
            if (labels != null && labels.Length == names.Length) names = labels;
            // Right to left, each button as wide as its label needs.
            int right = form.ClientSize.Width - (int)(24 * k);
            for (int i = names.Length - 1; i >= 0; i--)
            {
                int width = Math.Max((int)(94 * k), TextRenderer.MeasureText(names[i], form.Font).Width + (int)(30 * k));
                var b = new RoundButton { Text = names[i], DialogResult = results[i], BackColor = i == 0 ? Accent : Hover, ForeColor = i == 0 ? Back : Fore };
                b.SetBounds(right - width, form.ClientSize.Height - (int)(54 * k), width, (int)(34 * k));
                right -= width + (int)(8 * k);
                form.Controls.Add(b);
                if (i == 0) form.AcceptButton = b;
                if (i == names.Length - 1) form.CancelButton = b;
            }
            form.Shown += delegate { int dark = 1; DwmSetWindowAttribute(form.Handle, 20, ref dark, 4); };
            return form;
        }
    }

    // ---------- settings window ----------
    static Dictionary<string, int> ReadSettings(string file)
    {
        var all = new Dictionary<string, int>();
        if (File.Exists(file))
            foreach (string line in File.ReadAllLines(file))
            {
                var part = line.Split('=');
                int v;
                if (part.Length == 2 && int.TryParse(part[1], out v)) all[part[0]] = v;
            }
        return all;
    }

    static void WriteSettings(string file, Dictionary<string, int> all)
    {
        var lines = new List<string>();
        foreach (var pair in all) lines.Add(pair.Key + "=" + pair.Value);
        try { File.WriteAllLines(file, lines.ToArray()); } catch { }
    }

    // OK saves, Abort means the Uninstall button.
    public static Form SettingsForm(bool setup, Dictionary<string, int> values, out CheckBox[] boxes)
    {
        float k;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        var form = new Form { Text = setup ? SetupName + " Setup" : "Settings", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen, BackColor = Back, ForeColor = Fore, Font = UiFont(10.5f), AutoScaleMode = AutoScaleMode.None };
        form.ClientSize = new Size((int)(460 * k), (int)(446 * k));
        Action<Control, int, int, int, int> put = delegate(Control c, int x, int y, int w, int h)
        {
            c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
            form.Controls.Add(c);
        };
        string installed = null;
        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey)) if (key != null) installed = key.GetValue("DisplayVersion") as string;
        bool newer = installed != Version;
        System.Version had;
        bool older = newer && System.Version.TryParse(installed ?? "", out had) && had > new System.Version(Version.Split('-')[0]);
        put(new SmoothLabel { Text = !setup ? "Settings" : older ? "Install an older version" : newer ? "Update " + AppName : "Reinstall or change settings", Font = UiFont(18f, FontStyle.Bold), UseCompatibleTextRendering = true }, 24, 14, 420, 42);
        put(new Label { Text = !setup ? "Choose how the app should behave, then press Save." : older ? "You have " + installed + ". This setup holds " + Version + "." : newer ? "Check your settings, then press Update." : "You already have this version. Reinstalling repairs it.", ForeColor = Dim }, 24, 58, 420, 24);
        string[] names = { "Open when Windows starts", "Show on the desktop", "Shrink to a small size", "Keep above other windows",
            "Put a shortcut on the desktop", "List it in the Start menu" };
        bool[] on = { StartsWithWindows(), Setting(values, "widget", 1) == 1, Setting(values, "compact", 0) == 1, Setting(values, "top", 0) == 1,
            HasShortcut(Environment.SpecialFolder.DesktopDirectory), HasShortcut(Environment.SpecialFolder.Programs) };
        boxes = new CheckBox[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            boxes[i] = new DarkCheck { Text = names[i], Checked = on[i] };
        }
        // The order of the list stays; only the places group them.
        put(Section("Desktop widget"), 24, 94, 420, 26);
        for (int i = 1; i <= 3; i++) put(boxes[i], 26, 122 + (i - 1) * 30, 420, 28);
        put(Section("Startup and shortcuts"), 24, 226, 420, 26);
        int[] others = { 0, 4, 5 };
        for (int i = 0; i < others.Length; i++) put(boxes[others[i]], 26, 254 + i * 30, 420, 28);
        put(new Label { Text = "Version " + Version, ForeColor = Dim, Font = UiFont(9f) }, 25, 356, 200, 20);
        var remove = new RoundButton { Text = "Uninstall...", DialogResult = DialogResult.Abort, BackColor = Hover };
        var go = new RoundButton { Text = !setup ? "Save" : older ? "Go back" : newer ? "Update" : "Reinstall", DialogResult = DialogResult.OK, BackColor = Accent, ForeColor = Back };
        var cancel = new RoundButton { Text = "Cancel", DialogResult = DialogResult.Cancel, BackColor = Hover };
        put(remove, 24, 390, 110, 34);
        put(go, 232, 390, 104, 34);
        put(cancel, 342, 390, 94, 34);
        form.AcceptButton = go; form.CancelButton = cancel;
        form.Shown += delegate { int dark = 1; DwmSetWindowAttribute(form.Handle, 20, ref dark, 4); };
        return form;
    }

    static void ApplySettings(string target, CheckBox[] boxes, Dictionary<string, int> values)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (boxes[0].Checked) k.SetValue("OdysseusTray", "\"" + target + "\" --startup");
            else k.DeleteValue("OdysseusTray", false);
        }
        values["widget"] = boxes[1].Checked ? 1 : 0;
        values["compact"] = boxes[2].Checked ? 1 : 0;
        values["top"] = boxes[3].Checked ? 1 : 0;
        Environment.SpecialFolder[] folders = { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs };
        for (int i = 0; i < 2; i++)
        {
            string link = LinkPath(folders[i], AppName);
            DropFormerShortcut(folders[i]);
            if (boxes[4 + i].Checked) MakeShortcut(link, target);
            else File.Delete(link);
        }
    }

    // Run by setup when the app is already installed. Exit code 10 tells setup to update.
    static void Maintain(string target)
    {
        string file = Path.Combine(appDir, "tray-settings.txt");
        var values = ReadSettings(file);
        CheckBox[] boxes;
        using (var form = SettingsForm(true, values, out boxes))
        {
            var answer = form.ShowDialog();
            if (answer == DialogResult.Abort) { Uninstall(target); return; }
            if (answer != DialogResult.OK) return;
            CloseOthers();
            values = ReadSettings(file);
            ApplySettings(target, boxes, values);
            WriteSettings(file, values);
        }
        Environment.Exit(10);
    }

    // ---------- donations ----------
    const string BitcoinAddress = "bc1q90zk6dyeup3ngc4x3lllw0dlys95q7z3c88ad4";
    // QR code of the address above, one string per row.
    static readonly string[] BitcoinQr = {
        "1111111000111000111011011000101111111",
        "1000001001010101011100100110101000001",
        "1011101010100111110011100110101011101",
        "1011101010001100000100101100101011101",
        "1011101000110101101001100000101011101",
        "1000001001100000011100111010101000001",
        "1111111010101010101010101010101111111",
        "0000000000110000110101001111000000000",
        "0001101100011010100111110000100001100",
        "0001110111011001101011111101010011100",
        "0010011100110110111010000111111100101",
        "1000010011110100011000110010101001111",
        "0111111110000110001001110011011000000",
        "1111000000101101010011110101110110000",
        "1110001000111100010110010111101011011",
        "1100100111110010111110100010010111111",
        "0110111101101101010001111100001101110",
        "0000010001101111111011010011010001110",
        "0100011010000011001111011011011110101",
        "1111100101010110101001011101101111000",
        "1100011000100111010100100001011010000",
        "0010110000100011101000100001000111010",
        "0101011111100101111110011001010111011",
        "1011000101110001101111001000111001101",
        "1011011111111110001010100111111101011",
        "1000110011101010011100001111110010100",
        "1111001000000000010011000011100011011",
        "1000110000001010101100001010111010110",
        "1010111110110001000001010100111110111",
        "0000000011010010011010000100100010100",
        "1111111011111000111101010110101010001",
        "1000001000001001010011100111100010001",
        "1011101011010010000010101001111110011",
        "1011101011001001111001000100101101100",
        "1011101001110110111000001010000110011",
        "1000001001010101001111100010000001111",
        "1111111000111000110001000010110000001",
    };

    // Whole pixels per square, with a white margin, so cameras can read it.
    static void PaintQr(Graphics g, int width)
    {
        int cell = width / (BitcoinQr.Length + 6);
        int start = (width - cell * BitcoinQr.Length) / 2;
        for (int y = 0; y < BitcoinQr.Length; y++)
            for (int x = 0; x < BitcoinQr.Length; x++)
                if (BitcoinQr[y][x] == '1') g.FillRectangle(Brushes.Black, start + x * cell, start + y * cell, cell, cell);
        // The code has spare squares (error correction), so the logo in the middle does not stop a camera.
        PaintBitcoin(g, width / 2f, cell * BitcoinQr.Length * 0.20f);
    }

    static void PaintBitcoin(Graphics g, float middle, float size)
    {
        var before = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float ring = size * 1.18f;
        g.FillEllipse(Brushes.White, middle - ring / 2, middle - ring / 2, ring, ring);
        using (var orange = new SolidBrush(Color.FromArgb(247, 147, 26))) g.FillEllipse(orange, middle - size / 2, middle - size / 2, size, size);
        g.TranslateTransform(middle, middle);
        g.RotateTransform(14);
        using (var letter = new GraphicsPath())
        using (var family = new FontFamily("Arial"))
        {
            letter.AddString("B", family, (int)FontStyle.Bold, size * 0.72f, new PointF(0, 0), StringFormat.GenericTypographic);
            var area = letter.GetBounds();
            using (var move = new Matrix()) { move.Translate(-area.X - area.Width / 2, -area.Y - area.Height / 2); letter.Transform(move); }
            g.FillPath(Brushes.White, letter);
            float w = size * 0.065f, h = size * 0.12f, top = -area.Height / 2;
            foreach (float x in new float[] { -size * 0.13f, size * 0.03f })
            {
                g.FillRectangle(Brushes.White, x, top - h + 1, w, h);
                g.FillRectangle(Brushes.White, x, -top - 1, w, h);
            }
        }
        g.Restore(before);
    }

    public static Form DonateForm()
    {
        float k;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        var form = new Form { Text = "Donate", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterScreen, BackColor = Back, ForeColor = Fore, Font = UiFont(10.5f), AutoScaleMode = AutoScaleMode.None };
        form.ClientSize = new Size((int)(440 * k), (int)(420 * k));
        Action<Control, int, int, int, int> put = delegate(Control c, int x, int y, int w, int h)
        {
            c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
            form.Controls.Add(c);
        };
        put(new SmoothLabel { Text = "Support Me", Font = UiFont(18f, FontStyle.Bold), UseCompatibleTextRendering = true }, 24, 14, 392, 42);
        put(new Label { Text = "Help me make more apps. Use Ko-fi, or send Bitcoin (BTC) only.", ForeColor = Dim }, 24, 58, 396, 22);
        var picture = new Panel { BackColor = Color.White };
        put(picture, 120, 86, 200, 200);
        picture.Paint += delegate(object o, PaintEventArgs e) { PaintQr(e.Graphics, picture.Width); };
        var address = new TextBox { Text = BitcoinAddress, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Back, ForeColor = Fore,
            TextAlign = HorizontalAlignment.Center, Font = new Font("Consolas", 10f), TabStop = false };
        put(address, 20, 302, 400, 22);
        var note = new Label { ForeColor = Dim, TextAlign = ContentAlignment.MiddleCenter };
        put(note, 20, 330, 400, 22);
        var copy = new RoundButton { Text = "Copy address", BackColor = Hover };
        var close = new RoundButton { Text = "Close", DialogResult = DialogResult.Cancel, BackColor = Hover };
        close.Click += delegate { form.Close(); };
        var kofi = new RoundButton { Text = "Open Ko-fi", BackColor = Hover };
        put(kofi, 24, 368, 110, 34);
        kofi.Click += delegate
        {
            try { Process.Start("https://ko-fi.com/pellizzaro"); }
            catch (Exception) { note.Text = "Visit ko-fi.com/pellizzaro"; }
        };
        put(copy, 192, 368, 130, 34);
        put(close, 332, 368, 84, 34);
        copy.Click += delegate
        {
            try { Clipboard.SetText(BitcoinAddress); note.Text = "Copied. Check that it matches after you paste."; }
            catch (ExternalException) { note.Text = "Could not copy. Try again."; }
        };
        form.CancelButton = close;
        form.Shown += delegate { int dark = 1; DwmSetWindowAttribute(form.Handle, 20, ref dark, 4); };
        return form;
    }

    // ---------- installer and uninstaller ----------
    const string Version = "0.1.25";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OdysseusTray";

    static string LinkPath(Environment.SpecialFolder folder, string name)
    {
        return Path.Combine(Environment.GetFolderPath(folder), name + ".lnk");
    }

    public const string AppName = "Odysseus Companion", SetupName = "Odysseus Quick Installer";
    static string Title = AppName; // on message windows; setup puts its own name there
    static readonly string[] FormerNames = { "Odysseus Tray", "Odysseus Quick Installer" };

    static bool HasShortcut(Environment.SpecialFolder folder)
    {
        foreach (string name in FormerNames) if (File.Exists(LinkPath(folder, name))) return true;
        return File.Exists(LinkPath(folder, AppName));
    }

    static void DropFormerShortcut(Environment.SpecialFolder folder)
    {
        foreach (string name in FormerNames) File.Delete(LinkPath(folder, name));
    }

    static object Link(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(type);
        return type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
    }

    static void MakeShortcut(string path, string target)
    {
        object link = Link(path);
        var kind = link.GetType();
        kind.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
        kind.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(target) });
        kind.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    // Earlier versions made "Odysseus.lnk". Delete it only if it points at this tray app.
    static void RemoveOldShortcut(string target, string oldExe)
    {
        string path = LinkPath(Environment.SpecialFolder.DesktopDirectory, "Odysseus");
        if (!File.Exists(path)) return;
        object link = Link(path);
        string to = (string)link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null);
        if (string.Equals(to, target, StringComparison.OrdinalIgnoreCase) || string.Equals(to, oldExe, StringComparison.OrdinalIgnoreCase))
            File.Delete(path);
    }

    static void CloseOthers()
    {
        string oldExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "odysseus\\Odysseus.exe");
        int self = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcesses())
            try
            {
                if (p.Id == self) continue;
                if (p.ProcessName == "OdysseusTray" ||
                    (p.ProcessName == "Odysseus" && string.Equals(p.MainModule.FileName, oldExe, StringComparison.OrdinalIgnoreCase)))
                { p.Kill(); p.WaitForExit(5000); }
            }
            catch { }
        Thread.Sleep(2000);
    }

    public static Form SetupForm(out CheckBox[] boxes)
    {
        float k;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        var form = new Form();
        form.Text = SetupName + " Setup";
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = false; form.MinimizeBox = false;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.BackColor = Back; form.ForeColor = Fore;
        form.Font = UiFont(10.5f);
        form.AutoScaleMode = AutoScaleMode.None;
        form.ClientSize = new Size((int)(420 * k), (int)(310 * k));
        Action<Control, int, int, int, int> put = delegate(Control c, int x, int y, int w, int h)
        {
            c.SetBounds((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
            form.Controls.Add(c);
        };
        var title = new SmoothLabel { Text = AppName, Font = UiFont(18f, FontStyle.Bold), UseCompatibleTextRendering = true };
        put(title, 24, 14, 384, 42);
        var about = new Label { Text = "Control Odysseus from an icon next to the clock and watch your PC from a desktop widget. Keeps your chats and models as they are.", ForeColor = Dim };
        put(about, 24, 60, 380, 48);
        string[] names = { "Put a shortcut on the desktop", "Add it to the Start menu", "Open it when Windows starts", "Show the widget on the desktop" };
        boxes = new CheckBox[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            boxes[i] = new DarkCheck { Text = names[i], Checked = i != 2 };
            put(boxes[i], 26, 112 + i * 30, 370, 26);
        }
        var install = new RoundButton { Text = "Install", DialogResult = DialogResult.OK, BackColor = Accent, ForeColor = Back };
        var cancel = new RoundButton { Text = "Cancel", DialogResult = DialogResult.Cancel, BackColor = Hover };
        put(install, 192, 256, 100, 34);
        put(cancel, 302, 256, 94, 34);
        form.AcceptButton = install; form.CancelButton = cancel;
        return form;
    }

    static void InstallApp(string target)
    {
        CheckBox[] boxes;
        using (var form = SetupForm(out boxes))
        {
            if (form.ShowDialog() != DialogResult.OK) return;
        }
        if (Locate(true) == null) return;
        CloseOthers();
        File.Copy(Application.ExecutablePath, target, true);

        string desktop = LinkPath(Environment.SpecialFolder.DesktopDirectory, AppName);
        string menu = LinkPath(Environment.SpecialFolder.Programs, AppName);
        string oldExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "odysseus\\Odysseus.exe");
        RemoveOldShortcut(target, oldExe);
        DropFormerShortcut(Environment.SpecialFolder.DesktopDirectory);
        DropFormerShortcut(Environment.SpecialFolder.Programs);
        if (boxes[0].Checked) MakeShortcut(desktop, target); else File.Delete(desktop);
        if (boxes[1].Checked) MakeShortcut(menu, target); else File.Delete(menu);

        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            var old = run.GetValue("Odysseus") as string;
            if (old != null && old.IndexOf(oldExe, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                run.DeleteValue("Odysseus", false);
                try { File.Delete(oldExe); } catch { }
            }
            if (boxes[2].Checked) run.SetValue("OdysseusTray", "\"" + target + "\" --startup");
            else run.DeleteValue("OdysseusTray", false);
        }

        string settings = Path.Combine(appDir, "tray-settings.txt");
        var lines = new List<string>();
        if (File.Exists(settings))
            foreach (string line in File.ReadAllLines(settings))
                if (!line.StartsWith("widget=")) lines.Add(line);
        lines.Add("widget=" + (boxes[3].Checked ? "1" : "0"));
        File.WriteAllLines(settings, lines.ToArray());

        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", "Luiz Pellizzaro");
            k.SetValue("DisplayIcon", target);
            k.SetValue("InstallLocation", appDir);
            k.SetValue("UninstallString", "\"" + target + "\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        if (openAfter) Process.Start(target);
    }

    static void Uninstall(string target)
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string config = Path.Combine(appDir, "install.txt");
        bool only;
        using (var one = new Mutex(true, "OdysseusTrayUninstall", out only))
        {
            if (!only) { Box.Show("The uninstaller already runs.", Title); return; }
            RemoveAll(target, user, config);
        }
    }

    static void RemoveAll(string target, string user, string config)
    {
        repo = Path.Combine(user, "odysseus");
        bool wasDocker = false;
        if (File.Exists(config))
        {
            var saved = File.ReadAllText(config).Trim().Split('|');
            if (saved.Length == 2) { wasDocker = saved[0] == "docker"; repo = saved[1]; }
        }
        bool everything;
        RadioButton all; CheckBox sure; CheckBox[] extras;
        var chosen = new bool[ExtraNames.Length];
        Point place;
        using (var form = RemoveForm(LooksLikeOdysseus(repo) ? repo : null, out all, out sure, out extras))
        {
            if (form.ShowDialog() != DialogResult.OK) return;
            everything = all.Checked && sure.Checked;
            for (int i = 0; i < chosen.Length; i++) chosen[i] = extras[i].Checked;
            place = form.Location;
        }
        Func<Action<string>, string> work = delegate(Action<string> say) { return Remove(target, user, everything, wasDocker, chosen, say); };
        using (var window = new RemovalWindow(work, place))
        {
            window.ShowDialog();
            if (!window.Succeeded) return;
        }

        // A running program cannot delete itself, so a hidden command does it after exit.
        var clean = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"" + appDir + "\"");
        clean.UseShellExecute = false; clean.CreateNoWindow = true;
        clean.WorkingDirectory = Path.GetTempPath();
        Process.Start(clean);
    }

    // Does the removing. Returns what to tell the person at the end; throws if it had to stop.
    static string Remove(string target, string user, bool everything, bool wasDocker, bool[] chosen, Action<string> say)
    {
        report = null;
        say("Looking at what is here");
        var items = ToRemove(everything, wasDocker, chosen);
        var had = new bool[items.Count];
        for (int i = 0; i < had.Length; i++) had[i] = items[i].Value();
        say("Closing the app");
        CloseOthers();
        var left = new List<string>();
        if (everything) RemoveOdysseus(wasDocker, left, say);

        // Saved model settings inside Docker can contain tokens.
        if (wasDocker && !everything)
        {
            FindContainer();
            if (container != "") Docker("exec " + container + " rm -rf /app/data/tray-model", null, 20000);
        }
        try
        {
            string saved = Path.Combine(repo, "data\\tray-model");
            if (Directory.Exists(saved)) Directory.Delete(saved, true);
        }
        catch { left.Add(Path.Combine(repo, "data\\tray-model")); }

        say("Removing the app's files");
        // Only files this app created are deleted from the Odysseus folder.
        foreach (string name in new string[] { "launch-tray.ps1", "tray.log", "tray-model.log", "tray-model.txt", "tray-settings.txt", "tray-nobrowser" })
            try { if (File.Exists(Path.Combine(repo, name))) File.Delete(Path.Combine(repo, name)); } catch { left.Add(Path.Combine(repo, name)); }

        say("Removing shortcuts");
        try
        {
            RemoveOldShortcut(target, Path.Combine(user, "odysseus\\Odysseus.exe"));
            File.Delete(LinkPath(Environment.SpecialFolder.DesktopDirectory, AppName));
            File.Delete(LinkPath(Environment.SpecialFolder.Programs, AppName));
            DropFormerShortcut(Environment.SpecialFolder.DesktopDirectory);
            DropFormerShortcut(Environment.SpecialFolder.Programs);
        }
        catch { left.Add("a shortcut"); }
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (run != null) run.DeleteValue("OdysseusTray", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        RemoveExtras(chosen, left, say);

        say("Checking that everything is gone");
        report = CheckRemoved(items, had, left);
        foreach (var item in report) if (item.State == 1) return "Some items stayed. Remove them by hand.";
        return everything ? "Checked each item again. Everything you chose is gone." : "Checked each item again. Odysseus stays.";
    }

    [STAThread]
    static void Main(string[] args)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false); // sharp GDI text, not GDI+
        appDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OdysseusTray");
        Directory.CreateDirectory(appDir);
        Application.ThreadException += delegate(object o, ThreadExceptionEventArgs e)
        {
            try { File.AppendAllText(Path.Combine(appDir, "error.log"), e.Exception + "\r\n"); } catch { }
            Box.Show("That did not work: " + e.Exception.Message, Title);
        };
        try { Start(args); }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(appDir, "error.log"), ex.ToString());
            Box.Show(ex.Message + "\n\nDetails: " + Path.Combine(appDir, "error.log"), Title + " could not start");
            Environment.Exit(1);
        }
    }

    static void Start(string[] args)
    {
        bool startup = args.Length > 0 && args[0] == "--startup";
        SetupWizard.AddDockerPath();
        string target = Path.Combine(appDir, "OdysseusTray.exe");
        if (!string.Equals(Application.ExecutablePath, target, StringComparison.OrdinalIgnoreCase)) Title = SetupName;
        if (args.Length > 0 && args[0] == "--uninstall") { Uninstall(target); return; }
        if (args.Length > 0 && args[0] == "--maintain") { Maintain(target); return; }
        // Run by setup before it adds anything: Odysseus comes first.
        if (args.Length > 0 && args[0] == "--prepare") Environment.Exit(Prepare());
        if (!string.Equals(Application.ExecutablePath, target, StringComparison.OrdinalIgnoreCase)) { InstallApp(target); return; }

        bool first;
        var mutex = new Mutex(true, "OdysseusTray2", out first);
        if (!first)
        {
            if (!startup) Box.Show(AppName + " already runs. Look for its open window, or its icon next to the clock (try the ^ arrow).", Title);
            return;
        }

        string found = Locate(false);
        if (found == null) return;
        docker = found.StartsWith("docker|");
        repo = found.Substring(found.IndexOf('|') + 1);
        string dir = appDir;
        // Carry over what earlier versions saved inside the Odysseus folder.
        foreach (string name in new string[] { "tray-model.txt", "tray-settings.txt" })
            if (File.Exists(Path.Combine(repo, name)) && !File.Exists(Path.Combine(dir, name)))
                File.Copy(Path.Combine(repo, name), Path.Combine(dir, name));

        string logPath = Path.Combine(dir, "tray.log");
        log = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
        log.AutoFlush = true;

        // Closing this program also closes every process it started.
        job = CreateJobObject(IntPtr.Zero, null);
        var limits = new ExtendedLimits();
        limits.Basic.Flags = 0x2000;
        SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits)));

        var icon = new NotifyIcon();
        icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        icon.Text = AppName;
        icon.Visible = true;

        var marshal = new Control();
        IntPtr unused = marshal.Handle;
        Action<string, bool> tell = delegate(string text, bool error)
        {
            marshal.BeginInvoke((Action)delegate { icon.ShowBalloonTip(6000, "Odysseus", text, error ? ToolTipIcon.Error : ToolTipIcon.Info); });
        };
        bool busy = false;
        Action<Action> background = delegate(Action work)
        {
            if (busy) { tell("Still working on the last step. Try again in a moment.", false); return; }
            busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { work(); } catch (Exception ex) { tell(ex.Message, true); }
                busy = false;
            });
        };
        Action startServer = delegate
        {
            ResolveUrl();
            if (PortOpen() || (server != null && !server.HasExited)) return; // running or starting
            if (!docker) { StartNativeServer(); return; }
            string error = StartDocker();
            if (error != null) tell(error, true);
            ResolveUrl();
        };

        string modelFile = Path.Combine(dir, "tray-model.txt");
        string modelLogPath = Path.Combine(dir, "tray-model.log");
        var modelLog = TextWriter.Synchronized(new StreamWriter(new FileStream(modelLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true });
        var latest = new Stats();
        var started = new List<Process>();
        var menu = new ContextMenuStrip();
        menu.Renderer = new DarkRenderer();
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        menu.BackColor = Back;
        menu.Font = UiFont(10f);
        float scale;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
        menu.Padding = new Padding(0, (int)(6 * scale), 0, (int)(6 * scale));

        Func<string, EventHandler, ToolStripMenuItem> add = delegate(string text, EventHandler click)
        {
            var item = new ToolStripMenuItem(text, null, click);
            item.AutoSize = false;
            item.Size = new Size((int)(250 * scale), (int)(32 * scale));
            menu.Items.Add(item);
            return item;
        };


        ModelSetup setup = null;
        Action askModel = delegate
        {
            if (setup == null || setup.IsDisposed)
            {
                setup = new ModelSetup(null);
                setup.Icon = icon.Icon;
            }
            setup.Show(); setup.Activate();
        };

        Action openPage = delegate
        {
            if (PortOpen()) Process.Start(Url);
            else tell("Odysseus does not answer yet. Wait a moment, or right-click and choose Start server.", false);
        };
        var status = add("Model stopped", null);
        status.Enabled = false;
        status.Font = new Font("Segoe UI", 10f); // has the status dot
        menu.Items.Add(new ToolStripSeparator());
        add("Open Odysseus", delegate { openPage(); });
        var serverItem = add("Start server", delegate
        {
            bool running = PortOpen() || (server != null && !server.HasExited);
            background(delegate
            {
                if (!running) { tell("Starting the server.", false); startServer(); return; }
                if (docker) Docker("compose stop", null, 120000); else StopNativeServer();
                tell("Server stopped.", false);
            });
        });
        var startItem = add("Start model", delegate
        {
            background(delegate
            {
                string userFile = Path.Combine(dir, "docker-model-user.txt");
                if (docker && container != "" && File.Exists(userFile))
                {
                    tell("Loading the model.", false);
                    Docker("exec -d -u " + File.ReadAllText(userFile).Trim() + " " + container + " sh /app/data/tray-model/start.sh", null, 20000);
                    return;
                }
                if (Running().Count > 0 || !File.Exists(modelFile)) return;
                started.Clear();
                int n = 0;
                foreach (string line in File.ReadAllLines(modelFile))
                {
                    var part = line.Split(new char[] { '\t' }, 2);
                    if (part.Length != 2) continue;
                    // llama.cpp may have moved after an update.
                    string program = File.Exists(part[0]) ? part[0] : (part[0].EndsWith("llama-server.exe", StringComparison.OrdinalIgnoreCase) ? FindLlama() ?? part[0] : part[0]);
                    var info = new ProcessStartInfo(program, part[1]);
                    info.WorkingDirectory = repo;
                    info.UseShellExecute = false; info.CreateNoWindow = true;
                    info.RedirectStandardOutput = true; info.RedirectStandardError = true;
                    var p = new Process();
                    p.StartInfo = info;
                    DataReceivedEventHandler write = delegate(object o, DataReceivedEventArgs e) { if (e.Data != null) modelLog.WriteLine(e.Data); };
                    p.OutputDataReceived += write;
                    p.ErrorDataReceived += write;
                    p.Start();
                    AssignProcessToJobObject(job, p.Handle);
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    lock (started) started.Add(p);
                    n++;
                }
                if (n > 0) tell("Loading the model.", false);
            });
        });
        var stopItem = add("Stop model", delegate
        {
            background(delegate
            {
                lock (started) started.Clear();
                var models = Running();
                Remember(modelFile, models, true);
                var inside = ContainerModels();
                if (inside.Count > 0)
                {
                    SaveContainerModels(inside, true);
                    var ids = new StringBuilder("kill");
                    foreach (var m in inside) ids.Append(" " + m[0]);
                    Docker("exec -i -u " + inside[0][1] + " " + container + " sh -s", ids + "\n", 15000);
                }
                foreach (var m in models)
                    try { var p = Process.GetProcessById(m.Pid); p.Kill(); p.WaitForExit(5000); } catch { }
                tell("Model stopped.", false);
            });
        });
        menu.Items.Add(new ToolStripSeparator());
        string settingsFile = Path.Combine(dir, "tray-settings.txt");
        var settings = ReadSettings(settingsFile);
        Action save = delegate { WriteSettings(settingsFile, settings); };

        Widget widget = null;
        var marshalUi = new Control();
        IntPtr uiHandle = marshalUi.Handle;
        Action showWidget = null;
        showWidget = delegate
        {
            if (widget != null) { widget.Close(); widget.Dispose(); widget = null; }
            if (Setting(settings, "widget", 1) == 0) return;
            widget = new Widget(scale, Setting(settings, "top", 0) == 1, Setting(settings, "compact", 0) == 1);
            widget.InSteps = Setting(settings, "steps", 1) == 1;
            var area = Screen.PrimaryScreen.WorkingArea;
            var at = new Point(Setting(settings, "x", area.Right - widget.Width - (int)(16 * scale)),
                               Setting(settings, "y", area.Top + (int)(16 * scale)));
            var screen = Screen.FromPoint(at).WorkingArea;
            at.X = Math.Max(screen.Left, Math.Min(at.X, screen.Right - widget.Width));
            at.Y = Math.Max(screen.Top, Math.Min(at.Y, screen.Bottom - widget.Height));
            widget.Location = at;
            if (!settings.ContainsKey("y")) { settings["x"] = at.X; settings["y"] = at.Y; }
            widget.Data = latest;
            widget.ContextMenuStrip = menu;
            var shown = widget;
            widget.MouseDoubleClick += delegate(object o, MouseEventArgs e) { if (!shown.OnArrow(e.Location)) openPage(); };
            widget.Moved = delegate { settings["x"] = shown.Left; settings["y"] = shown.Top; save(); };
            widget.Toggle = delegate
            {
                settings["compact"] = 1 - Setting(settings, "compact", 0); save();
                shown.Fold(Setting(settings, "compact", 0) == 1, Setting(settings, "y", shown.Top));
            };
            widget.Show();
        };

        var widgetItem = add("Show widget", delegate
        {
            settings["widget"] = 1 - Setting(settings, "widget", 1); save(); showWidget();
        });
        var compactItem = add("Shrink widget", delegate
        {
            settings["compact"] = 1 - Setting(settings, "compact", 0); save(); showWidget();
        });
        var stepItem = add("Move widget in steps", delegate
        {
            settings["steps"] = 1 - Setting(settings, "steps", 1); save(); showWidget();
        });
        var topItem = add("Keep widget on top", delegate
        {
            settings["top"] = 1 - Setting(settings, "top", 0); save(); showWidget();
        });
        var startupItem = add("Start with Windows", delegate { SetStartsWithWindows(!StartsWithWindows()); });
        menu.Items.Add(new ToolStripSeparator());
        Form openSettings = null;
        add("Change settings...", delegate
        {
            if (openSettings != null) { openSettings.Activate(); return; }
            CheckBox[] boxes;
            using (var form = SettingsForm(false, settings, out boxes))
            {
                openSettings = form;
                var answer = form.ShowDialog();
                openSettings = null;
                if (answer == DialogResult.Abort) { Process.Start(target, "--uninstall"); return; }
                if (answer != DialogResult.OK) return;
                ApplySettings(target, boxes, settings); save(); showWidget();
            }
        });
        add("Download the Ajax model...", delegate { askModel(); });
        add("Show server log", delegate
        {
            if (docker) LogWindow.Open("Server log", delegate { return Docker("compose logs --no-color --tail 500 odysseus", null, 30000); });
            else LogWindow.Open("Server log", delegate { return Tail(logPath); });
        });
        add("Show model log", delegate
        {
            LogWindow.Open("Model log", delegate
            {
                string text = Tail(modelLogPath);
                if (docker && container != "")
                    text += Docker("exec -i " + container + " sh -s", "tail -n 400 /tmp/tray-model.log /tmp/odysseus-tmux/*.log 2>/dev/null\n", 20000);
                else if (text.Length == 0)
                {
                    // Models started from Cookbook log to the temporary folder.
                    var temp = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "odysseus-tmux"));
                    FileInfo newest = null;
                    if (temp.Exists) foreach (var f in temp.GetFiles("serve*.log"))
                        if (newest == null || f.LastWriteTimeUtc > newest.LastWriteTimeUtc) newest = f;
                    if (newest != null) text = Tail(newest.FullName);
                }
                return text;
            });
        });
        menu.Items.Add(new ToolStripSeparator());
        add("Find Odysseus again next time", delegate
        {
            if (Box.Show("This closes the app and any model or server it started. Open it again to pick your Odysseus.", Title,
                    MessageBoxButtons.YesNo, "Close app", "Cancel") != DialogResult.Yes) return;
            File.Delete(Path.Combine(dir, "install.txt")); Application.Exit();
        });
        menu.Items.Add(new ToolStripSeparator());
        Form donate = null;
        var donateItem = add("Donate", delegate
        {
            if (donate == null || donate.IsDisposed) { donate = DonateForm(); donate.Icon = icon.Icon; }
            donate.Show(); donate.Activate();
        });
        donateItem.Tag = Dim; // grey, so it does not compete with the controls
        add("Exit", delegate { Application.Exit(); });

        menu.Opening += delegate
        {
            bool on = latest.ModelOn;
            bool canStart = File.Exists(modelFile) || (docker && File.Exists(Path.Combine(dir, "docker-model-user.txt")));
            status.Text = "\u25CF  " + latest.Model;
            status.Tag = on ? Accent : Dim;
            serverItem.Text = PortOpen() || (server != null && !server.HasExited) ? "Stop server" : "Start server";
            startItem.Enabled = !on && canStart;
            startItem.Text = canStart ? "Start model" : "Start model (download it first)";
            stopItem.Enabled = on;
            widgetItem.Tag = Setting(settings, "widget", 1) == 1;
            compactItem.Tag = Setting(settings, "compact", 0) == 1;
            stepItem.Tag = Setting(settings, "steps", 1) == 1;
            topItem.Tag = Setting(settings, "top", 0) == 1;
            startupItem.Tag = StartsWithWindows();
        };
        // Rounded corners on Windows 11.
        menu.Opened += delegate { int round = 2; DwmSetWindowAttribute(menu.Handle, 33, ref round, 4); };

        icon.ContextMenuStrip = menu;
        icon.DoubleClick += delegate { openPage(); };
        icon.ShowBalloonTip(3000, "Odysseus", "Starting.", ToolTipIcon.Info);
        background(startServer);

        bool ready = false;
        var timer = new System.Windows.Forms.Timer();
        timer.Interval = 2000;
        timer.Tick += delegate
        {
            bool crashed;
            lock (started)
            {
                crashed = started.Exists(delegate(Process p) { return p.HasExited; });
                if (crashed) started.Clear();
            }
            if (crashed) icon.ShowBalloonTip(10000, "The model stopped", "Right-click the icon and choose Show model log. If memory ran out, download the model again and choose to remember less.", ToolTipIcon.Error);
            if (!ready && PortOpen())
            {
                ready = true;
                icon.Text = "Odysseus";
                if (!startup) Process.Start(Url);
            }
            else if (!ready && server != null && server.HasExited)
            {
                ready = true;
                icon.ShowBalloonTip(10000, "Odysseus stopped", "Right-click the icon and choose Show server log.", ToolTipIcon.Error);
            }
        };
        timer.Start();

        showWidget();
        if (!startup && !File.Exists(modelFile) && !File.Exists(Path.Combine(dir, "docker-model-user.txt"))
            && Setting(settings, "askedModel", 0) == 0 && Running().Count == 0)
        {
            settings["askedModel"] = 1; save();
            askModel();
        }
        var poll = new Thread(delegate()
        {
            var s = new Stats();
            for (int n = 0; ; n++)
            {
                try
                {
                    Collect(dir, s, n % 3 == 0);
                    var copy = (Stats)s.Copy();
                    marshal.BeginInvoke((Action)delegate
                    {
                        latest = copy;
                        if (widget != null) { widget.Data = copy; widget.Invalidate(); }
                    });
                }
                catch { }
                Thread.Sleep(2000);
            }
        });
        poll.IsBackground = true;
        poll.Start();
        Application.Run();
        icon.Visible = false;
        GC.KeepAlive(mutex);
        Environment.Exit(0);
    }
}
