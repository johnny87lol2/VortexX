using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using VortexX.Models;

namespace VortexX.Services
{
    public class StatusComp
    {
        public string Name = "";
        public string Status = "";
    }

    public class StatusResult
    {
        public string Indicator = "unknown";
        public string Source = "official";
        public string Time = DateTime.Now.ToString("HH:mm:ss");
        public List<StatusComp> Components = new List<StatusComp>();
    }

    public static class RobloxService
    {
        static readonly HttpClient Http = CreateHttp();

        static HttpClient CreateHttp()
        {
            var h = new HttpClient();
            h.Timeout = TimeSpan.FromSeconds(20);
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 VortexX");
            return h;
        }

        static string LocalAppData
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
        }

        public static async Task<string> GetLatestVersionAsync()
        {
            string[] urls =
            {
                "https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer",
                "https://clientsettings.roblox.com/v2/client-version/WindowsPlayer",
                "https://clientsettingscdn.roblox.com/v1/client-version/WindowsPlayer"
            };
            foreach (string url in urls)
            {
                try
                {
                    string json = await Http.GetStringAsync(url);
                    var v = JsonConvert.DeserializeObject<RobloxVersion>(json);
                    if (v != null && !string.IsNullOrEmpty(v.ClientVersionUpload)) return v.ClientVersionUpload;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("RobloxService", "version check failed (" + url + "): " + ex.Message);
                }
            }
            return null;
        }

        public static string GetInstalledVersion(string dir)
        {
            try
            {
                string p = Path.Combine(dir, "version.txt");
                if (File.Exists(p)) return File.ReadAllText(p).Trim();
            }
            catch { }
            return null;
        }

        public static async Task<string> GetUpdateVersionAsync(string dir)
        {
            if (!IsInstalled(dir)) return null;
            string latest = await GetLatestVersionAsync();
            if (latest == null) return null;
            string cur = GetInstalledVersion(dir);
            return cur == latest ? null : latest;
        }

        public static bool IsInstalled(string dir)
        {
            try { return File.Exists(Path.Combine(dir, "RobloxPlayerBeta.exe")); }
            catch { return false; }
        }

        static readonly string[] SetupBases =
        {
            "https://setup.rbxcdn.com",
            "https://setup-aws.rbxcdn.com",
            "https://setup-ak.rbxcdn.com"
        };

