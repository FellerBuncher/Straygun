// Settings, log, lamp and the DCS (UDP) -> UFC (HID) bridge.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Xml;

namespace Straygun
{
    sealed class Settings
    {
        public int Vid = 0x10C4, Pid = 0x8BE0;
        public byte[] LightOn = { 1, 0, 0, 0, 0 }, LightOff = { 0, 0, 0, 0, 0 };
        public string Host = "127.0.0.1";
        public int Port = 8124;
        public string GameOn = "404=1.0", GameOff = "404=0.0", GameFlash = "404=0.5";
        public int BlinkMs = 167;          // half-period of the UFC flash: the A-10C cockpit rate (~3 Hz)
        public bool CheckUpdates = true;
        public const int MinBlinkMs = 100;

        public static Settings Load(string path)
        {
            var s = new Settings();
            if (!File.Exists(path)) return s;
            XmlElement root;
            try { var doc = new XmlDocument(); doc.Load(path); root = doc.DocumentElement; }
            catch (Exception e) { Log.Info("cannot read {0}: {1} (using defaults)", path, e.Message); return s; }
            // "LigthOn"/"LigthOff" is the original Raygun spelling; both are accepted.
            Read(root, "Controller/VendorID", v => s.Vid = Convert.ToInt32(v, 16));
            Read(root, "Controller/ProductID", v => s.Pid = Convert.ToInt32(v, 16));
            Read(root, "Controller/LigthOn", v => s.LightOn = Bytes(v));
            Read(root, "Controller/LightOn", v => s.LightOn = Bytes(v));
            Read(root, "Controller/LigthOff", v => s.LightOff = Bytes(v));
            Read(root, "Controller/LightOff", v => s.LightOff = Bytes(v));
            Read(root, "Controller/BlinkSpeedInMilliseconds", v => s.BlinkMs = int.Parse(v));
            Read(root, "Game/BlinkSpeedInMilliseconds", v => s.BlinkMs = int.Parse(v));
            Read(root, "Game/Host", v => s.Host = v);
            Read(root, "Game/Port", v => s.Port = int.Parse(v));
            Read(root, "Game/LightOn", v => s.GameOn = v);
            Read(root, "Game/LightOff", v => s.GameOff = v);
            Read(root, "Game/LightFlash", v => s.GameFlash = v);
            Read(root, "Update/CheckAtStartup", v => s.CheckUpdates = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)));
            s.BlinkMs = Math.Max(MinBlinkMs, s.BlinkMs);
            return s;
        }

        static void Read(XmlElement root, string xpath, Action<string> set)
        {
            var n = root.SelectSingleNode(xpath);
            if (n == null || string.IsNullOrEmpty(n.InnerText.Trim())) return;
            try { set(n.InnerText.Trim()); }
            catch (Exception e) { Log.Info("bad value for {0}: {1} ({2})", xpath, n.InnerText, e.Message); }
        }

        static byte[] Bytes(string v)
        {
            var parts = v.Split(',');
            var list = new System.Collections.Generic.List<byte>();
            foreach (var p in parts) if (p.Trim().Length > 0) list.Add(Convert.ToByte(p.Trim(), 16));
            return list.ToArray();
        }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static string Path;
        public static bool ToConsole;
        public static readonly bool Debug = Environment.GetEnvironmentVariable("STRAYGUN_DEBUG") == "1";   // also log every flash step
        const long MaxBytes = 512 * 1024;

        public static void Info(string fmt, params object[] args)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss,fff") + " " + (args.Length > 0 ? string.Format(fmt, args) : fmt);
            lock (gate)
            {
                if (ToConsole) Console.WriteLine(line);
                if (Path == null) return;
                try
                {
                    var fi = new FileInfo(Path);
                    if (fi.Exists && fi.Length > MaxBytes) { File.Copy(Path, Path + ".1", true); File.Delete(Path); }
                    File.AppendAllText(Path, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }
    }

    /// <summary>The UFC lamp. Reconnects by itself; not thread-safe (the Bridge serialises calls).</summary>
    sealed class Light
    {
        const byte ReportId = 4;
        const int RetryMs = 5000;   // opening scans all HID devices, so look for a missing UFC only every 5 s
        readonly Settings cfg;
        HidDevice dev;
        long nextTry;
        public int State = -1;      // last state written: 1 on, 0 off, -1 unknown

        public Light(Settings cfg) { this.cfg = cfg; }
        public bool Connected { get { return dev != null; } }

        public bool Open(bool force)
        {
            if (dev != null) return true;
            long now = Clock.Ms;
            if (!force && now < nextTry) return false;
            try { dev = HidDevice.Open(cfg.Vid, cfg.Pid); } catch (Exception e) { Log.Info("controller open failed: {0}", e.Message); }
            if (dev == null) { nextTry = now + RetryMs; return false; }
            Log.Info("controller connected: {0}", dev.Name);
            State = -1;
            return true;
        }

        public void Set(bool on, bool force, bool log)
        {
            int want = on ? 1 : 0;
            if (!force && want == State) return;
            if (!Open(false)) return;
            try
            {
                dev.Write(ReportId, on ? cfg.LightOn : cfg.LightOff);
                State = want;
                if (log) Log.Info("light {0}", on ? "ON" : "OFF");
            }
            catch (Exception e) { Log.Info("controller write failed ({0}); will reconnect", e.Message); Close(); }
        }

        public void Close()
        {
            if (dev != null) { dev.Dispose(); dev = null; Log.Info("controller disconnected"); }
            State = -1;
        }
    }

    static class Clock
    {
        static readonly Stopwatch sw = Stopwatch.StartNew();
        public static long Ms { get { return sw.ElapsedMilliseconds; } }
    }

    /// <summary>
    /// UDP from DCS-straygun.lua -> UFC lamp. Event driven: no polling while nothing happens.
    /// Mode: 0 force off, 1 force on, 2 auto (follow DCS). Game state: 0 off, 1 on, 2 flashing.
    /// </summary>
    sealed class Bridge
    {
        const int MinWriteMs = 250;   // the UFC is also DCS's game controller: keep USB writes rare
        public const int ModeOff = 0, ModeOn = 1, ModeAuto = 2;

        readonly object gate = new object();
        readonly Settings cfg;
        public readonly Light Light;
        readonly Socket sock;
        readonly Timer flashTimer, pendingTimer, reconnectTimer;
        volatile bool stopping;
        volatile int mode = ModeAuto, game;
        bool flashing, phase;
        long lastWrite = -MinWriteMs, lastPacket = long.MinValue / 2;

        public Bridge(Settings cfg)
        {
            this.cfg = cfg;
            Light = new Light(cfg);
            sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            sock.ExclusiveAddressUse = true;
            sock.Bind(new IPEndPoint(IPAddress.Parse(cfg.Host), cfg.Port));   // throws if another instance runs
            flashTimer = new Timer(FlashTick);
            pendingTimer = new Timer(delegate { Apply(false); });
            reconnectTimer = new Timer(delegate { if (!stopping) Apply(true); });
        }

        public int Mode { get { return mode; } }
        public bool GameActive { get { return Clock.Ms - Interlocked.Read(ref lastPacket) < 5000; } }
        public bool Flashing { get { return flashing; } }

        public void SetMode(int m) { mode = m; Log.Info("mode: {0}", m == ModeOn ? "on" : m == ModeOff ? "off" : "auto"); Apply(true); }

        int Wanted() { return mode == ModeOn ? 1 : mode == ModeOff ? 0 : game; }

        void Apply(bool force)
        {
            lock (gate)
            {
                if (stopping) return;
                int want = Wanted();
                if (want == 2)
                {
                    if (!flashing) { flashing = true; phase = false; Log.Info("caution flashing"); flashTimer.Change(0, cfg.BlinkMs); }
                    return;
                }
                if (flashing) { flashing = false; flashTimer.Change(Timeout.Infinite, Timeout.Infinite); Log.Info("flashing stopped"); }
                long now = Clock.Ms;
                if (!force && want == Light.State) return;
                if (!force && now - lastWrite < MinWriteMs)
                {
                    pendingTimer.Change(MinWriteMs - (now - lastWrite), Timeout.Infinite);   // the latest state is written then
                    return;
                }
                lastWrite = now;
                Light.Set(want == 1, force, true);
                UpdateReconnect();
            }
        }

        void FlashTick(object _)
        {
            lock (gate)
            {
                if (!flashing || stopping) return;
                phase = !phase;
                lastWrite = Clock.Ms;
                Light.Set(phase, false, Log.Debug);
                UpdateReconnect();
            }
        }

        // while the UFC is missing, look for it every 5 s; otherwise no timer runs
        bool reconnecting;
        void UpdateReconnect()
        {
            bool need = !Light.Connected && !flashing;
            if (need == reconnecting) return;
            reconnecting = need;
            reconnectTimer.Change(need ? 5000 : Timeout.Infinite, need ? 5000 : Timeout.Infinite);
        }

        public void Start()
        {
            Log.Info("Straygun {0} listening on udp://{1}:{2} (flash {3} ms)", Program.Version, cfg.Host, cfg.Port, cfg.BlinkMs);
            lock (gate) { Light.Open(true); }
            Apply(true);
            var t = new Thread(Receive);
            t.IsBackground = true;
            t.Name = "udp";
            t.Start();
        }

        void Receive()
        {
            var buf = new byte[2048];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (!stopping)
            {
                int n;
                try { n = sock.ReceiveFrom(buf, ref from); }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (stopping) break; continue; }   // e.g. ICMP port unreachable echoes
                Interlocked.Exchange(ref lastPacket, Clock.Ms);
                int s = Parse(Encoding.ASCII.GetString(buf, 0, n));
                if (s >= 0) { game = s; Apply(false); }
            }
        }

        /// <summary>Packet "&lt;simid&gt;:*:404=1.0[:...]": 1 on, 0 off, 2 flashing, -1 nothing about the lamp.</summary>
        int Parse(string text)
        {
            bool off = false, flash = false;
            foreach (var raw in text.Split(':'))
            {
                var t = raw.Trim();
                if (t == cfg.GameOn) return 1;
                if (t == cfg.GameOff) off = true;
                else if (t == cfg.GameFlash) flash = true;
            }
            return off ? 0 : flash ? 2 : -1;
        }

        public void Blink()
        {
            var t = new Thread(delegate ()
            {
                for (int i = 0; i < 6 && !stopping; i++)
                {
                    lock (gate) { Light.Set(i % 2 == 0, true, true); }
                    Thread.Sleep(400);
                }
                Apply(true);
            });
            t.IsBackground = true;
            t.Start();
        }

        public void Stop()
        {
            stopping = true;
            try { sock.Close(); } catch { }
            lock (gate)
            {
                flashing = false;
                flashTimer.Dispose(); pendingTimer.Dispose(); reconnectTimer.Dispose();
                Light.Set(false, true, true);
                Light.Close();
            }
        }
    }
}
