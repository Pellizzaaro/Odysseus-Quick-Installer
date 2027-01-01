// The window that installs Odysseus: review, progress, done.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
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
        public static string GitProgram, PythonProgram, WingetProgram;
        public static string Source = "https://github.com/odysseus-dev/odysseus.git";

        static readonly string[] StepNames = { "Git", "Python 3.12", "Odysseus", "Python packages", "Finishing" };
        static readonly string[] StepText = { "Installing Git", "Installing Python 3.12", "Downloading Odysseus", "Installing Python packages", "Saving your choices" };

        readonly string home;
        readonly float k;
        readonly int[] state = new int[StepNames.Length]; // 0 waiting, 1 running, 2 done, 3 failed
        readonly Panel rail, review, progress, finished;
        readonly TextBox token, details;
        readonly CheckBox browser;
        readonly Label heading, activity, elapsed, tokenHelp;
        readonly Stopwatch clock = new Stopwatch();
        readonly RoundBar bar;
        readonly RoundButton install, stop, showDetails, close, retry;
        readonly StringBuilder log = new StringBuilder();
        readonly System.Windows.Forms.Timer pulse = new System.Windows.Forms.Timer { Interval = 60 };
        volatile bool cancelled, running;
        volatile Process current;
        int tick;
        public bool Succeeded { get; private set; }

        public SetupWizard(string home)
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

            rail = new Panel { BackColor = Color.FromArgb(24, 26, 32) };
            Place(this, rail, 0, 0, 220, 540);
            rail.Paint += PaintRail;

            review = new Panel(); progress = new Panel { Visible = false }; finished = new Panel { Visible = false };
            foreach (var page in new Panel[] { review, progress, finished }) Place(this, page, 220, 0, 560, 540);

            // Review page
            Title(review, "Review and install", 28);
            Note(review, "Setup adds what is missing and keeps what you have.", 32, 72, 500, 24);
            var list = new Panel();
            Place(review, list, 32, 102, 496, 172);
            bool[] have = { FindGit() != null, FindPython() != null, File.Exists(Path.Combine(home, "launch-windows.ps1")), false };
            bool packages = File.Exists(VenvPython());
            string[] what = { "Downloads the Odysseus code", "Runs Odysseus", "The app, saved in " + home, "What the app needs; takes a few minutes" };
            list.Paint += delegate(object o, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Round(new RectangleF(0, 0, list.Width - 1, list.Height - 1), 10 * k))
                using (var brush = new SolidBrush(Hover)) g.FillPath(brush, path);
                using (var name = UiFont(10.5f, FontStyle.Bold))
                using (var small = UiFont(9f))
                    for (int i = 0; i < 4; i++)
                    {
                        int y = Px(8 + i * 40);
                        TextRenderer.DrawText(g, StepNames[i], name, new Point(Px(16), y), Fore, TextFormatFlags.NoPrefix);
                        TextRenderer.DrawText(g, what[i], small, new Rectangle(Px(16), y + Px(18), Px(380), Px(18)), Dim,
                            TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis);
                        TextRenderer.DrawText(g, have[i] ? "You have it" : i == 3 && packages ? "Will check" : "Will install", small, new Rectangle(Px(370), y + Px(8), Px(110), Px(20)),
                            have[i] || (i == 3 && packages) ? Dim : Accent, TextFormatFlags.Right);
                    }
            };

            browser = new Switch { Text = "Let the agent open web pages (adds about 200 MB)", Checked = true };
            Place(review, browser, 32, 288, 496, 28);

            bool saved = HasToken(Path.Combine(home, ".env"));
            Label("Hugging Face token (optional)", review, 32, 332, 300, 22);
            var how = new LinkLabel { Text = "How do I get one?", LinkColor = Accent, ActiveLinkColor = Fore, AutoSize = true,
                LinkBehavior = LinkBehavior.HoverUnderline, Visible = !saved };
            Place(review, how, 398, 332, 130, 22);
            var field = new Panel { BackColor = Hover };
            Place(review, field, 32, 358, 496, 36);
            field.BackColor = Back;
            field.Paint += delegate(object o, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Round(new RectangleF(0, 0, field.Width - 1, field.Height - 1), 8 * k))
                using (var brush = new SolidBrush(Hover)) e.Graphics.FillPath(brush, path);
            };
            token = new TextBox { BorderStyle = BorderStyle.None, BackColor = Hover, ForeColor = Fore, UseSystemPasswordChar = true, Enabled = !saved };
            Place(field, token, 12, 8, 472, 22);
            tokenHelp = Note(review, saved ? "You already saved a token." : "Leave it empty to skip. It stays on this PC and goes only to Hugging Face.", 32, 400, 496, 44);
            how.LinkClicked += delegate
            {
                tokenHelp.Text = "Sign in, press Create new token, choose Read, then paste it here.\nIt starts with hf_. Treat it like a password.";
                Open("https://huggingface.co/settings/tokens");
            };

            Note(review, "Pressing Install accepts the licence terms of the programs listed.", 32, 444, 496, 22);
            install = Button(review, "Install", true, 408, 478, 120);
            var later = Button(review, "Cancel", false, 292, 478, 104);
            later.Click += delegate { Close(); };
            install.Click += delegate { Begin(); };
            AcceptButton = install;

            // Progress page
            heading = Title(progress, "Installing", 120);
            bar = new RoundBar();
            Place(progress, bar, 34, 176, 492, 10);
            activity = Note(progress, "", 32, 198, 496, 44);
            activity.UseMnemonic = false;
            elapsed = Note(progress, "", 32, 248, 300, 22);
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
            showDetails.Click += delegate
            {
                details.Visible = !details.Visible;
                showDetails.Text = details.Visible ? "Hide details" : "Show details";
                if (details.Visible) { details.SelectionStart = details.TextLength; details.ScrollToCaret(); }
            };
            stop.Click += delegate { Close(); };
            retry.Click += delegate { Begin(); };

            // Done page
            Title(finished, "Odysseus is installed", 120);
            Note(finished, "Next:\n\n1.  Right-click the tray icon beside the clock, start the server and\n     open Odysseus.\n2.  Create your account.\n3.  Under Settings, Agent Tools, Agent, turn off\n     \"Run commands without a sandbox\".\n4.  Right-click the tray icon again to download the Ajax model.", 32, 180, 496, 220);
            close = Button(finished, "Finish", true, 408, 478, 120);
            close.Click += delegate { DialogResult = DialogResult.OK; Close(); };

            pulse.Tick += delegate
            {
                tick++; rail.Invalidate();
                elapsed.Text = string.Format("Running for {0}:{1:00}", (int)clock.Elapsed.TotalMinutes, clock.Elapsed.Seconds);
            };
            FormClosing += delegate(object o, FormClosingEventArgs e)
            {
                if (running && e.CloseReason == CloseReason.UserClosing)
                {
                    if (Box.Show("Stop installing? You can run setup again later.", "Odysseus Quick Installer",
                            MessageBoxButtons.YesNo, "Stop", "Keep installing") != DialogResult.Yes) { e.Cancel = true; return; }
                    Abort();
                }
                if (Succeeded) DialogResult = DialogResult.OK;
            };
            Shown += delegate { int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4); };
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
            var label = new Label { Text = text, UseMnemonic = false };
            Place(parent, label, x, y, w, h);
            return label;
        }
        Label Title(Control parent, string text, int y)
        {
            var label = Label(text, parent, 28, y, 510, 40);
            label.Font = UiFont(19f, FontStyle.Bold);
            return label;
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
            {
                TextRenderer.DrawText(g, "Odysseus", brand, new Point(Px(22), Px(28)), Fore);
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
                    TextRenderer.DrawText(g, StepNames[i], step, new Point(Px(56), Px(112 + i * 46)), state[i] == 0 ? Dim : Fore);
                }
            }
        }

        static void Open(string url) { try { Process.Start(url); } catch (Exception) { } }

        // ----- running the steps -----
        void Begin()
        {
            string key = token.Text.Trim();
            if (key != "" && !Regex.IsMatch(key, "^hf_[A-Za-z0-9]+$"))
            {
                tokenHelp.Text = "That is not a token. A token starts with hf_ and has no spaces.\nClear the box to skip.";
                tokenHelp.ForeColor = Accent;
                token.Focus();
                return;
            }
            bool rebuild = false;
            string venv = VenvPython();
            if (File.Exists(venv) && Ask(venv, "-c \"import sys; print('%d.%d' % sys.version_info[:2])\"") != "3.12")
            {
                if (Box.Show("Your old setup does not use Python 3.12. Delete its Python folder and build a new one?", "Odysseus Quick Installer",
                        MessageBoxButtons.YesNo, "Rebuild", "Cancel") != DialogResult.Yes) return;
                rebuild = true;
            }
            review.Visible = false; progress.Visible = true; finished.Visible = false;
            retry.Visible = false; stop.Text = "Cancel"; bar.Visible = true;
            AcceptButton = null;
            for (int i = 0; i < state.Length; i++) state[i] = 0;
            cancelled = false; running = true;
            pulse.Start(); clock.Restart(); elapsed.Visible = true;
            bool web = browser.Checked;
            var worker = new Thread(delegate() { Work(key, web, rebuild); }) { IsBackground = true };
            worker.Start();
        }

        void Work(string key, bool web, bool rebuild)
        {
            int step = 0;
            try
            {
                if (IsAdmin()) throw new SetupProblem("Close this and open setup normally, not as administrator. Otherwise the agent gets administrator rights.");

                Start(step = 0);
                string git = FindGit();
                if (git == null) { Winget("Git.Git"); git = FindGit(); }
                if (git == null) throw new SetupProblem("Git did not install. Press Try again, and accept the Windows prompt if one appears.");
                Done(step);

                Start(step = 1);
                string python = FindPython();
                if (python == null) { Winget("Python.Python.3.12"); python = FindPython(); }
                if (python == null) throw new SetupProblem("Python 3.12 did not install. Press Try again.");
                Done(step);

                Start(step = 2);
                if (!File.Exists(Path.Combine(home, "launch-windows.ps1")))
                {
                    if (Directory.Exists(home) && Directory.GetFileSystemEntries(home).Length > 0)
                        throw new SetupProblem(home + " holds other files, perhaps from a download that stopped halfway. Rename or delete that folder, then try again.");
                    string part = home + "-unfinished-download";
                    Remove(part);
                    Must(git, "clone --progress -b main " + Source + " \"" + part + "\"", null, "Could not download Odysseus. Check your internet.");
                    if (Directory.Exists(home)) Directory.Delete(home); // empty, checked above
                    Directory.Move(part, home);
                }
                Done(step);

                Start(step = 3);
                string venv = VenvPython();
                if (rebuild && Directory.Exists(Path.Combine(home, "venv"))) Directory.Delete(Path.Combine(home, "venv"), true);
                if (!File.Exists(venv)) Must(python, "-m venv \"" + Path.Combine(home, "venv") + "\"", home, "Could not prepare Python.");
                const string failed = "Could not install the Python packages. Show details to read why.";
                Must(venv, "-m pip install --progress-bar off --require-hashes --only-binary=:all: --no-deps -r requirements-bootstrap.txt", home, failed);
                Must(venv, "-m pip install --progress-bar off -r requirements.txt", home, failed);
                Done(step);

                Start(step = 4);
                string env = Path.Combine(home, ".env"), example = Path.Combine(home, ".env.example");
                if (!File.Exists(env) && File.Exists(example)) File.Copy(example, env);
                if (key != "" && !HasToken(env)) File.AppendAllText(env, "\r\nHF_TOKEN=" + key + "\r\n");
                string marker = Path.Combine(home, "tray-nobrowser");
                if (web) File.Delete(marker); else File.WriteAllText(marker, "");
                File.WriteAllText(Path.Combine(home, "tray-installed"), "ok");
                Done(step);

                Ui(delegate
                {
                    running = false; pulse.Stop(); rail.Invalidate(); Succeeded = true;
                    progress.Visible = false; finished.Visible = true;
                    AcceptButton = close; close.Focus();
                });
            }
            catch (Exception ex)
            {
                if (cancelled) return;
                Add("ERROR: " + ex.Message);
                int at = step;
                Ui(delegate
                {
                    running = false; pulse.Stop(); state[at] = 3; rail.Invalidate();
                    heading.Text = "Setup stopped";
                    activity.Text = ex.Message;
                    bar.Visible = false; elapsed.Visible = false; retry.Visible = true; stop.Text = "Close";
                });
            }
            finally
            {
                try { if (appDir != "") File.WriteAllText(Path.Combine(appDir, "setup.log"), Text_()); } catch (Exception) { }
            }
        }

        class SetupProblem : Exception { public SetupProblem(string message) : base(message) { } }

        void Ui(Action action) { try { BeginInvoke(action); } catch (InvalidOperationException) { } }
        string Text_() { lock (log) return log.ToString(); }

        void Start(int step)
        {
            if (cancelled) throw new OperationCanceledException();
            Add("== " + StepText[step]);
            Ui(delegate
            {
                state[step] = 1; rail.Invalidate();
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
                        int value = (2000 + int.Parse(part.Groups[1].Value) * 10) / StepNames.Length;
                        Ui(delegate { bar.Value = value; activity.Text = text; });
                        if (part.Groups[1].Value != "100") return; // one line in the log, not hundreds
                    }
                    Add(text);
                    Ui(delegate { activity.Text = text.Length > 130 ? text.Substring(0, 127) + "..." : text; });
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

        void Winget(string id)
        {
            string winget = WingetProgram ?? "winget";
            try
            {
                Must(winget, "install --id " + id + " -e --source winget --accept-source-agreements --accept-package-agreements", null, "");
            }
            catch (SetupProblem) { } // the check that follows decides
            catch (System.ComponentModel.Win32Exception)
            {
                throw new SetupProblem("winget is missing. Install App Installer from the Microsoft Store, then try again.");
            }
            // Pick up the folders the installer added to PATH.
            string path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) + ";" +
                          Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User);
            if (path.Length > 1) Environment.SetEnvironmentVariable("Path", path);
        }

        static string Ask(string program, string args)
        {
            int code;
            string text = Run(program, args, null, null, 20000, out code);
            return code == 0 ? text.Trim() : "";
        }

        static string FindGit()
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
        static string FindPython()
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

        static bool HasToken(string env)
        {
            try { return File.Exists(env) && Regex.IsMatch(File.ReadAllText(env), @"(?m)^HF_TOKEN=\S"); }
            catch (IOException) { return false; }
        }

        static bool IsAdmin()
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator) && Path.DirectorySeparatorChar == '\\'; }
            catch (Exception) { return false; }
        }
    }
}
