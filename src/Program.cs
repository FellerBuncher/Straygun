// Straygun: replacement for Bamseco's Raygun 2.5 (A-10C UFC master caution light).
//
//   Straygun.exe             installed copy: tray icon. Anywhere else: the setup window.
//   Straygun.exe /S [/NOAUTOSTART]   silent install        /UNINSTALL   silent uninstall
//   Straygun.exe /UPDATE     silent update (used by the self-updater; keeps the autostart setting)
//   Straygun.exe --app       run the tray app from any folder
//   Straygun.exe --console   run without tray, log to the console
//   Straygun.exe --test | --on | --off      blink / force the lamp and exit
//   Straygun.exe --check-update             print what the updater would do and exit
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Straygun")]
[assembly: AssemblyProduct("Straygun")]
[assembly: AssemblyDescription("DCS master caution light for the A-10C UFC")]
[assembly: AssemblyVersion("4.1.0.0")]
[assembly: AssemblyFileVersion("4.1.0.0")]

namespace Straygun
{
    static class Program
    {
        public const string Version = "4.1";
        public static string AppDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        /// <summary>Hands back memory Windows can reuse; the app needs very little once running.</summary>
        public static void Trim()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1));
        }

        public static void LowerPriority()
        {
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        }

        static void Error(string text) { MessageBox.Show(text, "Straygun", MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        [STAThread]
        static int Main(string[] argv)
        {
            var args = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in argv) args.Add(a.Replace('-', '/').TrimStart('/').Insert(0, "/"));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // ----- installer -----
            if (args.Contains("/UNINSTALL")) { Setup.Uninstall(delegate { }); return 0; }
            if (args.Contains("/S") || args.Contains("/UPDATE"))
            {
                bool update = args.Contains("/UPDATE");
                Setup.WaitForOldApp = update;
                Log.Path = Path.Combine(Setup.InstallDir, "Straygun.log");   // silent setup reports to the app's log
                try
                {
                    bool? auto = update ? (bool?)null : !args.Contains("/NOAUTOSTART");
                    if (update && !Setup.IsInstalled) auto = true;
                    Setup.Install(auto, Environment.GetEnvironmentVariable("STRAYGUN_TEST_NOSTART") == null, delegate (string s) { Log.Info("setup: {0}", s.Trim()); });
                }
                catch (Exception e)
                {
                    Log.Info("setup failed: {0}", e);
                    if (!update) Error("Straygun setup failed:\n" + e.Message);
                    return 1;
                }
                return 0;
            }

            bool console = args.Contains("/CONSOLE") || args.Contains("/CHECK/UPDATE");
            if (console) { AttachConsole(-1); Log.ToConsole = true; Console.WriteLine(); }

            if (args.Contains("/CHECK/UPDATE"))
            {
                var r = Updater.Latest();
                Console.WriteLine("this version {0}, latest release {1} ({2}), installer {3} bytes, digest {4}",
                    Updater.Current, r == null ? "?" : r.Tag, r == null ? "-" : (r.Version > Updater.Current ? "newer: would update" : "not newer: nothing to do"),
                    r == null ? 0 : r.Size, r == null ? "-" : r.Digest);
                return 0;
            }

            bool installedCopy = string.Equals(Path.GetFullPath(AppDir).TrimEnd('\\'), Path.GetFullPath(Setup.InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            bool lampCommand = args.Contains("/TEST") || args.Contains("/ON") || args.Contains("/OFF");
            if (!installedCopy && !console && !lampCommand && !args.Contains("/APP"))
            {
                Application.Run(new SetupForm());
                return 0;
            }

            // ----- the app -----
            Log.Path = Path.Combine(AppDir, "Straygun.log");
            LowerPriority();
            var cfg = Settings.Load(Path.Combine(AppDir, "settings.xml"));

            if (lampCommand)
            {
                var light = new Light(cfg);
                if (!light.Open(true)) { Error(string.Format("A-10C UFC (VID {0:X4} PID {1:X4}) not found.", cfg.Vid, cfg.Pid)); return 1; }
                if (args.Contains("/TEST"))
                {
                    for (int i = 0; i < 6; i++) { light.Set(i % 2 == 0, true, true); Thread.Sleep(500); }
                    light.Set(false, true, true);
                }
                else light.Set(args.Contains("/ON"), true, true);
                light.Close();
                return 0;
            }

            // Right after an update the port can stay busy for a moment (the installer may still hold
            // an inherited copy of the old app's socket), so retry for up to 6 s before giving up.
            Bridge bridge = null;
            for (int attempt = 1; bridge == null; attempt++)
            {
                try { bridge = new Bridge(cfg); }
                catch (Exception e)
                {
                    if (e is System.Net.Sockets.SocketException && attempt < 24) { Thread.Sleep(250); continue; }
                    Log.Info("cannot listen on UDP port {0}: {1}", cfg.Port, e.Message);
                    Error("Cannot listen on UDP port " + cfg.Port + " (" + e.Message + ").\n\nStraygun (or the old Raygun) is probably already running.");
                    return 1;
                }
                if (attempt > 1) Log.Info("UDP port {0} free after {1} tries", cfg.Port, attempt);
            }

            if (console)
            {
                var done = new ManualResetEvent(false);
                Console.CancelKeyPress += delegate (object s, ConsoleCancelEventArgs e) { e.Cancel = true; done.Set(); };
                bridge.Start();
                done.WaitOne();
                bridge.Stop();
                return 0;
            }

            Application.Run(new TrayApp(bridge, cfg));
            return 0;
        }
    }

    sealed class TrayApp : ApplicationContext
    {
        readonly Bridge bridge;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer ui;
        readonly Icon iconLit, iconIdle, iconNoDev;
        readonly ToolStripMenuItem status, auto, on, off;
        readonly SynchronizationContext sync;
        int ticks;
        string lastKey, lastText;

        public TrayApp(Bridge bridge, Settings cfg)
        {
            this.bridge = bridge;
            iconLit = MakeIcon(Color.FromArgb(255, 170, 0));
            iconIdle = MakeIcon(Color.FromArgb(90, 90, 90));
            iconNoDev = MakeIcon(Color.FromArgb(200, 40, 40));

            var menu = new ContextMenuStrip();
            status = new ToolStripMenuItem("") { Enabled = false };
            auto = new ToolStripMenuItem("Auto (follow DCS)", null, delegate { bridge.SetMode(Bridge.ModeAuto); Refresh(); });
            on = new ToolStripMenuItem("Force light ON", null, delegate { bridge.SetMode(Bridge.ModeOn); Refresh(); });
            off = new ToolStripMenuItem("Force light OFF", null, delegate { bridge.SetMode(Bridge.ModeOff); Refresh(); });
            menu.Items.Add(status);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.AddRange(new ToolStripItem[] { auto, on, off, new ToolStripSeparator() });
            menu.Items.Add("Test (blink)", null, delegate { bridge.Blink(); });
            menu.Items.Add("Check for updates", null, delegate { CheckUpdates(true); });
            menu.Items.Add("Open log", null, delegate { try { Process.Start(Log.Path); } catch { } });
            menu.Items.Add("Exit", null, delegate { Quit(); });
            menu.Opening += delegate { Refresh(); };

            tray = new NotifyIcon { Icon = iconIdle, ContextMenuStrip = menu, Visible = true };
            sync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            bridge.Start();

            ui = new System.Windows.Forms.Timer { Interval = 1000 };
            ui.Tick += delegate
            {
                Refresh();
                if (++ticks % 60 == 0) Program.LowerPriority();   // some "game booster" tools reset it
            };
            ui.Start();
            Refresh();

            if (cfg.CheckUpdates) CheckUpdates(false); else Program.Trim();
        }

        void CheckUpdates(bool manual)
        {
            var t = new Thread(delegate ()
            {
                bool restart;
                string msg = Updater.Run(manual, out restart);
                sync.Post(delegate
                {
                    if (msg != null) tray.ShowBalloonTip(5000, "Straygun", msg, ToolTipIcon.Info);
                    if (restart) Quit();
                    else Program.Trim();
                }, null);
            });
            t.IsBackground = true;
            t.Name = "update";
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        void Refresh()
        {
            var light = bridge.Light;
            string key = !light.Connected ? "nodev" : (light.State == 1 || bridge.Flashing) ? "lit" : "idle";
            if (key != lastKey) { tray.Icon = key == "nodev" ? iconNoDev : key == "lit" ? iconLit : iconIdle; lastKey = key; }
            string text = (light.Connected ? "UFC connected" : "UFC NOT connected") + ", " +
                          (bridge.Flashing ? "caution flashing" : bridge.GameActive ? "DCS active" : "waiting for DCS");
            if (text != lastText)
            {
                lastText = text;
                string tip = "Straygun " + Program.Version + "\n" + text;
                tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                status.Text = text;
            }
            int m = bridge.Mode;
            auto.Checked = m == Bridge.ModeAuto; on.Checked = m == Bridge.ModeOn; off.Checked = m == Bridge.ModeOff;
        }

        void Quit()
        {
            ui.Stop();
            tray.Visible = false;
            bridge.Stop();
            ExitThread();
        }

        static Icon MakeIcon(Color c)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var bg = new SolidBrush(Color.FromArgb(40, 40, 40)))
                    using (var path = RoundRect(1, 1, 30, 30, 6)) g.FillPath(bg, path);
                    using (var b = new SolidBrush(c)) g.FillEllipse(b, 6, 6, 20, 20);
                    using (var p = new Pen(Color.Black, 1.5f)) g.DrawEllipse(p, 6, 6, 20, 20);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        static GraphicsPath RoundRect(int x, int y, int w, int h, int r)
        {
            var p = new GraphicsPath();
            p.AddArc(x, y, 2 * r, 2 * r, 180, 90);
            p.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90);
            p.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90);
            p.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    sealed class SetupForm : Form
    {
        readonly CheckBox autostart;
        readonly TextBox output;
        readonly Button install, uninstall;

        public SetupForm()
        {
            Text = "Straygun " + Program.Version + " Setup";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(480, 330);
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            var title = new Label { Text = "Straygun " + Program.Version, Font = new Font("Segoe UI", 14f, FontStyle.Bold), AutoSize = true, Location = new Point(16, 12) };
            var info = new Label
            {
                Text = "Lights the master caution lamp on your A10C UFC from DCS World.\n" +
                       "Installs for your Windows account only; no admin rights needed.\n" +
                       (Setup.IsInstalled ? "Straygun is installed: Install updates or repairs it and keeps your settings." : "Click Install to set it up."),
                AutoSize = true, Location = new Point(18, 48)
            };
            autostart = new CheckBox { Text = "Start Straygun with Windows", AutoSize = true, Location = new Point(20, 106), Checked = !Setup.IsInstalled || Setup.AutostartEnabled };
            output = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Location = new Point(16, 136), Size = new Size(448, 140), BackColor = SystemColors.Window };
            install = new Button { Text = Setup.IsInstalled ? "Update / repair" : "Install", Location = new Point(16, 288), Size = new Size(120, 30) };
            uninstall = new Button { Text = "Uninstall", Location = new Point(144, 288), Size = new Size(100, 30), Enabled = Setup.IsInstalled };
            // the window runs through Application.Run, not ShowDialog, so DialogResult alone would not close it
            var close = new Button { Text = "Close", Location = new Point(384, 288), Size = new Size(80, 30) };
            close.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { title, info, autostart, output, install, uninstall, close });
            AcceptButton = install; CancelButton = close;

            install.Click += delegate { Run(delegate (Action<string> say) { Setup.Install(autostart.Checked, true, say); }); };
            uninstall.Click += delegate
            {
                if (MessageBox.Show(this, "Remove Straygun and its line in DCS's Export.lua?", "Straygun", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Run(delegate (Action<string> say) { Setup.Uninstall(say); });
            };
        }

        void Run(Action<Action<string>> job)
        {
            install.Enabled = uninstall.Enabled = false;
            output.Clear();
            Cursor = Cursors.WaitCursor;
            try { job(delegate (string s) { output.AppendText(s + Environment.NewLine); output.Update(); }); }
            catch (Exception e) { output.AppendText("ERROR: " + e.Message + Environment.NewLine); }
            Cursor = Cursors.Default;
            install.Text = Setup.IsInstalled ? "Update / repair" : "Install";
            install.Enabled = true;
            uninstall.Enabled = Setup.IsInstalled;
        }
    }
}
