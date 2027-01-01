// The window that installs Odysseus: review, progress, done.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

public static partial class Tray
{
    // ---------- the Outfit font ----------
    [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr font, uint size, IntPtr reserved, ref uint count);
    static readonly List<PrivateFontCollection> fonts = new List<PrivateFontCollection>(); // kept alive with the program
    static bool fontsLoaded;
    static FontFamily[] families; // regular, heading; kept: a collected family object breaks its fonts

    static void LoadFonts()
    {
        if (fontsLoaded) return;
        fontsLoaded = true;
        foreach (string name in new string[] { "Outfit.ttf", "Outfit-SemiBold.ttf" })
            using (var from = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (from == null) continue;
                var data = new byte[from.Length];
                int done = 0, n;
                while (done < data.Length && (n = from.Read(data, done, data.Length - done)) > 0) done += n;
                // Kept for the life of the program: both font systems read from this memory.
                IntPtr memory = Marshal.AllocCoTaskMem(data.Length);
                Marshal.Copy(data, 0, memory, data.Length);
                var one = new PrivateFontCollection();
                one.AddMemoryFont(memory, data.Length);
                fonts.Add(one);
                try { uint count = 0; AddFontMemResourceEx(memory, (uint)data.Length, IntPtr.Zero, ref count); }
                catch (Exception) { } // not on Windows
            }
        if (fonts.Count == 2 && fonts[0].Families.Length > 0 && fonts[1].Families.Length > 0)
            families = new FontFamily[] { fonts[0].Families[0], fonts[1].Families[0] };
    }

    // Falls back to Segoe UI if the font cannot be loaded.
    public static Font UiFont(float size, FontStyle style = FontStyle.Regular, GraphicsUnit unit = GraphicsUnit.Point)
    {
        LoadFonts();
        if (families != null) return new Font(families[style == FontStyle.Bold ? 1 : 0], size, FontStyle.Regular, unit);
        return new Font("Segoe UI", size, style, unit);
    }

    // Panels and labels that draw off screen first, so repainting them does not flicker.
    class SmoothPanel : Panel { public SmoothPanel() { DoubleBuffered = true; ResizeRedraw = true; } }
    class SmoothLabel : Label
    {
        public SmoothLabel() { DoubleBuffered = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            // Smooth edges in all directions for headings, which are drawn with GDI+.
            if (UseCompatibleTextRendering) e.Graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            base.OnPaint(e);
        }
    }

    static bool IsHeading(Font font) { return families != null && font.FontFamily.Name == families[1].Name; }