        static readonly Dictionary<string, string> PackageDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "RobloxApp.zip", "" },
            { "Libraries.zip", "" },
            { "redist.zip", "" },
            { "WebView2.zip", "" },
            { "shaders.zip", @"shaders\" },
            { "ssl.zip", @"ssl\" },
            { "content-avatar.zip", @"content\avatar\" },
            { "content-configs.zip", @"content\configs\" },
            { "content-fonts.zip", @"content\fonts\" },
            { "content-sky.zip", @"content\sky\" },
            { "content-sounds.zip", @"content\sounds\" },
            { "content-textures2.zip", @"content\textures\" },
            { "content-models.zip", @"content\models\" },
            { "content-textures3.zip", @"PlatformContent\pc\textures\" },
            { "content-terrain.zip", @"PlatformContent\pc\terrain\" },
            { "content-platform-fonts.zip", @"PlatformContent\pc\fonts\" },
            { "content-platform-dictionaries.zip", @"PlatformContent\pc\shared_compression_dictionaries\" },
            { "extracontent-luapackages.zip", @"ExtraContent\LuaPackages\" },
            { "extracontent-translations.zip", @"ExtraContent\translations\" },
            { "extracontent-models.zip", @"ExtraContent\models\" },
            { "extracontent-textures.zip", @"ExtraContent\textures\" },
            { "extracontent-places.zip", @"ExtraContent\places\" }
        };

        class PkgInfo
        {
            public string Name;
            public string Signature;
            public long PackedSize;
        }

        static async Task<string> GetFromSetupAsync(string baseUrl, string resource, string version)
        {
            return await Http.GetStringAsync(baseUrl + "/channel/common/" + version + "-" + resource);
        }

        static List<PkgInfo> ParseManifest(string data)
        {
            var list = new List<PkgInfo>();
            string[] lines = data.Replace("\r", "").Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != "v0") throw new Exception("Unexpected package manifest");
            for (int i = 1; i + 3 < lines.Length; i += 4)
            {
                string name = lines[i].Trim();
                string sig = lines[i + 1].Trim();
                long packed;
                if (name.Length == 0 || sig.Length == 0 || !long.TryParse(lines[i + 2].Trim(), out packed)) break;
                if (name == "RobloxPlayerLauncher.exe") break;
                list.Add(new PkgInfo { Name = name, Signature = sig, PackedSize = packed });
            }
            return list;
        }

        static void ExtractZipSafe(string zipPath, string targetDir)
        {
            string root = Path.GetFullPath(targetDir);
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString())) root += Path.DirectorySeparatorChar;
            using (var zip = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (name.Length == 0 || name.EndsWith("/")) continue;
                    var parts = new List<string>();
                    foreach (string seg in name.Split('/'))
                    {
                        if (seg.Length == 0 || seg == "." || seg == ".." || seg.Contains(":")) continue;
                        parts.Add(seg);
                    }
                    if (parts.Count == 0) continue;
                    string dest = Path.GetFullPath(Path.Combine(root, string.Join(Path.DirectorySeparatorChar.ToString(), parts)));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using (var src = entry.Open())
                    using (var dst = File.Create(dest))
                        src.CopyTo(dst);
                }
            }
        }

        static string Md5Hex(string path)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] h = md5.ComputeHash(fs);
                return BitConverter.ToString(h).Replace("-", "").ToLowerInvariant();
            }
        }

        public static async Task InstallAsync(string dir, Action<int, string> progress, Action<string> log)
        {
            string ver = await GetLatestVersionAsync();
            if (ver == null) throw new Exception(Lang.T("install.latest_fail"));
            log(string.Format(Lang.T("inst.version"), ver));

            progress(0, Lang.T("inst.manifest"));
            string baseUrl = null;
            string manifestText = null;
            Exception lastEx = null;
            foreach (string b in SetupBases)
            {
                try
                {
                    manifestText = await GetFromSetupAsync(b, "rbxPkgManifest.txt", ver);
                    baseUrl = b;
                    break;
                }
                catch (Exception ex) { lastEx = ex; }
            }
            if (baseUrl == null) throw lastEx ?? new Exception("Could not reach Roblox servers");

            List<PkgInfo> pkgs = ParseManifest(manifestText);
            if (!pkgs.Exists(x => x.Name == "RobloxApp.zip")) throw new Exception(Lang.T("inst.nofiles"));

            string cache = Path.Combine(Path.GetTempPath(), "VortexX_packages");
            string stage = Path.Combine(Path.GetTempPath(), "VortexX_stage");
            Directory.CreateDirectory(cache);
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            Directory.CreateDirectory(stage);
            Directory.CreateDirectory(dir);

            long totalPacked = 0;
            foreach (PkgInfo p in pkgs) totalPacked += p.PackedSize;
            if (totalPacked <= 0) totalPacked = 1;
            long doneBytes = 0;

            foreach (PkgInfo p in pkgs)
            {
                if (p.Name == "WebView2RuntimeInstaller.zip") { doneBytes += p.PackedSize; continue; }

                string file = Path.Combine(cache, p.Signature);
                bool have = File.Exists(file) && Md5Hex(file).Equals(p.Signature, StringComparison.OrdinalIgnoreCase);
                if (!have)
                {
                    string url = baseUrl + "/channel/common/" + ver + "-" + p.Name;
                    using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        resp.EnsureSuccessStatusCode();
                        using (var src = await resp.Content.ReadAsStreamAsync())
                        using (var dst = File.Create(file))
                        {
                            var buf = new byte[81920];
                            int n;
                            long got = 0;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n);
                                got += n;
                                progress((int)((doneBytes + got) * 60 / totalPacked), Lang.T("inst.download"));
                            }
                        }
                    }
                    if (!Md5Hex(file).Equals(p.Signature, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(file); } catch { }
                        throw new Exception("Checksum mismatch: " + p.Name);
                    }
                }
                doneBytes += p.PackedSize;
                progress((int)(doneBytes * 60 / totalPacked), Lang.T("inst.download"));
                log(p.Name);

                string sub;
                if (!PackageDirs.TryGetValue(p.Name, out sub))
                {
                    log("Skipped unknown package: " + p.Name);
                    continue;
                }
                string target = Path.Combine(stage, sub);
                Directory.CreateDirectory(target);
                string zipPath = file;
                await Task.Run(() => ExtractZipSafe(zipPath, target));
                progress(60 + (int)(doneBytes * 25 / totalPacked), Lang.T("inst.extract"));
            }

            File.WriteAllText(Path.Combine(stage, "AppSettings.xml"),
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<Settings>\r\n\t<ContentFolder>content</ContentFolder>\r\n\t<BaseUrl>http://www.roblox.com</BaseUrl>\r\n</Settings>\r\n");

            if (!File.Exists(Path.Combine(stage, "RobloxPlayerBeta.exe")))
                throw new Exception(Lang.T("inst.nofiles"));

            progress(85, Lang.T("inst.copy"));
            ModService.ResetState();
            await Task.Run(() => CopyDir(stage, dir, p => progress(85 + p * 15 / 100, Lang.T("inst.copy"))));

            long stageSize = new FileInfo(Path.Combine(stage, "RobloxPlayerBeta.exe")).Length;
            long dirSize = new FileInfo(Path.Combine(dir, "RobloxPlayerBeta.exe")).Length;
            if (stageSize != dirSize) throw new Exception("RobloxPlayerBeta.exe was not replaced (is Roblox still running?)");

            File.WriteAllText(Path.Combine(dir, "version.txt"), ver);
            RegisterProtocols(dir);
            try { Directory.Delete(stage, true); } catch { }

            string done = string.Format(Lang.T("inst.done"), ver);
            progress(100, done);
            log(done);
        }

        static void CopyDir(string src, string dst, Action<int> pct)
        {
            string[] files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                string rel = Path.GetRelativePath(src, files[i]);
                string target = Path.Combine(dst, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(files[i], target, true);
                pct((i + 1) * 100 / files.Length);
            }
        }

        static void ProtocolTarget(string dir, out string handler, out string command)
        {
            string self = Environment.ProcessPath ?? "";
            bool web = App.Settings.Prop.WebJoin
                && self.Length > 0
                && !Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
            handler = web ? self : Path.Combine(dir, "RobloxPlayerBeta.exe");
            command = web ? "\"" + handler + "\" -player \"%1\"" : "\"" + handler + "\" \"%1\"";
        }

        static string ReadCommand(RegistryKey root, string path)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(path))
                {
                    if (k == null) return "(none)";
                    string v = k.GetValue("") as string;
                    return string.IsNullOrEmpty(v) ? "(empty)" : v;
                }
            }
            catch (Exception ex) { return "(error: " + ex.Message + ")"; }
        }

        public static string FixAndDescribeProtocols(string dir)
        {
            var sb = new System.Text.StringBuilder();
            string handler, command;
            ProtocolTarget(dir, out handler, out command);
            sb.AppendLine("Expected: " + command);
            foreach (string proto in new string[] { "roblox-player", "roblox" })
            {
                string sub = @"Software\Classes\" + proto + @"\shell\open\command";
                string before = ReadCommand(Registry.CurrentUser, sub);
                sb.AppendLine(proto + " (user) before: " + before);
                try
                {
                    using (RegistryKey uc = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\" + proto + @"\UserChoice"))
                    {
                        if (uc != null)
                        {
                            sb.AppendLine(proto + " UserChoice: " + uc.GetValue("ProgId"));
                            uc.Close();
                            try
                            {
                                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\" + proto + @"\UserChoice", false);
                                sb.AppendLine(proto + " UserChoice removed");
                            }
                            catch (Exception ex) { sb.AppendLine(proto + " UserChoice could not be removed: " + ex.Message); }
                        }
                    }
                }
                catch { }
                sb.AppendLine(proto + " (machine): " + ReadCommand(Registry.LocalMachine, sub));
            }
            RegisterProtocols(dir);
            foreach (string proto in new string[] { "roblox-player", "roblox" })
            {
                string sub = proto + @"\shell\open\command";
                sb.AppendLine(proto + " (effective now): " + ReadCommand(Registry.ClassesRoot, sub));
            }
            return sb.ToString();
        }

        public static void EnsureProtocols(string dir)
        {
            try
            {
                string handler, command;
                ProtocolTarget(dir, out handler, out command);
                bool ok = true;
                foreach (string proto in new string[] { "roblox-player", "roblox" })
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + proto + @"\shell\open\command"))
                    {
                        string cur = k == null ? null : k.GetValue("") as string;
                        if (!string.Equals(cur, command, StringComparison.OrdinalIgnoreCase)) ok = false;
                    }
                }
                if (!ok)
                {
                    App.Logger.WriteLine("Protocol", "handler was changed, restoring");
                    RegisterProtocols(dir);
                }
            }
            catch { }
        }

        public static void RegisterProtocols(string dir)
        {
            try
            {
                string handler, command;
                ProtocolTarget(dir, out handler, out command);
                foreach (string proto in new string[] { "roblox-player", "roblox" })
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + proto))
                    {
                        if (k == null) continue;
                        k.SetValue("", "URL: " + proto + " Protocol");
                        k.SetValue("URL Protocol", "");
                        using (RegistryKey ic = k.CreateSubKey("DefaultIcon"))
                        {
                            if (ic != null) ic.SetValue("", handler);
                        }
                        using (RegistryKey cmd = k.CreateSubKey(@"shell\open\command"))
                        {
                            if (cmd != null) cmd.SetValue("", command);
                        }
                    }
                }
            }
            catch { }
        }

        static void RunHidden(string file, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(file, args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(8000);
                }
            }
            catch { }
        }

        public static bool Launch(string dir, bool flush, bool power, Action<string> log, string uri = null)
        {
            if (flush)
            {
                RunHidden("ipconfig", "/flushdns");
                log(Lang.T("log.dns"));
            }
            if (power)
            {
                RunHidden("powercfg", "/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
                log(Lang.T("log.power"));
            }
            string exe = Path.Combine(dir, "RobloxPlayerBeta.exe");
            if (App.Settings.Prop.FpsCap > 0 && !IsRunning())
                ModService.ApplyFpsCap(App.Settings.Prop.FpsCap, log);
            if (File.Exists(exe))
            {
                try
                {
                    if (App.Settings.Prop.ApplyMods)
                    {
                        int n = ModService.Apply(dir, log);
                        if (n > 0) log(string.Format(Lang.T("log.mods"), n));
                    }
                }
                catch (Exception ex) { log("Mods: " + ex.Message); }
                var psi = new ProcessStartInfo(exe, string.IsNullOrEmpty(uri) ? "--app" : "\"" + uri + "\"");
                psi.WorkingDirectory = dir;
                psi.UseShellExecute = false;
                Process.Start(psi);
                log(Lang.T("log.started"));
                return true;
            }
            if (!string.IsNullOrEmpty(uri)) return false;
            Process.Start(new ProcessStartInfo("roblox://") { UseShellExecute = true });
            log(Lang.T("log.fallback"));
            return false;
        }

        public static bool IsRunning()
        {
            try
            {
                Process[] ps = Process.GetProcessesByName("RobloxPlayerBeta");
                bool r = ps.Length > 0;
                foreach (Process p in ps) p.Dispose();
                return r;
            }
            catch { return false; }
        }

        public static DateTime? GetRobloxStartTime()
        {
            try
            {
                DateTime? earliest = null;
                foreach (Process p in Process.GetProcessesByName("RobloxPlayerBeta"))
                {
                    try
                    {
                        DateTime t = p.StartTime;
                        if (earliest == null || t < earliest.Value) earliest = t;
                    }
                    catch { }
                    p.Dispose();
                }
                return earliest;
            }
            catch { return null; }
        }

        static readonly Regex JoinRx = new Regex(@"Joining game '([0-9a-fA-F\-]{36})' place ([0-9]+) at ([0-9\.]+)");
        static readonly Regex UdmuxRx = new Regex(@"UDMUX Address = ([0-9\.]+), Port = [0-9]+ \| RCC Server Address = ([0-9\.]+), Port = [0-9]+");
        static readonly Regex JoinedRx = new Regex(@"serverId:\s*([0-9\.]+)\|[0-9]+");

        static string ReadShared(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs))
                {
                    return sr.ReadToEnd();
                }
            }
            catch { return null; }
        }

        public static RobloxServerInfo GetCurrentServer()
        {
            try
            {
                string logs = Path.Combine(LocalAppData, "Roblox", "logs");
                if (!Directory.Exists(logs)) return null;
                var files = new DirectoryInfo(logs).GetFiles("*.log")
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(5)
                    .ToList();
                foreach (FileInfo f in files)
                {
                    string text = ReadShared(f.FullName);
                    if (text == null) continue;
                    MatchCollection ms = JoinRx.Matches(text);
                    if (ms.Count == 0) continue;
                    Match m = ms[ms.Count - 1];
                    var info = new RobloxServerInfo();
                    info.JobId = m.Groups[1].Value;
                    info.PlaceId = m.Groups[2].Value;
                    info.ServerIp = m.Groups[3].Value;
                    string after = text.Substring(m.Index);
                    Match u = UdmuxRx.Match(after);
                    if (u.Success) info.ServerIp = u.Groups[1].Value;
                    else
                    {
                        Match j = JoinedRx.Match(after);
                        if (j.Success) info.ServerIp = j.Groups[1].Value;
                    }
                    return info;
                }
            }
            catch { }
            return null;
        }

        public static async Task<string> GetGameNameAsync(string placeId)
        {
            try
            {
                string u = await Http.GetStringAsync("https://apis.roblox.com/universes/v1/places/" + placeId + "/universe");
                JObject uo = JObject.Parse(u);
                string uid = uo["universeId"] == null ? null : uo["universeId"].ToString();
                if (string.IsNullOrEmpty(uid)) return null;
                string g = await Http.GetStringAsync("https://games.roblox.com/v1/games?universeIds=" + uid);
                JObject go = JObject.Parse(g);
                JArray arr = go["data"] as JArray;
                if (arr != null && arr.Count > 0 && arr[0]["name"] != null) return arr[0]["name"].ToString();
            }
            catch { }
            return null;
        }

        public static async Task<GeoInfo> GetGeoAsync(string ip)
        {
            try
            {
                string json = await Http.GetStringAsync("http://ip-api.com/json/" + Uri.EscapeDataString(ip) +
                    "?fields=status,message,country,countryCode,regionName,city,lat,lon,timezone,isp,as,query");
                var g = JsonConvert.DeserializeObject<GeoInfo>(json);
                if (g != null && g.Status == "success") return g;
            }
            catch { }
            return null;
        }

        public static async Task<StatusResult> GetStatusAsync()
        {
            var res = new StatusResult();

            try
            {
                string json = await Http.GetStringAsync("https://status.roblox.com/api/v2/summary.json");
                JObject o = JObject.Parse(json);
                JToken st = o["status"];
                string ind = (st != null && st["indicator"] != null) ? st["indicator"].ToString() : null;
                if (!string.IsNullOrEmpty(ind))
                {
                    res.Indicator = ind;
                    JArray comps = o["components"] as JArray;
                    if (comps != null)
                    {
                        foreach (JToken c in comps)
                        {
                            if (c["group"] != null && c["group"].Type == JTokenType.Boolean && (bool)c["group"]) continue;
                            var sc = new StatusComp();
                            sc.Name = c["name"] != null ? c["name"].ToString() : "";
                            sc.Status = c["status"] != null ? c["status"].ToString() : "";
                            res.Components.Add(sc);
                        }
                    }
                    return await FillComponents(res);
                }
            }
            catch { }

            try
            {
                string html = await Http.GetStringAsync("https://status.roblox.com/");
                string low = html.ToLowerInvariant();
                if (low.Contains("all systems operational") || low.Contains("fully operational"))
                {
                    res.Indicator = "none";
                    return await FillComponents(res);
                }
            }
            catch { }

            return await ProbeAsync();
        }

        static async Task<StatusResult> FillComponents(StatusResult res)
        {
            if (res.Components.Count == 0)
            {
                StatusResult probe = await ProbeAsync();
                res.Components = probe.Components;
            }
            return res;
        }

        static async Task<StatusResult> ProbeAsync()
        {
            var res = new StatusResult();
            res.Source = "probe";
            var targets = new List<KeyValuePair<string, string>>();
            targets.Add(new KeyValuePair<string, string>("Website", "https://www.roblox.com/"));
            targets.Add(new KeyValuePair<string, string>("Auth", "https://auth.roblox.com/"));
            targets.Add(new KeyValuePair<string, string>("Users API", "https://users.roblox.com/v1/users/1"));
            targets.Add(new KeyValuePair<string, string>("Games API", "https://games.roblox.com/v1/games?universeIds=1"));
            targets.Add(new KeyValuePair<string, string>("Client Settings", "https://clientsettingscdn.roblox.com/v1/client-version/WindowsPlayer"));
            targets.Add(new KeyValuePair<string, string>("CDN", "https://setup.rbxcdn.com/version"));

            var tasks = new List<Task<bool>>();
            foreach (var t in targets) tasks.Add(ProbeOne(t.Value));
            bool[] ok = await Task.WhenAll(tasks);

            int good = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                var sc = new StatusComp();
                sc.Name = targets[i].Key;
                sc.Status = ok[i] ? "operational" : "major_outage";
                if (ok[i]) good++;
                res.Components.Add(sc);
            }
            if (good == targets.Count) res.Indicator = "none";
            else if (good == 0) res.Indicator = "error";
            else res.Indicator = "minor";
            return res;
        }

        static async Task<bool> ProbeOne(string url)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
                    return (int)resp.StatusCode < 500;
                }
            }
            catch { return false; }
        }

        public static async Task<long> PingAsync(string host)
        {
            try
            {
                using (var p = new Ping())
                {
                    PingReply r = await p.SendPingAsync(host, 3000);
                    if (r.Status == IPStatus.Success) return r.RoundtripTime;
                }
            }
            catch { }

            System.Net.IPAddress ip;
            if (System.Net.IPAddress.TryParse(host, out ip)) return -1;

            try
            {
                var sw = Stopwatch.StartNew();
                using (var req = new HttpRequestMessage(HttpMethod.Head, "https://" + host + "/"))
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                {
                }
                sw.Stop();
                return sw.ElapsedMilliseconds;
            }
            catch { }
            return -1;
        }
    }
}
