// Install / update / uninstall. Same behaviour as the old Setup.ps1, built into Straygun.exe itself.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Straygun
{
    static class Setup
    {
        const string AppName = "Straygun", LuaName = "DCS-straygun.lua";
        const string ExportLine = "local dcsSg=require('lfs');dofile(dcsSg.writedir()..[[Scripts\\DCS-straygun.lua]])";
        const string ExportNote = "-- Straygun (A-10C UFC master caution light)";
        const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppName;
        const string OldName = "Raygun-Open";   // previous name of this tool

        public static string InstallDir
        {
            get
            {
                string t = Environment.GetEnvironmentVariable("STRAYGUN_TEST_INSTALLDIR");   // testing only
                if (!string.IsNullOrEmpty(t)) return t;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\" + AppName);
            }
        }
        static bool Testing { get { return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STRAYGUN_TEST_INSTALLDIR")); } }
        public static string InstalledExe { get { return Path.Combine(InstallDir, "Straygun.exe"); } }
        static string StartupLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), AppName + ".lnk"); } }
        static string MenuLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); } }
        static readonly string Stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");

        public static bool IsInstalled { get { return File.Exists(InstalledExe); } }
        public static bool AutostartEnabled { get { return !Testing && File.Exists(StartupLnk); } }

        public static string Resource(string name)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }

        static IEnumerable<string> DcsSavedGames()
        {
            string sg = Environment.GetEnvironmentVariable("STRAYGUN_TEST_SAVEDGAMES");   // testing only
            if (string.IsNullOrEmpty(sg))
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                        sg = Environment.ExpandEnvironmentVariables((string)k.GetValue("{4C5C32FF-BB9D-43b0-B5B4-2D72E54EAAA4}", ""));
                }
                catch { sg = null; }
                if (string.IsNullOrEmpty(sg) || !Directory.Exists(sg))
                    sg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");
            }
            var dirs = new List<string>();
            if (Directory.Exists(sg))
                foreach (var d in Directory.GetDirectories(sg))
                    if (Regex.IsMatch(Path.GetFileName(d), @"^DCS(\..+)?$", RegexOptions.IgnoreCase)) dirs.Add(d);
            if (dirs.Count == 0) dirs.Add(Path.Combine(sg, "DCS"));   // DCS never run yet: create the default one
            return dirs;
        }

        /// <summary>Stops running copies of Straygun and the old Raygun (both hold UDP port 8124).</summary>
        public static bool WaitForOldApp;   // set for /UPDATE: the old app is exiting by itself

        static void StopApps(Action<string> say)
        {
            if (Testing) return;
            int self = Process.GetCurrentProcess().Id;
            var procs = new List<Process>();
            foreach (var name in new[] { "Straygun", "Raygun" })
                foreach (var p in Process.GetProcessesByName(name)) if (p.Id != self) procs.Add(p);
            if (procs.Count == 0) return;
            say("Stopping the running Straygun...");
            foreach (var p in procs)
            {
                try { if (!p.WaitForExit(WaitForOldApp ? 5000 : 0)) p.Kill(); p.WaitForExit(3000); } catch { }
            }
        }

        // ---------- Export.lua ----------
        static List<string> ReadLines(string path, out string eol)
        {
            eol = "\r\n";
            if (!File.Exists(path)) return new List<string>();
            string raw = File.ReadAllText(path);
            if (!raw.Contains("\r\n") && raw.Contains("\n")) eol = "\n";   // keep the file's own line-ending style
            return new List<string>(File.ReadAllLines(path));
        }
        static void WriteLines(string path, List<string> lines, string eol)
        {
            File.WriteAllText(path, string.Join(eol, lines) + eol, new UTF8Encoding(false));
        }
        static bool Active(string line, string pattern) { return Regex.IsMatch(line, pattern) && !Regex.IsMatch(line, @"^\s*--"); }
        static readonly Regex OldLabel = new Regex(@"^-- Raygun(-Open)?( \(|\s*$)");

        static void InstallDcsHook(string dcsDir, Action<string> say)
        {
            string scripts = Path.Combine(dcsDir, "Scripts");
            Directory.CreateDirectory(scripts);
            File.WriteAllText(Path.Combine(scripts, LuaName), Resource(LuaName), new UTF8Encoding(false));
            say("  " + LuaName + " -> " + scripts);

            string export = Path.Combine(scripts, "Export.lua"), eol;
            var lines = ReadLines(export, out eol);
            bool hasNew = lines.Exists(l => Active(l, @"DCS-straygun\.lua"));
            bool hasOld = lines.Exists(l => Active(l, @"DCS-raygun\.lua"));
            if (hasNew && !hasOld) say("  Export.lua already loads " + LuaName);
            else
            {
                if (File.Exists(export)) File.Copy(export, export + "." + Stamp + ".bak", true);
                var n = new List<string>();
                bool placed = hasNew;
                foreach (var l in lines)
                {
                    if (Active(l, @"DCS-raygun\.lua"))
                    {
                        if (!placed)
                        {
                            if (n.Count > 0 && OldLabel.IsMatch(n[n.Count - 1])) n[n.Count - 1] = ExportNote; else n.Add(ExportNote);
                            n.Add(ExportLine);
                            placed = true;
                        }
                        else if (n.Count > 0 && OldLabel.IsMatch(n[n.Count - 1])) n.RemoveAt(n.Count - 1);
                        continue;
                    }
                    n.Add(l);
                }
                if (!placed)
                {
                    // some tools (e.g. DCSNavLink) want their closing block to stay last: insert before it
                    int idx = n.FindIndex(l => l.Contains("DCSNavLink.lua (end)"));
                    var block = new[] { ExportNote, ExportLine };
                    if (idx >= 0) n.InsertRange(idx, block); else n.AddRange(block);
                }
                WriteLines(export, n, eol);
                say("  " + (hasOld ? "replaced the old Raygun line in" : "added the Straygun line to") + " Export.lua (backup: Export.lua." + Stamp + ".bak)");
            }

            // old export script: drop Raygun-Open's, keep Bamseco's original as a backup
            string oldLua = Path.Combine(scripts, "DCS-raygun.lua");
            if (File.Exists(oldLua))
            {
                if (File.ReadAllText(oldLua).Contains("Raygun-Open")) { File.Delete(oldLua); say("  removed old Raygun-Open DCS-raygun.lua"); }
                else { File.Move(oldLua, oldLua + "." + Stamp + ".bak"); say("  old Bamseco DCS-raygun.lua kept as DCS-raygun.lua." + Stamp + ".bak"); }
            }
            // retire the old Raygun 2.5 exe if it lives in Scripts (it would grab the same UDP port)
            string oldExe = Path.Combine(scripts, "Raygun.exe"), disabled = Path.Combine(scripts, "Raygun-2.5.exe.disabled");
            if (File.Exists(oldExe))
            {
                try { if (File.Exists(disabled)) File.Delete(disabled); File.Move(oldExe, disabled); say("  old Raygun 2.5 exe renamed to Raygun-2.5.exe.disabled"); } catch { }
            }
        }

        static void UninstallDcsHook(string dcsDir, Action<string> say)
        {
            string scripts = Path.Combine(dcsDir, "Scripts"), export = Path.Combine(scripts, "Export.lua"), eol;
            var lines = ReadLines(export, out eol);
            if (lines.Exists(l => l.Contains("DCS-straygun.lua")))
            {
                File.Copy(export, export + "." + Stamp + ".bak", true);
                lines.RemoveAll(l => l.Contains("DCS-straygun.lua") || Regex.IsMatch(l, @"^-- Straygun( \(|\s*$)"));
                WriteLines(export, lines, eol);
                say("  removed the Straygun line from " + export);
            }
            string lua = Path.Combine(scripts, LuaName);
            if (File.Exists(lua)) { File.Delete(lua); say("  removed " + lua); }
        }

        // ---------- shortcuts and registry ----------
        static void Shortcut(string path, string target)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
            Type lt = lnk.GetType();
            lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
            lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(target) });
            lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, lnk, new object[] { target + ",0" });
            lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Straygun: DCS master caution light for the A-10C UFC" });
            lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
        }

        static void Delete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
        static void DeleteDir(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }

        /// <summary>Returns true if the old Raygun-Open install had autostart on.</summary>
        static bool RemoveOldRaygunOpen(Action<string> say)
        {
            string startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), OldName + ".lnk");
            string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), OldName + ".lnk");
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\" + OldName);
            bool had = File.Exists(startup);
            if (Testing || !(had || File.Exists(menu) || Directory.Exists(dir))) return false;
            say("Removing the previous install (" + OldName + ")");
            Delete(startup); Delete(menu); DeleteDir(dir);
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + OldName, false); } catch { }
            return had;
        }

        static void CopySelf(string dest)
        {
            string self = Assembly.GetExecutingAssembly().Location;
            if (string.Equals(Path.GetFullPath(self), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) return;
            for (int i = 0; ; i++)
            {
                try { File.Copy(self, dest, true); return; }
                catch (IOException) { if (i >= 20) throw; Thread.Sleep(250); }   // the old exe may still be exiting
            }
        }

        // ---------- install / uninstall ----------
        /// <param name="autostart">true on, false off, null keep the current setting</param>
        public static void Install(bool? autostart, bool start, Action<string> say)
        {
            say("Installing Straygun " + Program.Version);
            bool hadAutostart = AutostartEnabled;
            StopApps(say);
            string dir = InstallDir, settings = Path.Combine(dir, "settings.xml");
            Directory.CreateDirectory(dir);
            string oldSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\" + OldName + @"\settings.xml");
            if (!Testing && !File.Exists(settings) && File.Exists(oldSettings)) { File.Copy(oldSettings, settings); say("  settings.xml carried over from " + OldName); }
            if (RemoveOldRaygunOpen(say)) hadAutostart = true;

            string exe = InstalledExe;
            CopySelf(exe);
            if (File.Exists(settings)) say("  keeping your settings.xml");
            else File.WriteAllText(settings, Resource("settings.xml"), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, LuaName), Resource(LuaName), new UTF8Encoding(false));   // reference copy
            // leftovers of the Python-based 3.x versions
            DeleteDir(Path.Combine(dir, "files")); Delete(Path.Combine(dir, "Setup.ps1")); Delete(Path.Combine(dir, "Uninstall.bat"));
            say("  program -> " + dir);

            foreach (var d in DcsSavedGames()) { say(d); InstallDcsHook(d, say); }

            if (!Testing)
            {
                Shortcut(MenuLnk, exe);
                bool auto = autostart ?? hadAutostart;
                if (auto) { Shortcut(StartupLnk, exe); say("  autostart on"); }
                else { Delete(StartupLnk); say("  autostart off"); }

                using (var k = Registry.CurrentUser.CreateSubKey(UninstKey))
                {
                    k.SetValue("DisplayName", AppName);
                    k.SetValue("DisplayVersion", Program.Version);
                    k.SetValue("Publisher", "Straygun (community)");
                    k.SetValue("DisplayIcon", exe);
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("UninstallString", "\"" + exe + "\" /UNINSTALL");
                    k.SetValue("QuietUninstallString", "\"" + exe + "\" /UNINSTALL");
                    k.SetValue("URLInfoAbout", "https://github.com/FellerBuncher/Straygun");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(exe).Length / 1024), RegistryValueKind.DWord);
                }
            }
            // UseShellExecute: the app must not inherit this process's handles (an inherited copy of the
            // old app's UDP socket would keep port 8124 busy)
            if (start) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true });
            say("Done. Straygun is running in the system tray.");
        }

        public static void Uninstall(Action<string> say)
        {
            say("Uninstalling Straygun");
            StopApps(say);
            foreach (var d in DcsSavedGames()) { say(d); UninstallDcsHook(d, say); }
            if (!Testing)
            {
                Delete(StartupLnk); Delete(MenuLnk);
                try { Registry.CurrentUser.DeleteSubKeyTree(UninstKey, false); } catch { }
            }
            string dir = InstallDir;
            if (Directory.Exists(dir))
            {
                // this exe may be running from inside the folder: remove it a moment after we exit
                var psi = new ProcessStartInfo("cmd.exe", "/c timeout /t 3 /nobreak >nul & rmdir /s /q \"" + dir + "\"");
                psi.WindowStyle = ProcessWindowStyle.Hidden; psi.CreateNoWindow = true; psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetTempPath();
                Process.Start(psi);
            }
            say("Done. Straygun removed.");
        }
    }
}
