// Self-update from the GitHub releases of FellerBuncher/Straygun.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace Straygun
{
    static class Updater
    {
        const string Repo = "FellerBuncher/Straygun";
        const string AssetName = "Straygun-Setup.exe";
        static readonly string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";

        public sealed class Release { public string Tag, Url, Digest; public long Size; public Version Version; }

        public static Version Current
        {
            get
            {
                string v = Environment.GetEnvironmentVariable("STRAYGUN_TEST_VERSION");   // testing only
                return ParseVersion(string.IsNullOrEmpty(v) ? Program.Version : v);
            }
        }

        public static Version ParseVersion(string tag)
        {
            string t = tag.Trim().TrimStart('v', 'V');
            int dash = t.IndexOfAny(new[] { '-', '+', ' ' });
            if (dash >= 0) t = t.Substring(0, dash);
            if (t.IndexOf('.') < 0) t += ".0";
            return new Version(t);
        }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;   // TLS 1.2
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "Straygun-Updater/" + Program.Version;
            return wc;
        }

        /// <summary>The latest release on GitHub (with its installer), or null if it has none.</summary>
        public static Release Latest()
        {
            string json;
            using (var wc = Client())
            {
                wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                json = wc.DownloadString(Api);
            }
            var d = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            var r = new Release { Tag = (string)d["tag_name"] };
            r.Version = ParseVersion(r.Tag);
            foreach (object o in (object[])d["assets"])
            {
                var a = (Dictionary<string, object>)o;
                if (!string.Equals((string)a["name"], AssetName, StringComparison.OrdinalIgnoreCase)) continue;
                r.Url = (string)a["browser_download_url"];
                r.Size = Convert.ToInt64(a["size"]);
                object dig;
                if (a.TryGetValue("digest", out dig)) r.Digest = dig as string;
                return r;
            }
            return null;
        }

        /// <summary>Downloads and checks the installer; returns its path.</summary>
        public static string Download(Release r)
        {
            if (!r.Url.StartsWith("https://github.com/" + Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("unexpected download address " + r.Url);
            string dir = Path.Combine(Path.GetTempPath(), "Straygun-update");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "Straygun-Setup-" + r.Version + ".exe");
            string part = file + ".part";
            using (var wc = Client()) wc.DownloadFile(r.Url, part);

            long size = new FileInfo(part).Length;
            if (size != r.Size) { File.Delete(part); throw new InvalidOperationException("download incomplete (" + size + " of " + r.Size + " bytes)"); }
            if (!string.IsNullOrEmpty(r.Digest) && r.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                string want = r.Digest.Substring(7), got;
                using (var sha = SHA256.Create()) using (var f = File.OpenRead(part))
                    got = BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
                if (!got.Equals(want, StringComparison.OrdinalIgnoreCase)) { File.Delete(part); throw new InvalidOperationException("download checksum does not match"); }
            }
            if (File.Exists(file)) File.Delete(file);
            File.Move(part, file);
            return file;
        }

        static void StartInstaller(string file)
        {
            bool inherit = Environment.GetEnvironmentVariable("STRAYGUN_TEST_INHERIT") == "1";   // testing: old 4.0 behaviour
            Process.Start(new ProcessStartInfo(file, "/UPDATE") { UseShellExecute = !inherit, WorkingDirectory = Path.GetTempPath() });
        }

        static string MarkerPath { get { return Path.Combine(Program.AppDir, "update-attempt.txt"); } }

        /// <summary>True if this version was already tried in the last 12 h (stops a failing update from looping).</summary>
        static bool RecentlyTried(Release r)
        {
            try
            {
                var f = new FileInfo(MarkerPath);
                return f.Exists && File.ReadAllText(f.FullName).Trim() == r.Tag && DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromHours(12);
            }
            catch { return false; }
        }

        /// <summary>
        /// Checks GitHub; if a newer release exists, downloads it and starts its silent update.
        /// Returns a message for the user (null = nothing to say) and sets restart when the app must exit now.
        /// </summary>
        public static string Run(bool manual, out bool restart)
        {
            restart = false;
            try
            {
                string testFile = Environment.GetEnvironmentVariable("STRAYGUN_TEST_UPDATE_FILE");   // testing: skip GitHub
                if (!string.IsNullOrEmpty(testFile))
                {
                    Environment.SetEnvironmentVariable("STRAYGUN_TEST_UPDATE_FILE", null);   // the restarted app must not loop
                    Log.Info("test update from {0}", testFile);
                    StartInstaller(testFile);
                    restart = true;
                    return "Updating Straygun (test)...";
                }
                var r = Latest();
                if (r == null) return manual ? "No installer found in the latest release." : null;
                if (r.Version <= Current)
                {
                    Log.Info("update check: {0} is the latest release", r.Tag);
                    return manual ? "Straygun " + Program.Version + " is up to date." : null;
                }
                if (!manual && RecentlyTried(r)) { Log.Info("update check: {0} was already tried recently, skipping", r.Tag); return null; }
                Log.Info("update check: {0} available, downloading", r.Tag);
                string file = Download(r);
                try { File.WriteAllText(MarkerPath, r.Tag); } catch { }
                Log.Info("starting update to {0}", r.Tag);
                StartInstaller(file);
                restart = true;
                return "Updating Straygun to " + r.Tag.TrimStart('v') + "...";
            }
            catch (Exception e)
            {
                Log.Info("update check failed: {0}", e.Message);
                return manual ? "Update check failed: " + e.Message : null;
            }
        }
    }
}