    // The heading font only shows through GDI+; everything else uses the sharper Windows text drawing.
    static void DrawText(Graphics g, string text, Font font, Color color, Rectangle area, ContentAlignment align)
    {
        bool centred = align == ContentAlignment.MiddleCenter;
        if (!IsHeading(font))
        {
            TextRenderer.DrawText(g, text, font, area, color, TextFormatFlags.NoPrefix |
                (centred ? TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter :
                 align == ContentAlignment.MiddleLeft ? TextFormatFlags.Left | TextFormatFlags.VerticalCenter : TextFormatFlags.Left));
            return;
        }
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var brush = new SolidBrush(color))
        using (var format = new StringFormat { FormatFlags = StringFormatFlags.NoWrap })
        {
            if (centred) { format.Alignment = StringAlignment.Center; format.LineAlignment = StringAlignment.Center; }
            if (align == ContentAlignment.MiddleLeft) format.LineAlignment = StringAlignment.Center;
            g.DrawString(text, font, brush, area, format);
        }
    }

    // A checkbox drawn as an on/off switch.
    class Switch : CheckBox
    {
        public Switch() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Height * 0.68f, w = h * 1.85f, y = (Height - h) / 2;
            using (var path = Round(new RectangleF(1, y, w, h), h / 2))
            using (var track = new SolidBrush(Checked ? Accent : Line))
            {
                g.FillPath(track, path);
                if (Focused && ShowFocusCues) using (var ring = new Pen(Fore)) g.DrawPath(ring, path);
            }
            using (var knob = new SolidBrush(Fore)) g.FillEllipse(knob, Checked ? 1 + w - h + 2 : 3, y + 2, h - 4, h - 4);
            TextRenderer.DrawText(g, Text, Font, new Rectangle((int)w + Height / 2, 0, Width - (int)w - Height / 2, Height), Fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    // ---------- the installer ----------
    public class SetupWizard : Form
    {
        // Tests point these at stand-in programs.
        public static string GitProgram, PythonProgram, WingetProgram, PowerShellProgram, WslProgram, DockerProgram;
        public static string Source = "https://github.com/odysseus-dev/odysseus.git";

        // The two ways to install have the same number of steps.
        static readonly string[] NativeNames = { "winget", "Git", "Python 3.12", "Odysseus", "Python packages", "Finishing" };
        static readonly string[] DockerNames = { "winget", "Git", "WSL 2", "Docker Desktop", "Odysseus", "Containers" };
        static readonly string[] DockerText = { "Installing winget", "Installing Git", "Installing WSL 2", "Setting up Docker Desktop", "Downloading Odysseus", "Starting the containers" };
        string[] StepNames = NativeNames, StepText = NativeText;
        static readonly string[] NativeText = { "Installing winget", "Installing Git", "Installing Python 3.12", "Downloading Odysseus", "Installing Python packages", "Saving your choices" };

        readonly string home;
        readonly float k;
        readonly int[] state = new int[NativeNames.Length]; // 0 waiting, 1 running, 2 done, 3 failed
        readonly Panel rail, review, progress, finished, donate;
        readonly TextBox details;
        readonly CheckBox browser;
        readonly Label heading, activity, elapsed;
        readonly Stopwatch clock = new Stopwatch();
        readonly RoundBar bar;
        readonly RoundButton install, stop, showDetails, close, retry, next;
        readonly StringBuilder log = new StringBuilder();
        readonly System.Windows.Forms.Timer pulse = new System.Windows.Forms.Timer { Interval = 60 };
        volatile bool cancelled, running;
        volatile Process current;
        volatile string latest; // newest output line not yet shown
        int tick;
        public bool Succeeded { get; private set; }
        public bool UsesDocker { get { return inDocker != null && inDocker.Checked; } }
        public bool NeedsRestart { get; private set; }
        readonly RadioButton inDocker;
        readonly TextBox link;
        readonly Label steps, wait;
        int step;
        public bool OpenNow { get { return openNow.Checked; } }
        Switch openNow;

        // Shows only the last page, for a PC that already had Odysseus.
        public SetupWizard(string home, string url) : this(home, url, true) { }
        public SetupWizard(string home) : this(home, "http://127.0.0.1:7000", false) { }

        // Slow on some PCs, so RunSetup does it behind a window that says so.
        public static bool[] found;
        public static bool[] Look()
        {
            return new bool[] { HaveWinget(), FindGit() != null, FindPython() != null, HaveWsl(), FindDockerDesktop() != null };
        }

        SetupWizard(string home, string url, bool alreadyThere)
        {
            this.home = home;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
            Text = "Install Odysseus";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Back; ForeColor = Fore;
            Font = UiFont(10.5f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Px(780), Px(540));

            rail = new SmoothPanel { BackColor = Color.FromArgb(24, 26, 32) };
            Place(this, rail, 0, 0, 220, 540);
            rail.Paint += PaintRail;

            review = new SmoothPanel(); progress = new SmoothPanel { Visible = false }; finished = new SmoothPanel { Visible = false };
            foreach (var page in new Panel[] { review, progress, finished }) Place(this, page, 220, 0, 560, 540);

            // Review page
            Title(review, "Choose how to install", 28);
            var onWindows = new DarkRadio { Text = "Directly on Windows", Checked = true };
            inDocker = new DarkRadio { Text = "In Docker, using WSL 2" };
            Place(review, onWindows, 32, 74, 200, 26);
            Place(review, inDocker, 244, 74, 284, 26);
            var about = Note(review, "", 32, 102, 500, 40);
            about.Font = UiFont(9.5f);
            var list = new SmoothPanel();
            Place(review, list, 32, 148, 496, 212);
            bool[] looked = alreadyThere ? new bool[5] : found ?? Look();
            bool[] haveNative = { looked[0], looked[1], looked[2], File.Exists(Path.Combine(home, "launch-windows.ps1")), false };
            bool packages = File.Exists(VenvPython());
            bool[] haveDocker = { haveNative[0], haveNative[1], looked[3], looked[4], File.Exists(Path.Combine(home, "docker-compose.yml")) };
            string[] whatDocker = { "Windows' package installer, from Microsoft", "Downloads the Odysseus code", "Runs Linux inside Windows; needs a restart", "Runs Odysseus apart from your files", "The app, saved in " + home };
            string[] whatNative = { "Windows' package installer, from Microsoft", "Downloads the Odysseus code", "Runs Odysseus", "The app, saved in " + home, "What the app needs; takes a few minutes" };
            list.Paint += delegate(object o, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Round(new RectangleF(0, 0, list.Width - 1, list.Height - 1), 10 * k))
                using (var brush = new SolidBrush(Hover)) g.FillPath(brush, path);
                using (var name = UiFont(10.5f, FontStyle.Bold))
                using (var small = UiFont(9f))
                    for (int i = 0; i < 5; i++)
                    {
                        int y = Px(8 + i * 40);
                        bool[] have = UsesDocker ? haveDocker : haveNative;
                        string[] what = UsesDocker ? whatDocker : whatNative;
                        bool check = !UsesDocker && i == 4 && packages;
                        DrawText(g, StepNames[i], name, Fore, new Rectangle(Px(13), y, Px(350), Px(20)), ContentAlignment.TopLeft);
                        TextRenderer.DrawText(g, what[i], small, new Rectangle(Px(16), y + Px(18), Px(380), Px(18)), Dim,
                            TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis);
                        TextRenderer.DrawText(g, have[i] ? "You have it" : check ? "Will check" : "Will install", small, new Rectangle(Px(370), y + Px(8), Px(110), Px(20)),
                            have[i] || check ? Dim : Accent, TextFormatFlags.Right);
                    }
            };

            browser = new Switch { Text = "Let the agent open web pages (adds about 200 MB)", Checked = true };
            Place(review, browser, 32, 372, 496, 28);

            var terms = Note(review, "", 32, 426, 496, 42);
            terms.Font = UiFont(9.5f);
            EventHandler choose = delegate
            {
                StepNames = UsesDocker ? DockerNames : NativeNames;
                StepText = UsesDocker ? DockerText : NativeText;
                about.Text = UsesDocker ? "Keeps the agent's commands in a sandbox, away from your files. Takes more disk space and a longer download."
                    : "Takes less disk space. The agent's commands can reach all your files unless you turn them off in Odysseus.";
                terms.Text = "Pressing Install accepts the licence terms of the programs listed." +
                    (UsesDocker ? "\nDocker Desktop is free for personal use. Larger companies must pay." : "");
                browser.Visible = !UsesDocker; // the Docker image already has it
                list.Invalidate(); rail.Invalidate();
            };
            inDocker.CheckedChanged += choose;
            inDocker.Checked = !alreadyThere && File.Exists(DockerMark()); // setup stopped for a restart
            if (!inDocker.Checked) choose(null, null);
            install = Button(review, "Install", true, 408, 478, 120);
            var later = Button(review, "Cancel", false, 292, 478, 104);
            later.Click += delegate { Close(); };
            install.Click += delegate { Begin(); };
            AcceptButton = install;

            // Progress page
            heading = Title(progress, "Installing", 100);
            bar = new RoundBar();
            Place(progress, bar, 34, 162, 492, 10);
            activity = Note(progress, "", 32, 188, 496, 44);
            activity.ForeColor = Fore;
            activity.UseMnemonic = false;
            elapsed = Note(progress, "", 32, 238, 300, 20);
            elapsed.Font = UiFont(9f);
            details = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(20, 21, 26), ForeColor = Dim, Font = new Font("Consolas", 9f), Visible = false, MaxLength = 0 };
            Place(progress, details, 32, 276, 496, 186);
            donate = new SmoothPanel();
            Place(progress, donate, 32, 312, 496, 150);
            donate.Paint += delegate(object o, PaintEventArgs e) { using (var line = new Pen(Line, k)) e.Graphics.DrawLine(line, 0, 0, donate.Width, 0); };
            var code = new SmoothPanel { BackColor = Color.White };
            Place(donate, code, 0, 13, 135, 135);
            code.Paint += delegate(object o, PaintEventArgs e) { PaintQr(e.Graphics, code.Width); };
            var support = Note(donate, "Support Me", 149, 20, 340, 30);
            support.Font = UiFont(13f, FontStyle.Bold);
            support.ForeColor = Fore;
            support.UseCompatibleTextRendering = true;
            var ask = Note(donate, "Help me make more apps like this.", 152, 52, 340, 22);
            var address = new TextBox { Text = BitcoinAddress, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Back, ForeColor = Dim,
                Font = new Font("Consolas", 8.5f), TabStop = false };
            Place(donate, address, 155, 86, 338, 18);
            var copy = Link(donate, "Copy BTC address", 152, 116);
            var kofi = Link(donate, "ko-fi.com/pellizzaro", 292, 116);
            copy.LinkClicked += delegate
            {
                try { Clipboard.SetText(BitcoinAddress); ask.Text = "Copied. Check that it matches after you paste."; }
                catch (ExternalException) { ask.Text = "Could not copy. Try again."; }
            };
            kofi.LinkClicked += delegate { Open("https://ko-fi.com/pellizzaro"); };

            showDetails = Button(progress, "Show details", false, 32, 478, 130);
            stop = Button(progress, "Cancel", false, 424, 478, 104);
            retry = Button(progress, "Try again", true, 290, 478, 120);
            retry.Visible = false;
            next = Button(progress, "Continue", true, 408, 478, 120);
            next.Visible = false;
            next.Click += delegate { progress.Visible = false; finished.Visible = true; AcceptButton = close; close.Focus(); };
            showDetails.Click += delegate
            {
                details.Visible = !details.Visible;
                donate.Visible = !details.Visible && !retry.Visible;
                showDetails.Text = details.Visible ? "Hide details" : "Show details";
                if (details.Visible) { details.SelectionStart = details.TextLength; details.ScrollToCaret(); }
            };
            stop.Click += delegate { Close(); };
            retry.Click += delegate { Begin(); };

            // Done page: everything needed afterwards, in the window already in front.
            Title(finished, alreadyThere ? "Odysseus is ready" : "Odysseus is installed", 36);
            Heading(finished, "Open this address in your browser", 98);
            var box = new SmoothPanel();
            Place(finished, box, 32, 130, 372, 40);
            box.Paint += delegate(object o, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Round(new RectangleF(0, 0, box.Width - 1, box.Height - 1), 8 * k))
                using (var brush = new SolidBrush(Hover)) e.Graphics.FillPath(brush, path);
            };
            link = new TextBox { Text = url, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Hover, ForeColor = Fore,
                Font = new Font("Consolas", 11f), TabStop = false };
            Place(box, link, 14, 11, 350, 22);
            var copyAddress = Button(finished, "Copy", false, 416, 130, 112);
            copyAddress.Click += delegate
            {
                try { Clipboard.SetText(link.Text); copyAddress.Text = "Copied"; }
                catch (ExternalException) { copyAddress.Text = "Try again"; }
            };
            wait = Note(finished, "Press Finish, then wait a few moments for Odysseus to start." +
                (alreadyThere ? "" : " The first start downloads more parts and can take several minutes."), 32, 178, 496, 40);
            wait.Font = UiFont(9.5f);
            wait.ForeColor = Accent;
            Heading(finished, "Next", 226);
            steps = Note(finished, "1.  Create your account, or sign in.\n2.  Under Settings, Agent Tools, Agent, turn off\n     \"Run commands without a sandbox\".\n3.  Right-click the tray icon to download the Ajax model.", 32, 258, 496, 96);
            steps.ForeColor = Fore;
            openNow = new Switch { Text = "Open it now", Checked = true };
            Place(finished, openNow, 32, 424, 300, 28);
            close = Button(finished, "Finish", true, 408, 478, 120);
            close.Click += delegate { DialogResult = DialogResult.OK; Close(); };

            if (alreadyThere)
            {
                for (int i = 0; i < state.Length; i++) state[i] = 2;
                review.Visible = false; finished.Visible = true;
                AcceptButton = close;
            }

            pulse.Tick += delegate
            {
                tick++;
                int at = Array.IndexOf(state, 1);
                if (at >= 0) rail.Invalidate(new Rectangle(Px(20), Px(108 + at * 46), Px(30), Px(30)));
                string line = latest;
                if (line != null) { latest = null; if (tick % 2 == 0) activity.Text = line; else latest = line; }
                elapsed.Text = string.Format("Running for {0}:{1:00}", (int)clock.Elapsed.TotalMinutes, clock.Elapsed.Seconds);
            };
            FormClosing += delegate(object o, FormClosingEventArgs e)
            {
                if (running && e.CloseReason == CloseReason.UserClosing)
                {
                    if (Box.Show("Stop installing? You can run setup again later.", SetupName,
                            MessageBoxButtons.YesNo, "Stop", "Keep installing") != DialogResult.Yes) { e.Cancel = true; return; }
                    Abort();
                }
                if (Succeeded) DialogResult = DialogResult.OK;
            };
            Shown += delegate
            {
                int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                TopMost = true; TopMost = false; Activate(); // in front of setup's own window
            };
        }

        // ----- layout helpers -----
        int Px(int v) { return (int)(v * k); }
        void Place(Control parent, Control c, int x, int y, int w, int h)
        {
            c.SetBounds(Px(x), Px(y), Px(w), Px(h));
            parent.Controls.Add(c);
        }
        Label Label(string text, Control parent, int x, int y, int w, int h)
        {
            var label = new SmoothLabel { Text = text, UseMnemonic = false };
            Place(parent, label, x, y, w, h);
            return label;
        }
        LinkLabel Link(Control parent, string text, int x, int y)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, Font = UiFont(9f), LinkColor = Fore, ActiveLinkColor = Accent, VisitedLinkColor = Fore,
                LinkBehavior = LinkBehavior.HoverUnderline };
            Place(parent, link, x, y, 130, 20);
            return link;
        }
        Label Title(Control parent, string text, int y)
        {
            var label = Label(text, parent, 28, y, 520, 46);
            label.Font = UiFont(21f, FontStyle.Bold);
            label.UseCompatibleTextRendering = true;
            return label;
        }
        void Heading(Control parent, string text, int y)
        {
            var label = Note(parent, text, 28, y, 500, 28);
            label.Font = UiFont(13f, FontStyle.Bold);
            label.ForeColor = Fore;
            label.UseCompatibleTextRendering = true;
        }
        Label Note(Control parent, string text, int x, int y, int w, int h)
        {
            var label = Label(text, parent, x, y, w, h);
            label.ForeColor = Dim;
            return label;
        }
        RoundButton Button(Control parent, string text, bool main, int x, int y, int w)
        {
            var button = new RoundButton { Text = text, BackColor = main ? Accent : Hover, ForeColor = main ? Back : Fore };
            if (main) button.Font = UiFont(10.5f, FontStyle.Bold);
            Place(parent, button, x, y, w, 40);
            return button;
        }

        void PaintRail(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brand = UiFont(15f, FontStyle.Bold))
            using (var small = UiFont(9f))
            using (var step = UiFont(10.5f))
            using (var now = UiFont(10.5f, FontStyle.Bold))
            {
                DrawText(g, "Odysseus", brand, Fore, new Rectangle(Px(19), Px(26), Px(190), Px(32)), ContentAlignment.TopLeft);
                TextRenderer.DrawText(g, "Quick Installer", small, new Point(Px(23), Px(56)), Dim);
                for (int i = 0; i < StepNames.Length; i++)
                {
                    var dot = new RectangleF(Px(24), Px(112 + i * 46), Px(22), Px(22));
                    if (i < StepNames.Length - 1)
                        using (var line = new Pen(state[i] == 2 ? Accent : Line, 2 * k))
                            g.DrawLine(line, dot.X + dot.Width / 2, dot.Bottom + 3 * k, dot.X + dot.Width / 2, dot.Bottom + 21 * k);
                    if (state[i] == 2)
                    {
                        using (var fill = new SolidBrush(Accent)) g.FillEllipse(fill, dot);
                        using (var tickPen = new Pen(Back, 2.2f * k))
                            g.DrawLines(tickPen, new PointF[] { new PointF(dot.X + 6 * k, dot.Y + 11 * k), new PointF(dot.X + 10 * k, dot.Y + 15 * k), new PointF(dot.X + 16 * k, dot.Y + 8 * k) });
                    }
                    else
                    {
                        using (var ring = new Pen(state[i] == 3 ? Accent : Line, 2 * k)) g.DrawEllipse(ring, dot);
                        if (state[i] == 1)
                            using (var arc = new Pen(Accent, 2.4f * k)) g.DrawArc(arc, dot, tick * 18 % 360, 100);
                        if (state[i] == 3)
                            using (var cross = new Pen(Accent, 2 * k))
                            {
                                g.DrawLine(cross, dot.X + 7 * k, dot.Y + 7 * k, dot.Right - 7 * k, dot.Bottom - 7 * k);
                                g.DrawLine(cross, dot.Right - 7 * k, dot.Y + 7 * k, dot.X + 7 * k, dot.Bottom - 7 * k);
                            }
                    }
                    DrawText(g, StepNames[i], state[i] == 1 || state[i] == 3 ? now : step, state[i] == 0 ? Dim : Fore,
                        new Rectangle(Px(state[i] == 1 || state[i] == 3 ? 53 : 56), Px(113 + i * 46), Px(160), Px(22)), ContentAlignment.TopLeft);
                }
            }
        }

        static void Open(string url) { try { Process.Start(url); } catch (Exception) { } }

        // ----- running the steps -----
        void Begin()
        {
            bool rebuild = false;
            string venv = VenvPython();
            if (UsesDocker && FindDockerDesktop() == null)
            {
                long free = 0;
                try { free = new DriveInfo(Path.GetPathRoot(home)).AvailableFreeSpace >> 30; } catch (Exception) { }
                if (free > 0 && free < 40 && Box.Show("You have " + free + " GB free. Docker and Odysseus took about 31 GB on our test PC.", SetupName,
                        MessageBoxButtons.YesNo, "Continue", "Cancel") != DialogResult.Yes) return;
            }
            if (!UsesDocker && File.Exists(venv) && Ask(venv, "-c \"import sys; print('%d.%d' % sys.version_info[:2])\"") != "3.12")
            {
                if (Box.Show("Your old setup does not use Python 3.12. Delete its Python folder and build a new one?", SetupName,
                        MessageBoxButtons.YesNo, "Rebuild", "Cancel") != DialogResult.Yes) return;
                rebuild = true;
            }
            review.Visible = false; progress.Visible = true; finished.Visible = false;
            retry.Visible = false; next.Visible = false; stop.Visible = true; stop.Text = "Cancel"; bar.Visible = true;
            donate.Visible = !details.Visible;
            AcceptButton = null;
            for (int i = 0; i < state.Length; i++) state[i] = 0;
            cancelled = false; running = true;
            pulse.Start(); clock.Restart(); elapsed.Visible = true;
            bool web = browser.Checked, useDocker = UsesDocker;
            var worker = new Thread(delegate() { Work(web, rebuild, useDocker); }) { IsBackground = true };
            worker.Start();
        }

        void Work(bool web, bool rebuild, bool useDocker)
        {
            step = 0;
            try
            {
                if (IsAdmin()) throw new SetupProblem("Close this and open setup normally, not as administrator. Otherwise the agent gets administrator rights.");

                Start(step = 0);
                bool gotWinget = true;
                if (!HaveWinget())
                {
                    try { InstallWinget(); }
                    catch (SetupProblem)
                    {
                        if (FindGit() == null || (useDocker ? FindDockerDesktop() == null : FindPython() == null)) throw;
                        gotWinget = false;
                        Add("winget did not install. Continuing, because you have the programs it would add.");
                    }
                }
                Done(step);
                if (!gotWinget) Ui(delegate { state[0] = 3; rail.Invalidate(); });

                Start(step = 1);
                string git = FindGit();
                if (git == null) { Hint("Accept the Windows prompt if one appears."); Winget("Git.Git"); git = FindGit(); }
                if (git == null) throw new SetupProblem("Git did not install. Press Try again, and accept the Windows prompt if one appears.");
                Done(step);

                if (useDocker) DockerSteps(git);
                else NativeSteps(git, web, rebuild);

                Ui(delegate
                {
                    // Stays here until Continue is pressed.
                    running = false; pulse.Stop(); rail.Invalidate(); Succeeded = true;
                    latest = null;
                    heading.Text = "Installation finished";
                    activity.Text = "Press Continue when you are ready.";
                    elapsed.Visible = false;
                    stop.Visible = false; next.Visible = true;
                });
            }
            catch (RestartNeeded ex)
            {
                if (cancelled) return;
                Add(ex.Message);
                Ui(delegate
                {
                    latest = null;
                    running = false; pulse.Stop(); state[step] = 2; rail.Invalidate();
                    NeedsRestart = true;
                    heading.Text = "Restart Windows";
                    activity.Text = ex.Message;
                    bar.Visible = false; elapsed.Visible = false; stop.Text = "Close";
                });
            }
            catch (Exception ex)
            {
                if (cancelled) return;
                Add("ERROR: " + ex.Message);
                int at = step;
                Ui(delegate
                {
                    latest = null;
                    running = false; pulse.Stop(); state[at] = 3; rail.Invalidate();
                    heading.Text = "Setup stopped";
                    activity.Text = ex.Message;
                    bar.Visible = false; elapsed.Visible = false; donate.Visible = false; retry.Visible = true; stop.Text = "Close";
                });
            }
            finally
            {
                try { if (appDir != "") File.WriteAllText(Path.Combine(appDir, "setup.log"), Text_()); } catch (Exception) { }
            }
        }

        void NativeSteps(string git, bool web, bool rebuild)
        {
            Start(step = 2);
            string python = FindPython();
            if (python == null) { Winget("Python.Python.3.12"); python = FindPython(); }
            if (python == null) throw new SetupProblem("Python 3.12 did not install. Press Try again.");
            Done(step);

            Start(step = 3);
            GetCode(git, "launch-windows.ps1");
            Done(step);

            Start(step = 4);
            string venv = VenvPython();
            if (rebuild && Directory.Exists(Path.Combine(home, "venv"))) Directory.Delete(Path.Combine(home, "venv"), true);
            if (!File.Exists(venv)) Must(python, "-m venv \"" + Path.Combine(home, "venv") + "\"", home, "Could not prepare Python.");
            const string failed = "Could not install the Python packages. Show details to read why.";
            Must(venv, "-m pip install --progress-bar off --require-hashes --only-binary=:all: --no-deps -r requirements-bootstrap.txt", home, failed);
            Must(venv, "-m pip install --progress-bar off -r requirements.txt", home, failed);
            Done(step);

            Start(step = 5);
            string env = Path.Combine(home, ".env"), example = Path.Combine(home, ".env.example");
            if (!File.Exists(env) && File.Exists(example)) File.Copy(example, env);
            string marker = Path.Combine(home, "tray-nobrowser");
            if (web) File.Delete(marker); else File.WriteAllText(marker, "");
            File.WriteAllText(Path.Combine(home, "tray-installed"), "ok");
            Done(step);
        }

        void GetCode(string git, string needed)
        {
            if (File.Exists(Path.Combine(home, needed))) return;
            if (Directory.Exists(home) && Directory.GetFileSystemEntries(home).Length > 0)
                throw new SetupProblem(home + " holds other files, perhaps from a download that stopped halfway. Rename or delete that folder, then try again.");
            string part = home + "-unfinished-download";
            Remove(part);
            Must(git, "clone --progress -b main " + Source + " \"" + part + "\"", null, "Could not download Odysseus. Check your internet.");
            if (Directory.Exists(home)) Directory.Delete(home); // empty, checked above
            Directory.Move(part, home);
        }

        // Docker Desktop on the WSL 2 engine; its other engines broke the Odysseus database in our tests.
        void DockerSteps(string git)
        {
            Start(step = 2);
            if (!CanVirtualize())
                throw new SetupProblem("Your PC has virtualization turned off, and Docker needs it. Turn it on in the BIOS (Intel VT-x or AMD SVM), or close this and install directly on Windows.");
            const string restart = "WSL 2 is installed and needs a restart. Restart Windows, then open this setup again. It continues from here.";
            string boot = BootTime(), marked = "";
            try { if (File.Exists(DockerMark())) marked = File.ReadAllText(DockerMark()); } catch (Exception) { }
            if (boot != "" && marked == boot) throw new RestartNeeded(restart);
            if (!HaveWsl())
            {
                Hint("Accept the Windows prompt. This takes a while.");
                int done = AsAdmin(WslProgram ?? "wsl.exe", "--install --no-distribution");
                // The WSL that older Windows versions carry may only know how to update itself.
                if (done != 0 && done != 3010) AsAdmin(WslProgram ?? "wsl.exe", "--update");
                if (done != 0 && done != 3010 && !HaveWsl()) throw new SetupProblem("WSL 2 did not install. Run Windows Update, then press Try again.");
                try { File.WriteAllText(DockerMark(), boot == "" ? "docker" : boot); } catch (Exception) { }
                throw new RestartNeeded(restart);
            }
            if (WslTooOld())
            {
                Hint("Updating WSL 2. Accept the Windows prompt.");
                AsAdmin(WslProgram ?? "wsl.exe", "--update");
                if (WslTooOld()) throw new SetupProblem("Docker needs a newer WSL. Run Windows Update, then press Try again.");
            }
            Done(step);

            Start(step = 3);
            if (FindDockerDesktop() == null) Hint("Downloading Docker Desktop. This takes a while.");
            if (FindDockerDesktop() == null)
                Winget("Docker.DockerDesktop", " --override \"install --quiet --accept-license --user --backend=wsl-2\"");
            if (FindDockerDesktop() == null) throw new SetupProblem("Docker Desktop did not install. Press Try again, or show details to read why.");
            AddDockerPath();
            string kernel = Ask(DockerExe(), "info --format {{.KernelVersion}}");
            if (kernel == "")
            {
                Hint("Starting Docker Desktop. If its window asks you to sign in, skip it.");
                if (DockerProgram == null) Process.Start(FindDockerDesktop());
                for (int i = 0; i < 80 && kernel == ""; i++)
                {
                    if (cancelled) throw new OperationCanceledException();
                    Thread.Sleep(Pause);
                    kernel = Ask(DockerExe(), "info --format {{.KernelVersion}}");
                }
            }
            if (kernel == "") throw new SetupProblem("Docker did not start. Restart Windows and try again. If it still fails, turn on virtualization in your PC's BIOS.");
            Add("Docker engine: " + kernel);
            if (kernel.IndexOf("microsoft", StringComparison.OrdinalIgnoreCase) < 0)
                throw new SetupProblem("Docker does not use WSL 2. In Docker Desktop, open Settings, General, choose the WSL 2 engine and apply. Then press Try again.");
            Done(step);

            Start(step = 4);
            GetCode(git, "docker-compose.yml");
            string env = Path.Combine(home, ".env"), example = Path.Combine(home, ".env.example");
            if (!File.Exists(env) && File.Exists(example)) File.Copy(example, env);
            Done(step);

            Start(step = 5);
            Hint("Downloading the containers. This takes a while.");
            Must(DockerExe(), "compose up -d", home, "Could not start the containers. Show details to read why.");
            int code;
            var published = Regex.Match(Run(DockerExe(), "compose port odysseus 7000", home, null, 20000, out code), @":(\d+)\s*$");
            string url = "http://127.0.0.1:" + (published.Success ? published.Groups[1].Value : "7011");
            latest = "Waiting for Odysseus to answer.";
            bool up = false;
            for (int i = 0; i < 100 && !up; i++)
            {
                if (cancelled) throw new OperationCanceledException();
                up = Answers(url);
                if (!up) Thread.Sleep(Pause);
            }
            if (!up)
            {
                Add(Run(DockerExe(), "compose logs --no-color --tail 60 odysseus", home, null, 30000, out code));
                throw new SetupProblem("The containers run, but Odysseus does not answer. Show details to read its log.");
            }
            try { File.Delete(DockerMark()); } catch (Exception) { }
            Ui(delegate
            {
                link.Text = url;
                wait.Visible = false; // it already answers
                steps.Text = "1.  Create your account, or sign in.\n2.  Right-click the tray icon to download the Ajax model.";
            });
            Done(step);
        }

        public static int Pause = 3000; // tests shorten it

        static bool Answers(string url)
        {
            try
            {
                var ask = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                ask.Timeout = 5000; ask.AllowAutoRedirect = false; ask.Proxy = null;
                using (ask.GetResponse()) return true;
            }
            catch (System.Net.WebException e) { return e.Response != null && (int)((System.Net.HttpWebResponse)e.Response).StatusCode < 500; }
        }

        // Runs one command with administrator rights; Windows asks first.
        static int AsAdmin(string program, string args)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = WslProgram == null, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                throw new SetupProblem(e.NativeErrorCode == 1223 ? "Windows did not get permission. Press Try again and accept the prompt."
                    : "This Windows has no WSL. Run Windows Update, then press Try again.");
            }
        }

        void Hint(string text) { Ui(delegate { activity.Text = text; }); }

        public static string TestBoot; // tests set it

        static string BootTime()
        {
            if (TestBoot != null) return TestBoot;
            return Wmi("SELECT LastBootUpTime FROM Win32_OperatingSystem", "LastBootUpTime");
        }

        // Only a clear "off" counts; when Windows does not say, setup goes on.
        static bool CanVirtualize()
        {
            if (Wmi("SELECT HypervisorPresent FROM Win32_ComputerSystem", "HypervisorPresent") == "True") return true;
            return Wmi("SELECT VirtualizationFirmwareEnabled FROM Win32_Processor", "VirtualizationFirmwareEnabled") != "False";
        }

        static string Wmi(string query, string field)
        {
            try
            {
                using (var search = new ManagementObjectSearcher(query))
                    foreach (ManagementObject o in search.Get()) return Convert.ToString(o[field]);
            }
            catch (Exception) { }
            return "";
        }

        static string DockerMark() { return Path.Combine(appDir == "" ? Path.GetTempPath() : appDir, "setup-docker.txt"); }
        static string DockerExe() { return DockerProgram ?? "docker"; }

        static string WslVersion()
        {
            Environment.SetEnvironmentVariable("WSL_UTF8", "1"); // plain text instead of UTF-16
            return Ask(WslProgram ?? "wsl.exe", "--version");
        }
        public static bool HaveWsl() { return WslVersion() != ""; }
        static bool WslTooOld()
        {
            var m = Regex.Match(WslVersion(), @"\d+\.\d+\.\d+");
            return !m.Success || new System.Version(m.Value) < new System.Version(2, 1, 5); // Docker's minimum
        }

        public static string FindDockerDesktop()
        {
            if (DockerProgram != null) return File.Exists(DockerProgram) ? DockerProgram : null;
            foreach (string folder in DockerFolders())
                if (File.Exists(Path.Combine(folder, "Docker Desktop.exe"))) return Path.Combine(folder, "Docker Desktop.exe");
            return null;
        }
        static string[] DockerFolders()
        {
            return new string[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs\\DockerDesktop"),
                                  Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker\\Docker") };
        }
        // Programs started before Docker was installed do not have it on their PATH.
        public static void AddDockerPath()
        {
            string path = Environment.GetEnvironmentVariable("Path") ?? "";
            foreach (string folder in DockerFolders())
            {
                string bin = Path.Combine(folder, "resources\\bin");
                if (Directory.Exists(bin) && path.IndexOf(bin, StringComparison.OrdinalIgnoreCase) < 0) path += ";" + bin;
            }
            Environment.SetEnvironmentVariable("Path", path);
        }

        class RestartNeeded : Exception { public RestartNeeded(string message) : base(message) { } }
        class SetupProblem : Exception { public SetupProblem(string message) : base(message) { } }

        void Ui(Action action) { try { BeginInvoke(action); } catch (InvalidOperationException) { } }
        string Text_() { lock (log) return log.ToString(); }

        void Start(int step)
        {
            if (cancelled) throw new OperationCanceledException();
            Add("== " + StepText[step]);
            Ui(delegate
            {
                state[step] = 1; rail.Invalidate(); latest = null;
                heading.Text = StepText[step];
                activity.Text = "";
                bar.Value = step * 1000 / StepNames.Length;
            });
        }

        void Done(int step)
        {
            Ui(delegate { state[step] = 2; rail.Invalidate(); bar.Value = (step + 1) * 1000 / StepNames.Length; });
        }

        void Add(string line)
        {
            lock (log) log.Append(line + "\r\n");
            Ui(delegate { details.AppendText(line + "\r\n"); });
        }

        void Abort()
        {
            cancelled = true; running = false;
            var p = current;
            if (p == null) return;
            // pip and git start programs of their own.
            try
            {
                if (Path.DirectorySeparatorChar == '\\')
                    using (var kill = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { CreateNoWindow = true, UseShellExecute = false }))
                        kill.WaitForExit(10000);
                else p.Kill();
            }
            catch (Exception) { }
        }

        // Git marks some of its files read only, which blocks deleting them.
        static void Remove(string folder)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }

        // Runs a program without a window and shows what it prints.
        void Must(string program, string args, string folder, string problem)
        {
            if (cancelled) throw new OperationCanceledException();
            var info = new ProcessStartInfo(program, args);
            info.UseShellExecute = false; info.CreateNoWindow = true;
            info.RedirectStandardOutput = true; info.RedirectStandardError = true;
            info.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            info.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            if (folder != null) info.WorkingDirectory = folder;
            using (var p = new Process())
            {
                p.StartInfo = info;
                DataReceivedEventHandler line = delegate(object o, DataReceivedEventArgs e)
                {
                    // winget draws progress with symbols; keep lines that say something.
                    if (e.Data == null || !Regex.IsMatch(e.Data, "[A-Za-z]{2}")) return;
                    string text = e.Data.Trim();
                    var part = Regex.Match(text, @"^Receiving objects:\s+(\d+)%");
                    if (part.Success)
                    {
                        int value = (3000 + int.Parse(part.Groups[1].Value) * 10) / StepNames.Length;
                        latest = text;
                        Ui(delegate { bar.Value = value; });
                        if (part.Groups[1].Value != "100") return; // one line in the log, not hundreds
                    }
                    // Docker prints each layer again and again.
                    if (!Regex.IsMatch(text, @"(Downloading|Extracting|Waiting|Pulling fs layer|Verifying Checksum|Download complete)\b")) Add(text);
                    latest = text.Length > 130 ? text.Substring(0, 127) + "..." : text;
                };
                p.OutputDataReceived += line;
                p.ErrorDataReceived += line;
                p.Start();
                current = p;
                if (cancelled) Abort(); // pressed while it was starting
                p.BeginOutputReadLine(); p.BeginErrorReadLine();
                p.WaitForExit();
                current = null;
                if (cancelled) throw new OperationCanceledException();
                if (p.ExitCode != 0) { Add("Exit code " + p.ExitCode); throw new SetupProblem(problem); }
            }
        }

        // Microsoft's own PowerShell module, used when Windows came without winget.
        public const string GetWinget = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; " +
            "[Net.ServicePointManager]::SecurityProtocol='Tls12'; " +
            "Install-PackageProvider NuGet -Scope CurrentUser -Force | Out-Null; " +
            "Install-Module Microsoft.WinGet.Client -Repository PSGallery -Scope CurrentUser -Force; " +
            "Repair-WinGetPackageManager\"";

        public const string NoWinget = "Could not install winget. Get App Installer from the Microsoft Store, then try again.";

        public static bool HaveWinget() { return Ask(WingetPath(), "--version") != ""; }

        void InstallWinget()
        {
            // Queued like the step heading, which would otherwise clear it.
            Ui(delegate { activity.Text = "Downloading from Microsoft. This takes a while."; });
            Must(PowerShellProgram ?? "powershell.exe", GetWinget, null, NoWinget);
            if (!HaveWinget()) throw new SetupProblem(NoWinget);
        }

        void Winget(string id, string more = "")
        {
            try { Must(WingetPath(), "install --id " + id + " -e --source winget --accept-source-agreements --accept-package-agreements" + more, null, ""); }
            catch (SetupProblem) { } // the check that follows decides
            catch (System.ComponentModel.Win32Exception) { throw new SetupProblem(NoWinget); }
            // Pick up the folders the installer added to PATH.
            string path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) + ";" +
                          Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User);
            if (path.Length > 1) Environment.SetEnvironmentVariable("Path", path);
        }

        // A winget installed a moment ago is not on this program's PATH yet.
        public static string WingetPath()
        {
            if (WingetProgram != null) return WingetProgram;
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft\\WindowsApps\\winget.exe");
            return File.Exists(alias) ? alias : "winget";
        }

        static string Ask(string program, string args)
        {
            int code;
            string text = Run(program, args, null, null, 20000, out code);
            return code == 0 ? text.Trim() : "";
        }

        public static string FindGit()
        {
            if (GitProgram != null) return File.Exists(GitProgram) ? GitProgram : null;
            var folders = new List<string>((Environment.GetEnvironmentVariable("Path") ?? "").Split(';'));
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git\\cmd"));
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs\\Git\\cmd"));
            foreach (string folder in folders)
                try { string exe = Path.Combine(folder.Trim(), "git.exe"); if (folder.Trim() != "" && File.Exists(exe)) return exe; }
                catch (ArgumentException) { }
            return null;
        }

        // Python 3.12 only: the newest Python can lack builds of some packages.
        public static string FindPython()
        {
            if (PythonProgram != null) return File.Exists(PythonProgram) ? PythonProgram : null;
            string exe = Ask("py", "-3.12 -c \"import sys; print(sys.executable)\"");
            if (exe != "" && File.Exists(exe)) return exe;
            foreach (string root in new string[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs\\Python"),
                                                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
            {
                exe = Path.Combine(root, "Python312\\python.exe");
                if (File.Exists(exe)) return exe;
            }
            return null;
        }

        string VenvPython()
        {
            return Path.Combine(Path.Combine(Path.Combine(home, "venv"), "Scripts"), "python.exe");
        }

        static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator) && Path.DirectorySeparatorChar == '\\'; }
            catch (Exception) { return false; }
        }
    }
}
