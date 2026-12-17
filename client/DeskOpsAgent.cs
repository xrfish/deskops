// DeskOps (云枢桌面运维)
// Copyright (c) 2026 xrfish. All rights reserved.
// Licensed under the MIT License. The copyright notice and this permission notice must be retained.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace DeskOpsAgent
{
    /// <summary>商业化白标品牌信息：默认中性「云枢桌面运维」，启动时可由预配置引导或服务端 /api/brand 覆盖。</summary>
    public static class Brand
    {
        public static string Name = "云枢桌面运维";
        public static string ShortName = "云枢";
        public static string Company = "";
        public static string Dept = "运维中心";
        public static string PrimaryColor = "#1D4ED8";
        public static string LogoUrl = "";
        public static string Footer = "企业级 AI 桌面运维平台";
        public static string CopyHelpTemplate = "请通过{brand_name} MCP 查看节点 ID：{node_id} 的远程协助申请并接入协助。";
        public static bool AdminAutostart = true;
        public static bool AgentAutostart = true;
        public static string Version = "0.8.4";

        public static void ApplyBrandDict(Dictionary<string, object> b)
        {
            if (b == null) return;
            Name = Helpers.DictStr(b, "name", Name);
            ShortName = Helpers.DictStr(b, "short_name", ShortName);
            Company = Helpers.DictStr(b, "company_name", Company);
            Dept = Helpers.DictStr(b, "support_dept", Dept);
            PrimaryColor = Helpers.DictStr(b, "primary_color", PrimaryColor);
            LogoUrl = Helpers.DictStr(b, "logo_url", LogoUrl);
            Footer = Helpers.DictStr(b, "footer", Footer);
            CopyHelpTemplate = Helpers.DictStr(b, "copy_help_text", CopyHelpTemplate);
            object v;
            if (b.TryGetValue("admin_autostart", out v) && v != null) AdminAutostart = Convert.ToBoolean(v);
            if (b.TryGetValue("agent_autostart", out v) && v != null) AgentAutostart = Convert.ToBoolean(v);
        }

        /// <summary>从服务端品牌配置加载 Logo 作为托盘图标；失败时返回 null，不影响原有图标。</summary>
        public static Icon FetchLogoIcon()
        {
            try
            {
                if (string.IsNullOrEmpty(LogoUrl)) return null;
                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "DeskOpsAgent/" + Version);
                    byte[] data = wc.DownloadData(LogoUrl);
                    if (data == null || data.Length < 32) return null;
                    using (MemoryStream ms = new MemoryStream(data))
                    using (Bitmap bmp = new Bitmap(ms))
                    using (Icon tmp = Icon.FromHandle(bmp.GetHicon()))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
            }
            catch { return null; }
        }

        public static string T(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Replace("云枢桌面运维", Name).Replace("运维中心", Dept).Replace("云枢", ShortName);
        }

        public static string HelpTitle { get { return "申请" + Dept + " AI 协助"; } }

        /// <summary>按服务端配置同步开机自启：首次运行自动把程序安装到 %LOCALAPPDATA%\DeskOpsAgent 并写当前用户启动项。</summary>
        public static void SyncAutostart()
        {
            try
            {
                if (string.Equals(Environment.GetEnvironmentVariable("DESKOPS_NO_AUTOSTART"), "1", StringComparison.Ordinal)) return;
                string target = Application.ExecutablePath;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAgent");
                string inst = Path.Combine(dir, "DeskOpsAgent.exe");
                try
                {
                    if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(inst), StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(dir);
                        bool needCopy = true;
                        if (File.Exists(inst))
                        {
                            try
                            {
                                FileInfo a = new FileInfo(target); FileInfo b = new FileInfo(inst);
                                if (a.Length == b.Length && File.GetLastWriteTimeUtc(target) <= File.GetLastWriteTimeUtc(inst)) needCopy = false;
                            }
                            catch { }
                        }
                        if (needCopy)
                        {
                            try { File.Copy(target, inst, true); } catch { }
                        }
                        if (File.Exists(inst) && new FileInfo(inst).Length > 10000) target = inst;
                    }
                }
                catch { }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    try { k.DeleteValue("LegacyOpsAgent", false); } catch { }
                    if (AgentAutostart)
                    {
                        k.SetValue("DeskOpsAgent", "\"" + target + "\"");
                    }
                    else
                    {
                        try { k.DeleteValue("DeskOpsAgent", false); } catch { }
                    }
                }
            }
            catch { }
        }

        public static void Fetch(string serverUrlOrBase)
        {
            try
            {
                string b = AppBootstrap.NormalizeBase(serverUrlOrBase);
                if (string.IsNullOrEmpty(b)) return;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(b + "/api/brand");
                req.Method = "GET";
                req.Timeout = 4000;
                req.ReadWriteTimeout = 4000;
                req.UserAgent = "DeskOpsAgent/" + Version;
                using (WebResponse resp = req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(json);
                    if (d != null && d.ContainsKey("ok") && Convert.ToBoolean(d["ok"]))
                    {
                        ApplyBrandDict(d);
                        SyncAutostart();
                    }
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 读取 exe 尾部追加的预配置引导（由服务端「一键生成客户端」写入）：
    /// UTF-8 JSON + uint32 长度 + 8 字节魔数 DSKBOOT1。
    /// </summary>
    public static class AppBootstrap
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("DSKBOOT1");
        public static Dictionary<string, object> Data;
        public static string ServerBase = "";
        public static string ServerUrl = "";
        public static bool Loaded = false;

        public static string NormalizeBase(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            string s = url.Trim();
            if (s.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)) s = "http://" + s.Substring(5);
            else if (s.StartsWith("wss://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s.Substring(6);
            int i = s.IndexOf("/agent/ws", StringComparison.OrdinalIgnoreCase);
            if (i > 0) s = s.Substring(0, i);
            return s.TrimEnd('/');
        }

        public static string ToWsUrl(string serverUrlOrBase)
        {
            string b = NormalizeBase(serverUrlOrBase);
            if (string.IsNullOrEmpty(b)) return "";
            string ws = b.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? "wss://" + b.Substring(8) : "ws://" + b.Substring(7);
            return ws + "/agent/ws";
        }

        public static void Load()
        {
            try
            {
                string path = Application.ExecutablePath;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    if (len < 64) return;
                    fs.Seek(-16, SeekOrigin.End);
                    byte[] tail = new byte[16];
                    int read = 0;
                    while (read < 16) { int n = fs.Read(tail, read, 16 - read); if (n <= 0) break; read += n; }
                    if (read < 16) return;
                    for (int i = 0; i < 8; i++) if (tail[8 + i] != Magic[i]) return;
                    int blobLen = BitConverter.ToInt32(tail, 4);
                    if (blobLen <= 0 || blobLen > 512000 || len < 12L + blobLen) return;
                    fs.Seek(-(12L + blobLen), SeekOrigin.End);
                    byte[] blob = new byte[blobLen];
                    int got = 0;
                    while (got < blobLen) { int n = fs.Read(blob, got, blobLen - got); if (n <= 0) break; got += n; }
                    if (got < blobLen) return;
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(blob));
                    if (d == null) return;
                    Data = d;
                    ServerBase = Helpers.DictStr(d, "server_base", "");
                    ServerUrl = Helpers.DictStr(d, "server_url", "");
                    if (string.IsNullOrEmpty(ServerUrl) && !string.IsNullOrEmpty(ServerBase)) ServerUrl = ToWsUrl(ServerBase);
                    Dictionary<string, object> brand = null;
                    object bobj;
                    if (d.TryGetValue("brand", out bobj) && bobj != null) brand = bobj as Dictionary<string, object>;
                    if (brand != null) Brand.ApplyBrandDict(brand);
                    Loaded = true;
                }
            }
            catch { }
        }
    }

    /// <summary>员工端自动更新：从控制面检查版本、校验 SHA-256，由独立脚本在进程退出后替换并重启。</summary>
    public static class AgentUpdater
    {
        private static readonly object gate = new object();
        private static DateTime lastAutoCheckUtc = DateTime.MinValue;
        private static int busyFlag = 0;

        public static void CheckInBackground(AgentConfig cfg, TrayApp tray, bool manual)
        {
            try
            {
                if (cfg == null || string.IsNullOrEmpty(cfg.ServerUrl)) return;
                if (string.Equals(Environment.GetEnvironmentVariable("DESKOPS_NO_UPDATE"), "1", StringComparison.Ordinal)) return;
                if (!manual)
                {
                    lock (gate)
                    {
                        if (DateTime.UtcNow - lastAutoCheckUtc < TimeSpan.FromHours(6)) return;
                        lastAutoCheckUtc = DateTime.UtcNow;
                    }
                }
                if (Interlocked.CompareExchange(ref busyFlag, 1, 0) != 0)
                {
                    if (manual && tray != null) tray.Balloon("检查更新", "正在检查或下载更新，请稍候...", ToolTipIcon.Info);
                    return;
                }
                ThreadPool.QueueUserWorkItem(delegate { RunCheck(cfg, tray, manual); });
            }
            catch
            {
                if (manual && tray != null) tray.Balloon("检查更新失败", "暂时无法检查更新，请稍后重试。", ToolTipIcon.Warning);
            }
        }

        private static void RunCheck(AgentConfig cfg, TrayApp tray, bool manual)
        {
            string tempPath = "";
            try
            {
                string baseUrl = AppBootstrap.NormalizeBase(cfg.ServerUrl);
                if (string.IsNullOrEmpty(baseUrl)) return;
                if (tray != null && !string.IsNullOrEmpty(tray.CurrentSessionId))
                {
                    if (manual) tray.Balloon("暂不更新", "当前正在远程协助中，请结束协助后再检查更新。", ToolTipIcon.Warning);
                    lock (gate) { lastAutoCheckUtc = DateTime.MinValue; }
                    return;
                }
                string infoUrl = baseUrl + "/api/agent/update-info?current=" + Uri.EscapeDataString(Brand.Version);
                Dictionary<string, object> info = FetchJson(infoUrl);
                if (info == null || !ToBool(info, "ok")) throw new Exception("服务端未返回有效的更新信息");
                string version = Helpers.DictStr(info, "version", "");
                if (!IsNewerVersion(version, Brand.Version))
                {
                    if (manual && tray != null) tray.Balloon("检查更新", "当前已是最新版本 v" + Brand.Version + "。", ToolTipIcon.Info);
                    return;
                }
                string url = Helpers.DictStr(info, "url", "/download/agent/latest");
                Uri targetUri;
                if (!Uri.TryCreate(new Uri(baseUrl + "/"), url, out targetUri)) throw new Exception("更新地址无效");
                string sha = Helpers.DictStr(info, "sha256", "").ToLowerInvariant();
                long size = 0;
                try { size = Convert.ToInt64(info.ContainsKey("size") ? info["size"] : 0); } catch { }
                if (size <= 0 || size > 30 * 1024 * 1024) throw new Exception("更新包大小异常");
                if (sha.Length != 64) throw new Exception("服务端未提供有效的 SHA-256 校验值");

                string dir = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAgent"), "updates");
                Directory.CreateDirectory(dir);
                string staged = Path.Combine(dir, "DeskOpsAgent_" + SafeVersion(version) + ".exe");
                tempPath = staged + ".download";
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }

                DownloadFile(targetUri.ToString(), tempPath, size, sha);
                string actualSha = Sha256File(tempPath);
                if (!string.Equals(actualSha, sha, StringComparison.OrdinalIgnoreCase)) throw new Exception("更新包 SHA-256 校验失败");
                if (!HasMzHeader(tempPath)) throw new Exception("更新包格式无效");
                if (File.Exists(staged)) File.Delete(staged);
                File.Move(tempPath, staged);
                tempPath = "";

                if (tray != null) tray.Balloon(Brand.Name + (manual ? "更新" : "自动更新"), "检测到新版本 v" + version + "，正在更新并重启客户端...", ToolTipIcon.Info);
                Thread.Sleep(700);
                ApplyUpdate(tray, staged, version);
            }
            catch (Exception ex)
            {
                if (manual && tray != null) tray.Balloon("检查更新失败", ex.Message, ToolTipIcon.Warning);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath))
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
                Interlocked.Exchange(ref busyFlag, 0);
            }
        }

        private static Dictionary<string, object> FetchJson(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.UserAgent = "DeskOpsAgent/" + Brand.Version;
            using (WebResponse resp = req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 2 * 1024 * 1024;
                return js.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
            }
        }

        private static void DownloadFile(string url, string path, long expectedSize, string expectedSha)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 120000;
            req.UserAgent = "DeskOpsAgent/" + Brand.Version;
            using (WebResponse resp = req.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buf = new byte[65536];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) fs.Write(buf, 0, n);
            }
            FileInfo fi = new FileInfo(path);
            if (fi.Length != expectedSize) throw new Exception("更新包大小校验失败");
            string actual = Sha256File(path);
            if (!string.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase)) throw new Exception("更新包 SHA-256 校验失败");
        }

        private static void ApplyUpdate(TrayApp tray, string staged, string version)
        {
            if (tray != null && !string.IsNullOrEmpty(tray.CurrentSessionId))
            {
                if (tray != null) tray.Balloon("暂不更新", "当前正在远程协助中，请结束协助后再更新。", ToolTipIcon.Warning);
                return;
            }
            string target = Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAgent"), "DeskOpsAgent.exe");
            int pid = Process.GetCurrentProcess().Id;
            string script = Path.Combine(Path.GetTempPath(), "deskops_agent_update_" + pid + ".ps1");
            string qTarget = target.Replace("'", "''");
            string qStaged = staged.Replace("'", "''");
            string content = "$ErrorActionPreference = 'SilentlyContinue'\r\n"
                + "$pidToWait = " + pid + "\r\n"
                + "$target = '" + qTarget + "'\r\n"
                + "$staged = '" + qStaged + "'\r\n"
                + "for ($i = 0; $i -lt 180; $i++) {\r\n"
                + "  if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }\r\n"
                + "  Start-Sleep -Milliseconds 500\r\n"
                + "}\r\n"
                + "if (-not (Test-Path -LiteralPath $staged)) { exit 1 }\r\n"
                + "$dir = Split-Path -Parent $target\r\n"
                + "if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }\r\n"
                + "$bak = $target + '.bak'\r\n"
                + "Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue\r\n"
                + "if (Test-Path -LiteralPath $target) { Move-Item -LiteralPath $target -Destination $bak -Force -ErrorAction SilentlyContinue }\r\n"
                + "Copy-Item -LiteralPath $staged -Destination $target -Force\r\n"
                + "if (-not (Test-Path -LiteralPath $target)) {\r\n"
                + "  Copy-Item -LiteralPath $bak -Destination $target -Force -ErrorAction SilentlyContinue\r\n"
                + "  exit 1\r\n"
                + "}\r\n"
                + "Start-Process -FilePath $target -WindowStyle Normal\r\n"
                + "Start-Sleep -Milliseconds 2000\r\n"
                + "Remove-Item -LiteralPath $staged -Force -ErrorAction SilentlyContinue\r\n"
                + "Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue\r\n";
            File.WriteAllText(script, content, Encoding.UTF8);
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = "powershell.exe";
            psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Path.GetTempPath();
            Process.Start(psi);
            if (tray != null) tray.ExitForUpdate();
        }

        private static bool ToBool(Dictionary<string, object> d, string key)
        {
            try { return d != null && d.ContainsKey(key) && d[key] != null && Convert.ToBoolean(d[key]); }
            catch { return false; }
        }

        private static bool IsNewerVersion(string remote, string local)
        {
            try
            {
                string[] a = (remote ?? "").Trim().TrimStart('v', 'V').Split('.');
                string[] b = (local ?? "").Trim().TrimStart('v', 'V').Split('.');
                if (a.Length == 0 || string.IsNullOrEmpty(a[0])) return false;
                int n = Math.Max(a.Length, b.Length);
                for (int i = 0; i < n; i++)
                {
                    int x = 0, y = 0;
                    if (i < a.Length) int.TryParse(a[i], out x);
                    if (i < b.Length) int.TryParse(b[i], out y);
                    if (x > y) return true;
                    if (x < y) return false;
                }
            }
            catch { }
            return false;
        }

        private static string SafeVersion(string v)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in (v ?? "")) if (char.IsDigit(c) || c == '.' || c == '-' || c == '_') sb.Append(c);
            return sb.Length > 0 ? sb.ToString() : "latest";
        }

        private static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder();
                foreach (byte x in hash) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        private static bool HasMzHeader(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int b1 = fs.ReadByte(); int b2 = fs.ReadByte();
                    return b1 == 0x4D && b2 == 0x5A;
                }
            }
            catch { return false; }
        }
    }

    public class AgentConfig
    {
        public string ServerUrl = "ws://127.0.0.1:8095/agent/ws";
        public string NodeId = "";
        public string Token = "";
        public string NodeName = "";

        private static string DirPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAgent"); }
        }

        private static string LegacyFilePath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LegacyOpsAgent"), "config.dat"); }
        }

        private static string FilePath
        {
            get { return Path.Combine(DirPath, "config.dat"); }
        }

        public static AgentConfig Load()
        {
            try
            {
                string file = FilePath;
                bool legacy = false;
                if (!File.Exists(file))
                {
                    if (File.Exists(LegacyFilePath)) { file = LegacyFilePath; legacy = true; }
                    else return null;
                }
                string b64 = File.ReadAllText(file, Encoding.UTF8).Trim();
                byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.CurrentUser);
                string json = Encoding.UTF8.GetString(raw);
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(json);
                AgentConfig cfg = new AgentConfig();
                cfg.ServerUrl = GetStr(d, "server_url", cfg.ServerUrl);
                cfg.NodeId = GetStr(d, "node_id", "");
                cfg.Token = GetStr(d, "token", "");
                cfg.NodeName = GetStr(d, "node_name", "");
                if (string.IsNullOrEmpty(cfg.NodeId) || string.IsNullOrEmpty(cfg.Token)) return null;
                if (legacy)
                {
                    try { Directory.CreateDirectory(DirPath); File.Copy(file, FilePath, true); } catch { }
                }
                return cfg;
            }
            catch
            {
                return null;
            }
        }

        public static void Save(AgentConfig cfg)
        {
            Directory.CreateDirectory(DirPath);
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["server_url"] = cfg.ServerUrl;
            d["node_id"] = cfg.NodeId;
            d["token"] = cfg.Token;
            d["node_name"] = cfg.NodeName;
            JavaScriptSerializer js = new JavaScriptSerializer();
            byte[] raw = Encoding.UTF8.GetBytes(js.Serialize(d));
            byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            File.WriteAllText(FilePath, Convert.ToBase64String(enc), Encoding.UTF8);
        }

        private static string GetStr(Dictionary<string, object> d, string k, string def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return def;
        }
    }

    /// <summary>首次接入等待管理员审核期间的注册凭证持久化，重启/重新打开后继续等待，不重复提交申请。</summary>
    public class PendingEnrollment
    {
        public string ServerBase = "";
        public string RegId = "";
        public string Secret = "";
        public string NodeId = "";

        private static string FilePath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAgent"), "pending.dat"); }
        }

        public static PendingEnrollment Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return null;
                string b64 = File.ReadAllText(FilePath, Encoding.UTF8).Trim();
                byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.CurrentUser);
                Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(raw));
                PendingEnrollment p = new PendingEnrollment();
                p.ServerBase = GetStr(d, "server_base", "");
                p.RegId = GetStr(d, "reg_id", "");
                p.Secret = GetStr(d, "secret", "");
                p.NodeId = GetStr(d, "node_id", "");
                if (string.IsNullOrEmpty(p.ServerBase) || string.IsNullOrEmpty(p.RegId) || string.IsNullOrEmpty(p.Secret)) return null;
                return p;
            }
            catch { return null; }
        }

        public static void Save(PendingEnrollment p)
        {
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["server_base"] = p.ServerBase ?? "";
                d["reg_id"] = p.RegId ?? "";
                d["secret"] = p.Secret ?? "";
                d["node_id"] = p.NodeId ?? "";
                byte[] raw = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(d));
                byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                File.WriteAllText(FilePath, Convert.ToBase64String(enc), Encoding.UTF8);
            }
            catch { }
        }

        public static void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
        }

        private static string GetStr(Dictionary<string, object> d, string k, string def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return def;
        }
    }

    public class Helpers
    {
        public static bool IsAdmin()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                WindowsPrincipal p = new WindowsPrincipal(id);
                return p.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        public static string GetLocalIPv4()
        {
            try
            {
                List<string> ips = new List<string>();
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                            ips.Add(ua.Address.ToString());
                    }
                }
                return string.Join(",", ips.ToArray());
            }
            catch { return ""; }
        }

        public static string DictStr(Dictionary<string, object> d, string key, string def)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null) return Convert.ToString(v);
            return def;
        }

        public static Dictionary<string, object> ToDict(object o)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            if (d != null) return d;
            return new Dictionary<string, object>();
        }
    }

    public static class DnsTools
    {
        public static int RunScript(string mode, string serversCsv, out string stdout, out string stderr)
        {
            string script = @"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
try {
  $cfg = Get-NetIPConfiguration | Where-Object { $_.NetAdapter.Status -eq 'Up' -and $_.IPv4DefaultGateway -ne $null } | Select-Object -First 1
  if (-not $cfg) { $cfg = Get-NetIPConfiguration | Where-Object { $_.NetAdapter.Status -eq 'Up' } | Select-Object -First 1 }
  if (-not $cfg) { throw '未找到活动网卡' }
  if ($env:DESKOPS_DNS_MODE -eq 'dhcp') {
    Set-DnsClientServerAddress -InterfaceIndex $cfg.InterfaceIndex -ResetServerAddresses -ErrorAction Stop
    $mode = 'dhcp'
  } else {
    $servers = @($env:DESKOPS_DNS_SERVERS -split ',' | Where-Object { $_ -ne '' })
    if ($servers.Count -eq 0) { throw '未配置公司DNS' }
    Set-DnsClientServerAddress -InterfaceIndex $cfg.InterfaceIndex -ServerAddresses $servers -ErrorAction Stop
    $mode = 'static'
  }
  Clear-DnsClientCache -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 600
  $dnsNow = Get-DnsClientServerAddress -InterfaceIndex $cfg.InterfaceIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue
  $new = ($dnsNow.ServerAddresses -join ',')
  Write-Output ('OK interface=' + $cfg.InterfaceAlias + '; mode=' + $mode + '; dns=' + $new)
} catch {
  Write-Error $_.Exception.Message
  exit 1
}";
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe");
            psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + b64;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            psi.EnvironmentVariables["DESKOPS_DNS_MODE"] = mode;
            psi.EnvironmentVariables["DESKOPS_DNS_SERVERS"] = serversCsv ?? "";
            stdout = "";
            stderr = "";
            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.Start();
                stdout = proc.StandardOutput.ReadToEnd();
                stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(25000))
                {
                    try { proc.Kill(); } catch { }
                    throw new Exception("修改 DNS 超时");
                }
                return proc.ExitCode;
            }
        }
    }

    public static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, int dwData, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        public const int WM_NCLBUTTONDOWN = 0xA1;
        public const int HT_CAPTION = 0x2;
    }

    public static class UiTheme
    {
        public static readonly Color Primary = Color.FromArgb(29, 78, 216);
        public static readonly Color PrimaryDark = Color.FromArgb(15, 46, 90);
        public static readonly Color PrimaryLight = Color.FromArgb(37, 99, 235);
        public static readonly Color Ink = Color.FromArgb(15, 23, 42);
        public static readonly Color Muted = Color.FromArgb(100, 116, 139);
        public static readonly Color Border = Color.FromArgb(203, 213, 225);
        public static readonly Color BgSoft = Color.FromArgb(248, 250, 252);
    }

    public class ModernButton : Button
    {
        public Color NormalColor = UiTheme.Primary;
        public Color HoverColor = UiTheme.PrimaryDark;
        public Color DisabledColor = Color.FromArgb(203, 213, 225);
        public Color TextColor = Color.White;
        public int Radius = 8;
        private bool hovering = false;

        public ModernButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            Height = 42;
            MouseEnter += delegate { hovering = true; Invalidate(); };
            MouseLeave += delegate { hovering = false; Invalidate(); };
            EnabledChanged += delegate { Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color bg = !Enabled ? DisabledColor : (hovering ? HoverColor : NormalColor);
            using (GraphicsPath path = RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), Radius))
            using (SolidBrush br = new SolidBrush(bg))
            {
                e.Graphics.FillPath(br, path);
            }
            Color fg = Enabled ? TextColor : Color.White;
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, 0, Width, Height), fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        public static GraphicsPath RoundedPath(Rectangle rect, int radius)
        {
            int d = Math.Max(1, radius * 2);
            GraphicsPath p = new GraphicsPath();
            p.AddArc(rect.X, rect.Y, d, d, 180, 90);
            p.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            p.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            p.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    public class CardPanel : Panel
    {
        public Color FillColor = Color.White;
        public Color BorderColor = UiTheme.Border;
        public int Radius = 10;
        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = FillColor;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = ModernButton.RoundedPath(new Rectangle(0, 0, Width - 1, Height - 1), Radius))
            using (SolidBrush br = new SolidBrush(FillColor))
            using (Pen pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(br, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    public class GradientHeader : Panel
    {
        public Color Color1 = UiTheme.PrimaryDark;
        public Color Color2 = UiTheme.PrimaryLight;
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using (LinearGradientBrush br = new LinearGradientBrush(ClientRectangle, Color1, Color2, 0f))
                e.Graphics.FillRectangle(br, ClientRectangle);
        }
    }

    public class ConfirmDialog : Form
    {
        public ConfirmDialog(string title, string message, string yesText, string noText, bool yesIsDefault)
        {
            this.Text = title;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.ShowInTaskbar = true;
            this.MinimizeBox = false;
            this.MaximizeBox = false;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.ClientSize = new Size(560, 320);
            this.MinimumSize = new Size(520, 300);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66f));
            root.Padding = new Padding(0);
            root.Margin = new Padding(0);

            Panel header = new Panel();
            header.Dock = DockStyle.Fill;
            header.BackColor = UiTheme.PrimaryDark;
            Label lblHeader = new Label();
            lblHeader.Text = title;
            lblHeader.ForeColor = Color.White;
            lblHeader.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            lblHeader.Dock = DockStyle.Fill;
            lblHeader.Padding = new Padding(20, 0, 12, 0);
            lblHeader.TextAlign = ContentAlignment.MiddleLeft;
            header.Controls.Add(lblHeader);

            Label lbl = new Label();
            lbl.Text = message ?? "";
            lbl.Dock = DockStyle.Fill;
            lbl.Padding = new Padding(22, 14, 22, 10);
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.Font = new Font("Microsoft YaHei UI", 10.2f);
            lbl.AutoEllipsis = false;
            lbl.UseMnemonic = false;

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Fill;
            bottom.FlowDirection = FlowDirection.RightToLeft;
            bottom.WrapContents = false;
            bottom.Padding = new Padding(16, 12, 18, 12);
            bottom.BackColor = UiTheme.BgSoft;

            ModernButton btnYes = new ModernButton();
            btnYes.Text = yesText;
            btnYes.Size = new Size(132, 42);
            btnYes.Margin = new Padding(8, 0, 0, 0);
            btnYes.Click += delegate { this.DialogResult = DialogResult.Yes; this.Close(); };

            ModernButton btnNo = new ModernButton();
            btnNo.Text = noText;
            btnNo.Size = new Size(104, 42);
            btnNo.NormalColor = Color.White;
            btnNo.HoverColor = Color.FromArgb(241, 245, 249);
            btnNo.TextColor = UiTheme.Ink;
            btnNo.Margin = new Padding(0);
            btnNo.Click += delegate { this.DialogResult = DialogResult.No; this.Close(); };

            bottom.Controls.Add(btnYes);
            bottom.Controls.Add(btnNo);

            root.Controls.Add(header, 0, 0);
            root.Controls.Add(lbl, 0, 1);
            root.Controls.Add(bottom, 0, 2);
            this.Controls.Add(root);
            if (yesIsDefault) this.AcceptButton = btnYes; else this.AcceptButton = btnNo;
            this.CancelButton = btnNo;
        }
    }

    public class HelpTypeOption
    {
        public string Name = "";
        public bool RequiresDesc = false;
        public override string ToString() { return Name; }
    }

    public class HelpFormConfig
    {
        public string Title = Brand.T("申请运维中心 AI 协助");
        public string Prompt = "请选择遇到的问题类型，并补充说明（选填）：";
        public string DescLabel = "问题描述：";
        public bool DescEnabled = true;
        public bool DescRequired = false;
        public bool OtherRequireDesc = true;
        public string Tip = Brand.T("提示：提交后运维中心会收到提醒；请保持本代理程序在线，运维中心 AI 会主动接入协助。");
        public bool ConsentRequired = true;
        public string ConsentText = Brand.T("我同意运维中心在本次协助期间临时查看并操作我的电脑桌面，直到我点击断开协助。");
        public List<HelpTypeOption> Types = new List<HelpTypeOption>();

        public static HelpFormConfig Default()
        {
            HelpFormConfig c = new HelpFormConfig();
            c.Types.Add(new HelpTypeOption { Name = "网络打不开 / 网页无法访问", RequiresDesc = false });
            c.Types.Add(new HelpTypeOption { Name = "DNS / 内网域名解析异常", RequiresDesc = false });
            c.Types.Add(new HelpTypeOption { Name = "打印机问题（无法打印 / 乱打印）", RequiresDesc = false });
            c.Types.Add(new HelpTypeOption { Name = "软件安装或卸载", RequiresDesc = false });
            c.Types.Add(new HelpTypeOption { Name = "OA / 业务系统打不开", RequiresDesc = false });
            c.Types.Add(new HelpTypeOption { Name = "电脑卡顿 / 系统异常", RequiresDesc = false });
            c.Types.Add(new HelpTypeOption { Name = "其他问题（请在下方补充）", RequiresDesc = true });
            return c;
        }

        private static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return def;
        }

        private static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                if (v is bool) return (bool)v;
                string s = Convert.ToString(v).Trim().ToLowerInvariant();
                if (s == "1" || s == "true") return true;
                if (s == "0" || s == "false") return false;
            }
            return def;
        }

        /// <summary>从控制面拉取后台配置的问题类型与表单文案；失败时回退内置默认项。</summary>
        public static HelpFormConfig Fetch(string wsUrl)
        {
            HelpFormConfig fallback = Default();
            try
            {
                string baseUrl = AppBootstrap.NormalizeBase(wsUrl);
                if (string.IsNullOrEmpty(baseUrl)) return fallback;
                string url = baseUrl + "/api/agent/help-form";
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 2500;
                req.ReadWriteTimeout = 2500;
                req.UserAgent = "DeskOpsAgent/" + Brand.Version;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string txt = sr.ReadToEnd();
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(txt);
                    if (d == null || !Bool(d, "ok", false)) return fallback;
                    HelpFormConfig c = new HelpFormConfig();
                    c.Title = Str(d, "title", c.Title);
                    c.Prompt = Str(d, "prompt", c.Prompt);
                    c.DescLabel = Str(d, "desc_label", c.DescLabel);
                    c.DescEnabled = Bool(d, "desc_enabled", true);
                    c.DescRequired = Bool(d, "desc_required", false);
                    c.OtherRequireDesc = Bool(d, "other_require_desc", true);
                    c.Tip = Str(d, "tip", c.Tip);
                    c.ConsentRequired = Bool(d, "consent_required", true);
                    c.ConsentText = Str(d, "consent_text", c.ConsentText);
                    object arrObj;
                    if (d.TryGetValue("types", out arrObj) && arrObj is IEnumerable && !(arrObj is string))
                    {
                        foreach (object item in (IEnumerable)arrObj)
                        {
                            Dictionary<string, object> td = item as Dictionary<string, object>;
                            if (td == null) continue;
                            string nm = Str(td, "name", "").Trim();
                            if (nm.Length == 0) continue;
                            c.Types.Add(new HelpTypeOption { Name = nm, RequiresDesc = Bool(td, "requires_desc", false) });
                        }
                    }
                    if (c.Types.Count == 0) c.Types = fallback.Types;
                    object bobj;
                    if (d.TryGetValue("brand", out bobj) && bobj is Dictionary<string, object>)
                    {
                        Brand.ApplyBrandDict((Dictionary<string, object>)bobj);
                        // 若后台配置的问题类型/文案是旧品牌默认值，按当前品牌替换后再展示
                        c.Title = Brand.T(c.Title);
                        c.Tip = Brand.T(c.Tip);
                        c.ConsentText = Brand.T(c.ConsentText);
                    }
                    return c;
                }
            }
            catch
            {
                return fallback;
            }
        }
    }

    public class LegacyHelpRequestForm : Form
    {
        private ComboBox cbType;
        private TextBox tbDesc;
        private HelpFormConfig config;
        public string ProblemType = "";
        public string Description = "";

        public LegacyHelpRequestForm(HelpFormConfig cfg)
        {
            this.config = cfg ?? HelpFormConfig.Default();
            this.Text = this.config.Title;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.ShowInTaskbar = true;
            this.MinimizeBox = false;
            this.MaximizeBox = false;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.ClientSize = new Size(500, this.config.DescEnabled ? 390 : 245);

            Label lblTitle = new Label();
            lblTitle.Text = this.config.Prompt;
            lblTitle.Location = new Point(18, 16);
            lblTitle.Size = new Size(460, 24);

            Label lblType = new Label();
            lblType.Text = "问题类型：";
            lblType.Location = new Point(18, 50);
            lblType.Size = new Size(80, 24);

            cbType = new ComboBox();
            cbType.DropDownStyle = ComboBoxStyle.DropDownList;
            cbType.Location = new Point(100, 47);
            cbType.Size = new Size(376, 28);
            foreach (HelpTypeOption opt in this.config.Types) cbType.Items.Add(opt);
            if (cbType.Items.Count > 0) cbType.SelectedIndex = 0;

            Label lblDesc = new Label();
            lblDesc.Text = this.config.DescLabel;
            lblDesc.Location = new Point(18, 92);
            lblDesc.Size = new Size(80, 24);
            lblDesc.Visible = this.config.DescEnabled;

            tbDesc = new TextBox();
            tbDesc.Multiline = true;
            tbDesc.ScrollBars = ScrollBars.Vertical;
            tbDesc.Location = new Point(100, 90);
            tbDesc.Size = new Size(376, 140);
            tbDesc.MaxLength = 400;
            tbDesc.Font = new Font("Microsoft YaHei UI", 10f);
            tbDesc.Visible = this.config.DescEnabled;

            Label lblTip = new Label();
            lblTip.Text = this.config.Tip;
            lblTip.ForeColor = Color.FromArgb(90, 90, 90);
            lblTip.Location = new Point(18, this.config.DescEnabled ? 242 : 92);
            lblTip.Size = new Size(460, 42);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 58;

            Button btnSubmit = new Button();
            btnSubmit.Text = "提交申请";
            btnSubmit.Size = new Size(110, 36);
            btnSubmit.Location = new Point(500 - 18 - 110 - 10 - 90, 11);
            btnSubmit.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnSubmit.Click += delegate
            {
                HelpTypeOption sel = cbType.SelectedItem as HelpTypeOption;
                string t = sel == null ? "" : sel.Name.Trim();
                string d = this.config.DescEnabled ? (tbDesc.Text ?? "").Trim() : "";
                if (t.Length == 0)
                {
                    MessageBox.Show(this, "请选择问题类型。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (this.config.DescEnabled && this.config.DescRequired && d.Length == 0)
                {
                    MessageBox.Show(this, "请在问题描述里填写遇到的现象。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    tbDesc.Focus();
                    return;
                }
                if (this.config.DescEnabled && this.config.OtherRequireDesc && sel.RequiresDesc && d.Length == 0)
                {
                    MessageBox.Show(this, "选择了「" + t + "」时，请在问题描述里简单写一下现象。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    tbDesc.Focus();
                    return;
                }
                ProblemType = t;
                Description = d;
                this.DialogResult = DialogResult.OK;
                this.Close();
            };

            Button btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Size = new Size(90, 36);
            btnCancel.Location = new Point(500 - 18 - 90, 11);
            btnCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnCancel.Click += delegate { this.DialogResult = DialogResult.Cancel; this.Close(); };

            bottom.Controls.Add(btnSubmit);
            bottom.Controls.Add(btnCancel);
            this.Controls.Add(lblTitle);
            this.Controls.Add(lblType);
            this.Controls.Add(cbType);
            this.Controls.Add(lblDesc);
            this.Controls.Add(tbDesc);
            this.Controls.Add(lblTip);
            this.Controls.Add(bottom);
            this.CancelButton = btnCancel;
            this.Shown += delegate { if (this.config.DescEnabled) tbDesc.Focus(); };
        }
    }

    public class HelpRequestForm : Form
    {
        private ComboBox cbType;
        private TextBox tbDesc;
        private Label lblPlaceholder;
        private CheckBox cbConsent;
        private HelpFormConfig config;
        public string ProblemType = "";
        public string Description = "";
        public bool ConsentGiven = true;

        public HelpRequestForm(HelpFormConfig cfg)
        {
            this.config = cfg ?? HelpFormConfig.Default();
            this.Text = this.config.Title;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.ShowInTaskbar = true;
            this.BackColor = Color.White;
            this.KeyPreview = true;

            int W = 580;
            int x = 30;
            int cw = W - x * 2;

            // 顶部品牌渐变标题栏
            GradientHeader header = new GradientHeader();
            header.Location = new Point(0, 0);
            header.Size = new Size(W, 98);
            header.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    Native.ReleaseCapture();
                    Native.SendMessage(this.Handle, Native.WM_NCLBUTTONDOWN, Native.HT_CAPTION, 0);
                }
            };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
                    e.Graphics.FillEllipse(sb, 26, 24, 50, 50);
                using (Font lf = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, "海", lf, new Rectangle(26, 24, 50, 50), Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                using (Font tf = new Font("Microsoft YaHei UI", 14.5f, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, string.IsNullOrEmpty(this.config.Title) ? Brand.T("申请运维中心 AI 协助") : this.config.Title, tf,
                        new Point(92, 20), Color.White);
                using (Font sf = new Font("Microsoft YaHei UI", 9f))
                    TextRenderer.DrawText(e.Graphics, Brand.T("选择问题类型并描述现象，运维中心将尽快为您远程处理"), sf,
                        new Point(94, 54), Color.FromArgb(219, 234, 254));
            };
            this.Controls.Add(header);

            Button btnClose = new Button();
            btnClose.Text = "✕";
            btnClose.Font = new Font("Microsoft YaHei UI", 11f);
            btnClose.ForeColor = Color.White;
            btnClose.BackColor = Color.FromArgb(37, 99, 235);
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.FlatAppearance.MouseOverBackColor = Color.FromArgb(220, 38, 38);
            btnClose.Location = new Point(W - 46, 14);
            btnClose.Size = new Size(32, 30);
            btnClose.Cursor = Cursors.Hand;
            btnClose.TabStop = false;
            btnClose.Click += delegate { this.DialogResult = DialogResult.Cancel; this.Close(); };
            header.Controls.Add(btnClose);

            int y = 116;
            Label lblPrompt = new Label();
            lblPrompt.Text = this.config.Prompt;
            lblPrompt.Font = new Font("Microsoft YaHei UI", 10f);
            lblPrompt.ForeColor = Color.FromArgb(51, 65, 85);
            lblPrompt.Location = new Point(x, y);
            lblPrompt.Size = new Size(cw, 26);
            lblPrompt.AutoEllipsis = true;
            this.Controls.Add(lblPrompt);
            y += 36;

            Label lblType = new Label();
            lblType.Text = "问题类型";
            lblType.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblType.ForeColor = UiTheme.Ink;
            lblType.Location = new Point(x, y);
            lblType.AutoSize = true;
            this.Controls.Add(lblType);
            y += 25;

            cbType = new ComboBox();
            cbType.DropDownStyle = ComboBoxStyle.DropDownList;
            cbType.FlatStyle = FlatStyle.Flat;
            cbType.Font = new Font("Microsoft YaHei UI", 10.5f);
            cbType.Location = new Point(x, y);
            cbType.Width = cw;
            cbType.Height = 32;
            foreach (HelpTypeOption opt in this.config.Types) cbType.Items.Add(opt);
            if (cbType.Items.Count > 0) cbType.SelectedIndex = 0;
            this.Controls.Add(cbType);
            y += 46;

            if (this.config.DescEnabled)
            {
                Label lblDesc = new Label();
                lblDesc.Text = string.IsNullOrEmpty(this.config.DescLabel) ? "问题描述" : this.config.DescLabel.TrimEnd('：', ':');
                lblDesc.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
                lblDesc.ForeColor = UiTheme.Ink;
                lblDesc.Location = new Point(x, y);
                lblDesc.AutoSize = true;
                this.Controls.Add(lblDesc);
                y += 25;

                CardPanel descPanel = new CardPanel();
                descPanel.Location = new Point(x, y);
                descPanel.Size = new Size(cw, 132);
                descPanel.FillColor = Color.White;
                descPanel.BorderColor = UiTheme.Border;
                descPanel.Radius = 10;
                this.Controls.Add(descPanel);

                tbDesc = new TextBox();
                tbDesc.BorderStyle = BorderStyle.None;
                tbDesc.Multiline = true;
                tbDesc.ScrollBars = ScrollBars.Vertical;
                tbDesc.BackColor = Color.White;
                tbDesc.ForeColor = UiTheme.Ink;
                tbDesc.Font = new Font("Microsoft YaHei UI", 10.5f);
                tbDesc.MaxLength = 400;
                tbDesc.Location = new Point(12, 10);
                tbDesc.Size = new Size(cw - 26, 110);
                descPanel.Controls.Add(tbDesc);

                lblPlaceholder = new Label();
                lblPlaceholder.Text = "请简要描述现象，例如：OA 打不开、打印机乱打印、软件需要安装或卸载…";
                lblPlaceholder.ForeColor = Color.FromArgb(148, 163, 184);
                lblPlaceholder.BackColor = Color.White;
                lblPlaceholder.Font = new Font("Microsoft YaHei UI", 10f);
                lblPlaceholder.Location = new Point(12, 10);
                lblPlaceholder.Size = new Size(cw - 30, 24);
                lblPlaceholder.Cursor = Cursors.IBeam;
                lblPlaceholder.Click += delegate { tbDesc.Focus(); };
                descPanel.Controls.Add(lblPlaceholder);
                lblPlaceholder.BringToFront();
                tbDesc.TextChanged += delegate { lblPlaceholder.Visible = (tbDesc.Text.Length == 0); };
                tbDesc.Enter += delegate { lblPlaceholder.Visible = (tbDesc.Text.Length == 0); };
                tbDesc.Leave += delegate { lblPlaceholder.Visible = (tbDesc.Text.Length == 0); };
                descPanel.Click += delegate { tbDesc.Focus(); };
                y += 148;
            }

            if (this.config.ConsentRequired)
            {
                CardPanel consentPanel = new CardPanel();
                consentPanel.Location = new Point(x, y);
                consentPanel.Size = new Size(cw, 56);
                consentPanel.FillColor = Color.FromArgb(248, 250, 252);
                consentPanel.BorderColor = Color.FromArgb(226, 232, 240);
                consentPanel.Radius = 10;
                this.Controls.Add(consentPanel);

                cbConsent = new CheckBox();
                cbConsent.Text = string.IsNullOrEmpty(this.config.ConsentText)
                    ? Brand.T("我同意运维中心在本次协助期间临时查看并操作我的电脑桌面，直到我点击断开协助。")
                    : this.config.ConsentText;
                cbConsent.Font = new Font("Microsoft YaHei UI", 9f);
                cbConsent.ForeColor = Color.FromArgb(51, 65, 85);
                cbConsent.BackColor = Color.FromArgb(248, 250, 252);
                cbConsent.Location = new Point(10, 6);
                cbConsent.Size = new Size(cw - 20, 44);
                cbConsent.CheckAlign = ContentAlignment.TopLeft;
                cbConsent.TextAlign = ContentAlignment.TopLeft;
                cbConsent.Checked = false;
                consentPanel.Controls.Add(cbConsent);
                consentPanel.Click += delegate { cbConsent.Checked = !cbConsent.Checked; };
                y += 68;
            }

            CardPanel tipPanel = new CardPanel();
            tipPanel.Location = new Point(x, y);
            tipPanel.Size = new Size(cw, 52);
            tipPanel.FillColor = Color.FromArgb(239, 246, 255);
            tipPanel.BorderColor = Color.FromArgb(191, 219, 254);
            tipPanel.Radius = 10;
            this.Controls.Add(tipPanel);

            Label lblTip = new Label();
            lblTip.Text = string.IsNullOrEmpty(this.config.Tip) ? Brand.T("提示：提交后运维中心会收到提醒，请保持客户端在线。")
                : (this.config.Tip.StartsWith("提示") ? this.config.Tip : "提示：" + this.config.Tip);
            lblTip.ForeColor = Color.FromArgb(29, 78, 216);
            lblTip.BackColor = Color.FromArgb(239, 246, 255);
            lblTip.Font = new Font("Microsoft YaHei UI", 8.8f);
            lblTip.Location = new Point(12, 7);
            lblTip.Size = new Size(cw - 24, 38);
            tipPanel.Controls.Add(lblTip);
            y += 68;

            // 底部按钮区（直接放在窗体上，确保任何 DPI 下都可见可点）
            Label lblBrand = new Label();
            lblBrand.Text = Brand.T("云枢桌面运维 · 安全协助");
            lblBrand.ForeColor = Color.FromArgb(148, 163, 184);
            lblBrand.Font = new Font("Microsoft YaHei UI", 8.5f);
            lblBrand.Location = new Point(x, y + 13);
            lblBrand.AutoSize = true;
            this.Controls.Add(lblBrand);

            ModernButton btnCancel = new ModernButton();
            btnCancel.Text = "取消";
            btnCancel.NormalColor = Color.FromArgb(241, 245, 249);
            btnCancel.HoverColor = Color.FromArgb(226, 232, 240);
            btnCancel.TextColor = Color.FromArgb(51, 65, 85);
            btnCancel.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            btnCancel.Size = new Size(96, 42);
            btnCancel.Location = new Point(W - x - 96, y);
            btnCancel.Click += delegate { this.DialogResult = DialogResult.Cancel; this.Close(); };
            this.Controls.Add(btnCancel);

            ModernButton btnSubmit = new ModernButton();
            btnSubmit.Text = "提交申请";
            btnSubmit.NormalColor = Color.FromArgb(37, 99, 235);
            btnSubmit.HoverColor = Color.FromArgb(29, 78, 216);
            btnSubmit.TextColor = Color.White;
            btnSubmit.Size = new Size(132, 42);
            btnSubmit.Location = new Point(W - x - 96 - 12 - 132, y);
            btnSubmit.Click += delegate { Submit(); };
            this.Controls.Add(btnSubmit);

            int totalH = y + 42 + 28;
            this.ClientSize = new Size(W, totalH);
            this.MaximumSize = this.Size;
            this.MinimumSize = this.Size;
            this.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(203, 213, 225), 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, this.Width - 1, this.Height - 1);
            };
            this.Shown += delegate
            {
                if (this.config.DescEnabled && tbDesc != null) tbDesc.Focus();
                else cbType.Focus();
            };
            this.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { this.DialogResult = DialogResult.Cancel; this.Close(); }
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        private void Submit()
        {
            HelpTypeOption sel = cbType.SelectedItem as HelpTypeOption;
            string t = sel == null ? "" : sel.Name.Trim();
            if (t.Length == 0)
            {
                MessageBox.Show(this, "请选择问题类型。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                cbType.Focus();
                return;
            }
            string d = (this.config.DescEnabled && tbDesc != null) ? (tbDesc.Text ?? "").Trim() : "";
            if (this.config.DescEnabled && this.config.DescRequired && d.Length == 0)
            {
                MessageBox.Show(this, "请在问题描述里填写遇到的现象。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                tbDesc.Focus();
                return;
            }
            if (this.config.DescEnabled && this.config.OtherRequireDesc && sel.RequiresDesc && d.Length == 0)
            {
                MessageBox.Show(this, "选择了「" + t + "」时，请在问题描述里简单写一下现象。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                tbDesc.Focus();
                return;
            }
            if (this.config.ConsentRequired && cbConsent != null && !cbConsent.Checked)
            {
                MessageBox.Show(this, "请先阅读并勾选下方的远程协助授权说明，再提交申请。", this.config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                cbConsent.Focus();
                return;
            }
            ProblemType = t;
            Description = d;
            ConsentGiven = !this.config.ConsentRequired || (cbConsent != null && cbConsent.Checked);
            this.DialogResult = DialogResult.OK;
            this.Close();
        }
    }

    public class RemoteBannerForm : Form
    {
        private Action onDisconnect;
        public RemoteBannerForm(string nodeName, Action onDisconnect)
        {
            this.onDisconnect = onDisconnect;
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.TopMost = true;
            this.StartPosition = FormStartPosition.Manual;
            this.BackColor = Color.FromArgb(15, 46, 90);
            this.Size = new Size(560, 46);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(wa.Left + (wa.Width - this.Width) / 2, wa.Top + 10);

            Label dot = new Label();
            dot.Text = "●";
            dot.ForeColor = Color.FromArgb(74, 222, 128);
            dot.Font = new Font("Microsoft YaHei UI", 11f);
            dot.Location = new Point(14, 11);
            dot.AutoSize = true;
            this.Controls.Add(dot);

            Label lbl = new Label();
            lbl.Text = Brand.T("运维中心正在远程协助您的电脑") + (string.IsNullOrEmpty(nodeName) ? "" : "（" + nodeName + "）");
            lbl.ForeColor = Color.White;
            lbl.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lbl.Location = new Point(38, 13);
            lbl.Size = new Size(390, 22);
            lbl.AutoEllipsis = true;
            this.Controls.Add(lbl);

            ModernButton btn = new ModernButton();
            btn.Text = "断开协助";
            btn.NormalColor = Color.FromArgb(220, 38, 38);
            btn.HoverColor = Color.FromArgb(185, 28, 28);
            btn.Font = new Font("Microsoft YaHei UI", 8.8f, FontStyle.Bold);
            btn.Size = new Size(92, 28);
            btn.Location = new Point(this.Width - 104, 9);
            btn.Click += delegate
            {
                if (this.onDisconnect != null) this.onDisconnect();
            };
            this.Controls.Add(btn);

            MouseEventHandler drag = delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    Native.ReleaseCapture();
                    Native.SendMessage(this.Handle, Native.WM_NCLBUTTONDOWN, Native.HT_CAPTION, 0);
                }
            };
            this.MouseDown += drag;
            dot.MouseDown += drag;
            lbl.MouseDown += drag;
        }
    }

    public class CaseResultForm : Form
    {
        public CaseResultForm(string sender, string problem, string cause, string solution)
        {
            this.Text = "本次协助处理结果";
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.ShowInTaskbar = true;
            this.BackColor = Color.White;

            int W = 600;
            int x = 30;
            int cw = W - x * 2;

            GradientHeader header = new GradientHeader();
            header.Color1 = Color.FromArgb(6, 78, 59);
            header.Color2 = Color.FromArgb(16, 185, 129);
            header.Location = new Point(0, 0);
            header.Size = new Size(W, 92);
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Font tf = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, "本次协助处理结果", tf, new Point(30, 20), Color.White);
                using (Font sf = new Font("Microsoft YaHei UI", 9f))
                    TextRenderer.DrawText(e.Graphics, Brand.T("运维中心已完成本次协助，以下为处理说明") + (string.IsNullOrEmpty(sender) ? "" : " · " + sender), sf, new Point(32, 54), Color.FromArgb(209, 250, 229));
            };
            header.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    Native.ReleaseCapture();
                    Native.SendMessage(this.Handle, Native.WM_NCLBUTTONDOWN, Native.HT_CAPTION, 0);
                }
            };
            this.Controls.Add(header);

            int y = 112;
            y = AddResultBlock("问题是什么", problem, Color.FromArgb(180, 35, 24), Color.FromArgb(254, 242, 242), y, x, cw, 96);
            y = AddResultBlock("怎么出现的", cause, Color.FromArgb(181, 71, 8), Color.FromArgb(255, 247, 237), y, x, cw, 96);
            y = AddResultBlock("怎么解决的", solution, Color.FromArgb(6, 95, 70), Color.FromArgb(236, 253, 245), y, x, cw, 122);

            ModernButton btnCopy = new ModernButton();
            btnCopy.Text = "复制结果";
            btnCopy.NormalColor = Color.FromArgb(241, 245, 249);
            btnCopy.HoverColor = Color.FromArgb(226, 232, 240);
            btnCopy.TextColor = Color.FromArgb(51, 65, 85);
            btnCopy.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            btnCopy.Size = new Size(100, 42);
            btnCopy.Location = new Point(W - x - 128 - 12 - 100, y + 6);
            btnCopy.Click += delegate
            {
                try
                {
                    Clipboard.SetText("问题是什么：" + problem + "\r\n怎么出现的：" + cause + "\r\n怎么解决的：" + solution);
                    MessageBox.Show(this, "处理结果已复制到剪贴板。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch { }
            };
            this.Controls.Add(btnCopy);

            ModernButton btnOk = new ModernButton();
            btnOk.Text = "我知道了";
            btnOk.NormalColor = Color.FromArgb(5, 150, 105);
            btnOk.HoverColor = Color.FromArgb(4, 120, 87);
            btnOk.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            btnOk.Size = new Size(128, 42);
            btnOk.Location = new Point(W - x - 128, y + 6);
            btnOk.Click += delegate { this.Close(); };
            this.Controls.Add(btnOk);

            int totalH = y + 64;
            this.ClientSize = new Size(W, totalH);
            this.MaximumSize = this.Size;
            this.MinimumSize = this.Size;
            this.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(203, 213, 225), 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, this.Width - 1, this.Height - 1);
            };
            this.KeyPreview = true;
            this.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) this.Close(); };
            this.Shown += delegate { try { btnOk.Focus(); } catch { } };
        }

        private int AddResultBlock(string title, string content, Color titleColor, Color backColor, int y, int x, int cw, int height)
        {
            Label lbl = new Label();
            lbl.Text = title;
            lbl.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lbl.ForeColor = titleColor;
            lbl.Location = new Point(x, y);
            lbl.AutoSize = true;
            this.Controls.Add(lbl);

            CardPanel card = new CardPanel();
            card.Location = new Point(x, y + 24);
            card.Size = new Size(cw, height);
            card.FillColor = backColor;
            card.BorderColor = Color.FromArgb(226, 232, 240);
            card.Radius = 10;
            this.Controls.Add(card);

            TextBox tb = new TextBox();
            tb.Multiline = true;
            tb.ReadOnly = true;
            tb.TabStop = false;
            tb.BorderStyle = BorderStyle.None;
            tb.BackColor = backColor;
            tb.ForeColor = UiTheme.Ink;
            tb.Font = new Font("Microsoft YaHei UI", 10f);
            tb.ScrollBars = ScrollBars.Vertical;
            tb.Location = new Point(12, 10);
            tb.Size = new Size(cw - 26, height - 20);
            tb.Text = content ?? "";
            card.Controls.Add(tb);
            return y + 24 + height + 14;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;
                return cp;
            }
        }
    }

    public class SetupForm : Form
    {
        private TextBox tbUrl;
        private Label lblStatus;
        private Button btnRetry, btnExit;
        private volatile bool closing = false;
        private string regId = "";
        private string secret = "";
        private string regServer = "";
        private string nodeId = "";
        private NotifyIcon setupTray;
        private System.Windows.Forms.Timer blinkTimer;
        private ContextMenuStrip setupMenu;
        private Icon setupIconA, setupIconB;
        private bool setupBlinkOn = false;
        private bool allowClose = false;
        private bool trayWaiting = true;
        private string trayStateText = "等待授权中…";

        public SetupForm()
        {
            this.Text = Brand.Name + "代理 - 自动注册接入";
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(560, 320);
            this.TopMost = true;

            string presetBase = AppBootstrap.ServerBase;
            bool preset = !string.IsNullOrEmpty(presetBase);
            int y = 22;
            AddLabel(preset ? (Brand.Dept + "服务器地址（已预配置）") : (Brand.Dept + "服务器地址"), 26, y); y += 26;
            tbUrl = AddBox(preset ? presetBase : "http://127.0.0.1:8095", 26, y, 500); y += 42;
            if (preset) tbUrl.ReadOnly = true;
            AddLabel("无需填写节点 ID / 接入码：本机运行后会自动注册，" + Brand.Dept + "审核通过即自动上线。", 26, y); y += 34;
            lblStatus = new Label();
            lblStatus.Text = "准备自动注册...";
            lblStatus.Location = new Point(26, y);
            lblStatus.Size = new Size(500, 110);
            lblStatus.ForeColor = Color.FromArgb(30, 64, 120);
            this.Controls.Add(lblStatus);

            btnRetry = new Button();
            btnRetry.Text = "重新注册";
            btnRetry.Size = new Size(120, 36);
            btnRetry.Location = new Point(26, 268);
            btnRetry.Enabled = false;
            btnRetry.Click += delegate { BeginRegister(); };

            btnExit = new Button();
            btnExit.Text = "退出";
            btnExit.Size = new Size(90, 36);
            btnExit.Location = new Point(160, 268);
            btnExit.Click += delegate { FinishDialog(DialogResult.Cancel); };

            this.Controls.Add(btnRetry);
            this.Controls.Add(btnExit);
            this.ShowInTaskbar = false;
            SetupTray();
            this.FormClosing += OnSetupClosing;
            this.FormClosed += delegate { StopSetupTray(); };
            this.Shown += delegate { HideToTray(); BeginRegister(); };
        }

        private static string Trunc(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= n ? s : s.Substring(0, n);
        }

        private void SetupTray()
        {
            setupMenu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("打开注册窗口");
            openItem.Click += delegate { ShowFromTray(); };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { FinishDialog(DialogResult.Cancel); };
            setupMenu.Items.Add(openItem);
            setupMenu.Items.Add(new ToolStripSeparator());
            setupMenu.Items.Add(exitItem);

            setupIconA = TrayApp.MakeIcon(Color.FromArgb(37, 99, 235));
            setupIconB = TrayApp.MakeIcon(Color.FromArgb(245, 158, 11));
            setupTray = new NotifyIcon();
            setupTray.Icon = setupIconA;
            setupTray.Text = Trunc(Brand.Name + "代理 - " + trayStateText, 63);
            setupTray.ContextMenuStrip = setupMenu;
            setupTray.Visible = true;
            setupTray.DoubleClick += delegate { ShowFromTray(); };

            blinkTimer = new System.Windows.Forms.Timer();
            blinkTimer.Interval = 550;
            blinkTimer.Tick += delegate
            {
                if (!trayWaiting || setupTray == null) return;
                setupBlinkOn = !setupBlinkOn;
                try { setupTray.Icon = setupBlinkOn ? setupIconB : setupIconA; } catch { }
            };
            blinkTimer.Start();
        }

        private void StopSetupTray()
        {
            try { if (blinkTimer != null) blinkTimer.Stop(); } catch { }
            try { if (setupTray != null) { setupTray.Visible = false; setupTray.Dispose(); setupTray = null; } } catch { }
            try { if (setupMenu != null) { setupMenu.Dispose(); setupMenu = null; } } catch { }
            try { if (setupIconA != null) { setupIconA.Dispose(); setupIconA = null; } } catch { }
            try { if (setupIconB != null) { setupIconB.Dispose(); setupIconB = null; } } catch { }
        }

        private void OnSetupClosing(object sender, FormClosingEventArgs e)
        {
            if (!allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            closing = true;
            StopSetupTray();
        }

        private void HideToTray()
        {
            if (this.IsDisposed) return;
            // 保持窗体 Visible=true（否则 ShowDialog 模态循环会退出），但完全透明并移出屏幕、不占任务栏。
            this.ShowInTaskbar = false;
            this.Opacity = 0;
            this.Location = new Point(-32000, -32000);
        }

        private void ShowFromTray()
        {
            if (this.IsDisposed) return;
            this.ShowInTaskbar = true;
            this.Opacity = 1;
            this.WindowState = FormWindowState.Normal;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.CenterToScreen();
            this.Show();
            this.Activate();
            this.BringToFront();
        }

        private void FinishDialog(DialogResult result)
        {
            allowClose = true;
            try { this.DialogResult = result; } catch { }
            try { this.Close(); } catch { }
        }

        private void SetTrayState(string text, bool waiting)
        {
            if (this.IsDisposed) return;
            try
            {
                this.BeginInvoke((Action)delegate
                {
                    if (this.IsDisposed) return;
                    trayStateText = text;
                    trayWaiting = waiting;
                    if (setupTray != null)
                    {
                        setupTray.Text = Trunc(Brand.Name + "代理 - " + text, 63);
                        if (!waiting) setupTray.Icon = setupIconB;
                    }
                    if (blinkTimer != null)
                    {
                        if (waiting) { if (!blinkTimer.Enabled) blinkTimer.Start(); }
                        else blinkTimer.Stop();
                    }
                });
            }
            catch { }
        }

        private void NotifyBalloon(string title, string text, ToolTipIcon icon)
        {
            if (this.IsDisposed) return;
            try
            {
                this.BeginInvoke((Action)delegate
                {
                    if (this.IsDisposed || setupTray == null) return;
                    try { setupTray.ShowBalloonTip(5000, title, text, icon); } catch { }
                });
            }
            catch { }
        }

        private void AddLabel(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.AutoSize = true;
            this.Controls.Add(l);
        }

        private TextBox AddBox(string text, int x, int y, int w)
        {
            TextBox tb = new TextBox();
            tb.Text = text;
            tb.Location = new Point(x, y);
            tb.Width = w;
            this.Controls.Add(tb);
            return tb;
        }

        private void SetStatus(string text, bool enableRetry)
        {
            if (this.IsDisposed) return;
            try
            {
                this.BeginInvoke((Action)delegate
                {
                    if (this.IsDisposed) return;
                    lblStatus.Text = text;
                    btnRetry.Enabled = enableRetry;
                    tbUrl.Enabled = enableRetry;
                });
            }
            catch { }
        }

        private void BeginRegister()
        {
            string baseUrl = (tbUrl.Text ?? "").Trim().TrimEnd('/');
            if (baseUrl.StartsWith("ws://")) baseUrl = "http://" + baseUrl.Substring(5);
            if (baseUrl.StartsWith("wss://")) baseUrl = "https://" + baseUrl.Substring(6);
            if (baseUrl.EndsWith("/agent/ws")) baseUrl = baseUrl.Substring(0, baseUrl.Length - "/agent/ws".Length);
            if (!(baseUrl.StartsWith("http://") || baseUrl.StartsWith("https://")))
            {
                SetStatus("服务器地址需以 http:// 或 https:// 开头，例如 http://127.0.0.1:8095", true);
                return;
            }
            regServer = baseUrl;
            btnRetry.Enabled = false;
            tbUrl.Enabled = false;
            lblStatus.Text = Brand.T("正在向运维中心服务器自动注册本机...");
            HideToTray();
            SetTrayState("正在注册，请稍候…", true);
            Thread th = new Thread(RegisterLoop);
            th.IsBackground = true;
            th.Start();
        }

        private static string HttpJson(string url, string method, string body, out int status)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.UserAgent = "DeskOpsAgent/" + Brand.Version;
            if (method == "POST")
            {
                byte[] data = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(body) ? "{}" : body);
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    status = (int)resp.StatusCode;
                    return sr.ReadToEnd();
                }
            }
            catch (WebException we)
            {
                HttpWebResponse er = we.Response as HttpWebResponse;
                if (er != null)
                {
                    using (er)
                    using (StreamReader sr = new StreamReader(er.GetResponseStream(), Encoding.UTF8))
                    {
                        status = (int)er.StatusCode;
                        return sr.ReadToEnd();
                    }
                }
                status = 0;
                throw;
            }
        }

        private static Dictionary<string, object> ParseJson(string text)
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                return js.Deserialize<Dictionary<string, object>>(text);
            }
            catch { return null; }
        }

        private void RegisterLoop()
        {
            RunRegisterLoop(true);
        }

        private void RunRegisterLoop(bool allowResume)
        {
            try
            {
                string baseUrl = regServer;
                PendingEnrollment pending = allowResume ? PendingEnrollment.Load() : null;
                bool resumed = pending != null
                    && !string.IsNullOrEmpty(pending.RegId)
                    && !string.IsNullOrEmpty(pending.Secret)
                    && string.Equals((pending.ServerBase ?? "").TrimEnd('/'), baseUrl, StringComparison.OrdinalIgnoreCase);
                if (resumed)
                {
                    regId = pending.RegId;
                    secret = pending.Secret;
                    nodeId = pending.NodeId;
                    SetStatus("正在检查本机接入申请的审核状态...\r\n审核通过后将自动连接上线；程序会驻留在右下角托盘，无需打开窗口。", false);
                    SetTrayState("等待授权中…", true);
                }
                else
                {
                    Dictionary<string, object> req = new Dictionary<string, object>();
                    req["hostname"] = Environment.MachineName;
                    req["username"] = Environment.UserName;
                    req["os"] = Environment.OSVersion.VersionString;
                    req["ip"] = Helpers.GetLocalIPv4();
                    req["agent_version"] = Brand.Version;
                    req["node_name"] = Environment.MachineName;
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    int httpStatus;
                    string body = HttpJson(baseUrl + "/api/agent/register", "POST", js.Serialize(req), out httpStatus);
                    Dictionary<string, object> res = ParseJson(body);
                    if (res == null || !res.ContainsKey("ok") || !Convert.ToBoolean(res["ok"]))
                    {
                        string err = res != null && res.ContainsKey("error") ? Convert.ToString(res["error"]) : ("HTTP " + httpStatus);
                        SetStatus("自动注册失败：" + err + "\r\n请检查与服务器（" + baseUrl + "）的网络连通性；双击右下角托盘图标可重新填写地址并注册。", true);
                        SetTrayState("自动注册失败，点击查看", false);
                        NotifyBalloon("自动注册失败", err + "，双击右下角托盘图标可修改服务器地址。", ToolTipIcon.Warning);
                        return;
                    }
                    regId = Convert.ToString(res["reg_id"]);
                    secret = Convert.ToString(res["secret"]);
                    nodeId = Convert.ToString(res["node_id"]);
                    PendingEnrollment pe = new PendingEnrollment();
                    pe.ServerBase = baseUrl;
                    pe.RegId = regId;
                    pe.Secret = secret;
                    pe.NodeId = nodeId;
                    PendingEnrollment.Save(pe);
                    SetStatus("已自动注册到服务器！\r\n预分配节点：" + nodeId + Brand.T("\r\n状态：等待运维中心审核接入...\r\n审核通过后本机将自动连接；程序会驻留在右下角托盘，无需打开窗口。"), false);
                    SetTrayState("等待授权中…", true);
                    NotifyBalloon(Brand.T("等待管理员授权"), "已提交本机接入申请（节点 " + nodeId + "）。审核通过后会自动连接上线，可在右下角托盘查看状态。", ToolTipIcon.Info);
                }
                int waited = 0;
                while (!closing)
                {
                    Thread.Sleep(3000);
                    waited += 3;
                    if (closing) return;
                    int st;
                    string stBody;
                    try
                    {
                        stBody = HttpJson(baseUrl + "/api/agent/status?reg_id=" + Uri.EscapeDataString(regId) + "&secret=" + Uri.EscapeDataString(secret), "GET", null, out st);
                    }
                    catch
                    {
                        SetStatus("等待审核中（网络暂时中断，自动重试中，已等待 " + waited + " 秒）...\r\n预分配节点：" + nodeId, false);
                        SetTrayState("等待授权中…（网络重试）", true);
                        continue;
                    }
                    Dictionary<string, object> sr = ParseJson(stBody);
                    if (sr == null) continue;
                    if (sr.ContainsKey("error") || st >= 400)
                    {
                        if (resumed)
                        {
                            PendingEnrollment.Clear();
                            RunRegisterLoop(false);
                            return;
                        }
                        string err = sr.ContainsKey("error") ? Convert.ToString(sr["error"]) : ("HTTP " + st);
                        SetStatus("服务器拒绝了本机凭证：" + err + "\r\n请双击右下角托盘图标打开窗口后点「重新注册」。", true);
                        SetTrayState("接入凭证失效，点击查看", false);
                        NotifyBalloon("接入凭证失效", err, ToolTipIcon.Warning);
                        return;
                    }
                    string state = sr.ContainsKey("status") ? Convert.ToString(sr["status"]) : "";
                    if (state == "approved")
                    {
                        string accessToken = sr.ContainsKey("access_token") ? Convert.ToString(sr["access_token"]) : secret;
                        string wsUrl = sr.ContainsKey("ws_url") ? Convert.ToString(sr["ws_url"]) : baseUrl.Replace("http://", "ws://").Replace("https://", "wss://") + "/agent/ws";
                        AgentConfig cfg = new AgentConfig();
                        cfg.ServerUrl = wsUrl;
                        cfg.NodeId = sr.ContainsKey("node_id") ? Convert.ToString(sr["node_id"]) : nodeId;
                        cfg.Token = accessToken;
                        cfg.NodeName = Environment.MachineName;
                        AgentConfig.Save(cfg);
                        PendingEnrollment.Clear();
                        SetTrayState("已授权，正在连接上线…", false);
                        SetStatus("审核已通过，正在连接上线...", false);
                        NotifyBalloon(Brand.Name + "代理", "已审核通过，正在连接上线...", ToolTipIcon.Info);
                        if (this.IsDisposed) return;
                        try
                        {
                            this.BeginInvoke((Action)delegate
                            {
                                if (this.IsDisposed) return;
                                FinishDialog(DialogResult.OK);
                            });
                        }
                        catch { }
                        return;
                    }
                    if (state == "rejected")
                    {
                        PendingEnrollment.Clear();
                        SetStatus(Brand.T("运维中心拒绝本次接入申请，请联系运维中心后双击右下角托盘图标点「重新注册」。"), true);
                        SetTrayState("接入申请被拒绝，点击查看", false);
                        NotifyBalloon("接入申请被拒绝", "请联系" + Brand.Dept + "后再重新申请。", ToolTipIcon.Warning);
                        return;
                    }
                    if (state == "revoked")
                    {
                        PendingEnrollment.Clear();
                        SetStatus(Brand.T("本机节点已被运维中心删除或授权失效，请联系运维中心后双击右下角托盘图标重新注册。"), true);
                        SetTrayState("授权已失效，点击查看", false);
                        return;
                    }
                    SetStatus("已自动注册到服务器！\r\n预分配节点：" + nodeId + Brand.T("\r\n状态：等待运维中心审核接入（已等待 ") + waited + " 秒）...\r\n审核通过后本机将自动连接；程序会驻留在右下角托盘，无需打开窗口。", false);
                    SetTrayState("等待授权中…", true);
                }
            }
            catch (Exception ex)
            {
                SetStatus("自动注册失败：" + ex.Message + "\r\n请确认能访问服务器；双击右下角托盘图标可打开窗口查看并点「重新注册」。", true);
                SetTrayState("自动注册失败，点击查看", false);
                NotifyBalloon("自动注册失败", ex.Message, ToolTipIcon.Warning);
            }
        }
    }

    public class LocalCapability
    {
        public string PackId = "";
        public string Name = "";
        public string Version = "";
        public string SpecJson = "{}";
        public string AcceptedAt = "";
    }

    public class LocalCapabilityStep
    {
        public string Action = "";
        public string Label = "";
        public Dictionary<string, object> Params = new Dictionary<string, object>();
        public bool ContinueOnError = false;
    }

    public class LocalCapabilityRule
    {
        public string PackId = "";
        public string PackName = "";
        public string Version = "";
        public string RuleId = "";
        public string Name = "";
        public string Description = "";
        public bool RequiresConfirm = true;
        public List<LocalCapabilityStep> Steps = new List<LocalCapabilityStep>();
    }

    /// <summary>员工端本地已确认接收的能力包（规则集）仓库；未确认的包不会落盘，也不会执行。</summary>
    public static class CapabilityStore
    {
        private static readonly object sync = new object();
        private static bool loaded = false;
        private static Dictionary<string, LocalCapability> items = new Dictionary<string, LocalCapability>();

        private static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAgent", "capabilities.json"); }
        }

        private static void Load()
        {
            if (loaded) return;
            lock (sync)
            {
                if (loaded) return;
                items = new Dictionary<string, LocalCapability>();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        string text = File.ReadAllText(FilePath, Encoding.UTF8);
                        JavaScriptSerializer js = new JavaScriptSerializer();
                        js.MaxJsonLength = 10 * 1024 * 1024;
                        Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(text);
                        if (root != null)
                        {
                            foreach (KeyValuePair<string, object> kv in root)
                            {
                                Dictionary<string, object> d = kv.Value as Dictionary<string, object>;
                                if (d == null) continue;
                                LocalCapability c = new LocalCapability();
                                c.PackId = kv.Key;
                                c.Name = Helpers.DictStr(d, "name", kv.Key);
                                c.Version = Helpers.DictStr(d, "version", "");
                                c.SpecJson = Helpers.DictStr(d, "spec_json", "{}");
                                c.AcceptedAt = Helpers.DictStr(d, "accepted_at", "");
                                items[kv.Key] = c;
                            }
                        }
                    }
                }
                catch { items = new Dictionary<string, LocalCapability>(); }
                loaded = true;
            }
        }

        private static void Save()
        {
            try
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                foreach (KeyValuePair<string, LocalCapability> kv in items)
                {
                    Dictionary<string, object> d = new Dictionary<string, object>();
                    d["name"] = kv.Value.Name;
                    d["version"] = kv.Value.Version;
                    d["spec_json"] = kv.Value.SpecJson;
                    d["accepted_at"] = kv.Value.AcceptedAt;
                    root[kv.Key] = d;
                }
                string dir = Path.GetDirectoryName(FilePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 10 * 1024 * 1024;
                File.WriteAllText(FilePath, js.Serialize(root), Encoding.UTF8);
            }
            catch { }
        }

        public static bool IsAccepted(string packId, string version)
        {
            Load();
            lock (sync)
            {
                LocalCapability c;
                return !string.IsNullOrEmpty(packId) && items.TryGetValue(packId, out c) && c.Version == version;
            }
        }

        public static string[] AcceptedIds()
        {
            Load();
            lock (sync) { return items.Keys.ToArray(); }
        }

        public static int Count
        {
            get { Load(); lock (sync) { return items.Count; } }
        }

        public static void Accept(string packId, string version, string name, string specJson)
        {
            Load();
            lock (sync)
            {
                LocalCapability c = new LocalCapability();
                c.PackId = packId;
                c.Version = version;
                c.Name = name;
                c.SpecJson = string.IsNullOrEmpty(specJson) ? "{}" : specJson;
                c.AcceptedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                items[packId] = c;
                Save();
            }
        }

        public static void Remove(string packId)
        {
            Load();
            lock (sync)
            {
                if (items.Remove(packId)) Save();
            }
        }

        public static List<LocalCapability> ListAll()
        {
            Load();
            lock (sync) { return items.Values.OrderBy(x => x.Name).ToList(); }
        }

        public static LocalCapabilityRule FindRule(string packId, string version, string ruleId)
        {
            Load();
            LocalCapability cap = null;
            lock (sync)
            {
                LocalCapability c;
                if (items.TryGetValue(packId, out c) && c.Version == version) cap = c;
            }
            if (cap == null) return null;
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 10 * 1024 * 1024;
                Dictionary<string, object> spec = js.Deserialize<Dictionary<string, object>>(cap.SpecJson);
                if (spec == null) return null;
                bool requiresConfirm = true;
                object rcObj;
                if (spec.TryGetValue("requires_confirm", out rcObj) && rcObj != null)
                {
                    try { requiresConfirm = Convert.ToBoolean(rcObj); } catch { }
                }
                object rulesObj;
                if (!spec.TryGetValue("rules", out rulesObj)) return null;
                IEnumerable rules = rulesObj as IEnumerable;
                if (rules == null || rulesObj is string) return null;
                foreach (object ro in rules)
                {
                    Dictionary<string, object> rd = ro as Dictionary<string, object>;
                    if (rd == null) continue;
                    string rid = Helpers.DictStr(rd, "id", "");
                    if (rid != ruleId) continue;
                    LocalCapabilityRule rule = new LocalCapabilityRule();
                    rule.PackId = packId;
                    rule.PackName = cap.Name;
                    rule.Version = version;
                    rule.RuleId = rid;
                    rule.Name = Helpers.DictStr(rd, "name", rid);
                    rule.Description = Helpers.DictStr(rd, "description", "");
                    rule.RequiresConfirm = requiresConfirm;
                    object stepsObj;
                    if (rd.TryGetValue("steps", out stepsObj))
                    {
                        IEnumerable steps = stepsObj as IEnumerable;
                        if (steps != null && !(stepsObj is string))
                        {
                            foreach (object so in steps)
                            {
                                Dictionary<string, object> sd = so as Dictionary<string, object>;
                                if (sd == null) continue;
                                string act = Helpers.DictStr(sd, "action", "");
                                if (string.IsNullOrEmpty(act)) continue;
                                if (act == "dns_set_dhcp" || act == "dns_set_company") rule.RequiresConfirm = true;
                                LocalCapabilityStep st = new LocalCapabilityStep();
                                st.Action = act;
                                st.Label = Helpers.DictStr(sd, "label", "");
                                st.ContinueOnError = false;
                                object coe;
                                if (sd.TryGetValue("continue_on_error", out coe) && coe != null)
                                {
                                    try { st.ContinueOnError = Convert.ToBoolean(coe); } catch { }
                                }
                                object po;
                                if (sd.TryGetValue("params", out po) && po is Dictionary<string, object>)
                                    st.Params = (Dictionary<string, object>)po;
                                rule.Steps.Add(st);
                            }
                        }
                    }
                    return rule;
                }
            }
            catch { }
            return null;
        }
    }

    /// <summary>客户端「关于」窗口：展示版本号、节点/服务器信息、功能说明、开源与版权声明。</summary>
    public class AboutForm : Form
    {
        private LinkLabel linkGithub;

        public AboutForm(AgentConfig cfg)
        {
            this.Text = "关于 " + Brand.Name;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.ClientSize = new Size(600, 600);
            this.BackColor = Color.White;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.ShowInTaskbar = false;

            Color accent = Color.FromArgb(29, 78, 216);
            try { if (!string.IsNullOrEmpty(Brand.PrimaryColor)) accent = ColorTranslator.FromHtml(Brand.PrimaryColor); } catch { }

            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 108;
            header.BackColor = accent;
            this.Controls.Add(header);

            Label title = new Label();
            title.Text = Brand.Name + " 桌面运维代理";
            title.Font = new Font("Microsoft YaHei UI", 16f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.AutoSize = true;
            title.Location = new Point(28, 22);
            header.Controls.Add(title);

            Label sub = new Label();
            sub.Text = Brand.Footer + "  ·  " + Brand.Dept;
            sub.Font = new Font("Microsoft YaHei UI", 9.5f);
            sub.ForeColor = Color.FromArgb(219, 234, 254);
            sub.AutoSize = true;
            sub.Location = new Point(30, 64);
            header.Controls.Add(sub);

            Label ver = new Label();
            ver.Text = "v" + Brand.Version;
            ver.Font = new Font("Consolas", 12f, FontStyle.Bold);
            ver.ForeColor = Color.White;
            ver.AutoSize = true;
            ver.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            ver.Location = new Point(505, 30);
            header.Controls.Add(ver);

            string serverBase = cfg != null ? (cfg.ServerUrl ?? "") : "";
            string nodeId = cfg != null ? (cfg.NodeId ?? "") : "";
            string nodeName = cfg != null ? (cfg.NodeName ?? "") : "";

            AddSection("版本与节点信息", 128);
            AddLine("客户端版本：v" + Brand.Version, 156);
            AddLine("节点：" + (string.IsNullOrEmpty(nodeName) ? nodeId : nodeName + "（" + nodeId + "）"), 184);
            AddLine("服务器：" + serverBase, 212);
            if (!string.IsNullOrEmpty(Brand.Company)) AddLine("所属单位：" + Brand.Company, 240);

            int y = string.IsNullOrEmpty(Brand.Company) ? 248 : 276;
            AddSection("功能说明", y);
            Label desc = new Label();
            desc.Bounds = new Rectangle(30, y + 28, 540, 86);
            desc.Text = "面向企业桌面运维的 AI 代理客户端。可通过 MCP 接入 OpenClaw、WorkBuddy、豆包工作、千问办公等平台，在员工授权与白名单范围内执行只读诊断；能力包需经员工确认后生效，全程可审计、可撤销。";
            desc.ForeColor = Color.FromArgb(51, 65, 85);
            this.Controls.Add(desc);

            y += 122;
            AddSection("开源与版权", y);
            Label lic = new Label();
            lic.Bounds = new Rectangle(30, y + 28, 540, 24);
            lic.Text = "DeskOps（云枢桌面运维）开源客户端 · MIT License";
            lic.ForeColor = Color.FromArgb(51, 65, 85);
            this.Controls.Add(lic);

            linkGithub = new LinkLabel();
            linkGithub.Bounds = new Rectangle(30, y + 54, 540, 24);
            linkGithub.Text = "开源仓库：https://github.com/xrfish/deskops";
            linkGithub.LinkColor = accent;
            linkGithub.LinkBehavior = LinkBehavior.HoverUnderline;
            linkGithub.LinkClicked += delegate
            {
                try { Process.Start(new ProcessStartInfo("https://github.com/xrfish/deskops") { UseShellExecute = true }); } catch { }
            };
            this.Controls.Add(linkGithub);

            Label copyright = new Label();
            copyright.Bounds = new Rectangle(30, y + 86, 540, 24);
            copyright.Text = "Copyright © 2026 xrfish. All rights reserved.";
            copyright.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            copyright.ForeColor = Color.FromArgb(30, 41, 59);
            this.Controls.Add(copyright);

            Label notice = new Label();
            notice.Bounds = new Rectangle(30, y + 112, 540, 22);
            notice.Text = "使用、复制、修改或分发本客户端及衍生作品时，请保留版权声明、LICENSE 与 NOTICE。";
            notice.Font = new Font("Microsoft YaHei UI", 8.5f);
            notice.ForeColor = Color.FromArgb(100, 116, 139);
            this.Controls.Add(notice);

            Button btnOk = new Button();
            btnOk.Text = "确定";
            btnOk.Size = new Size(96, 34);
            btnOk.Location = new Point(480, 552);
            btnOk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnOk.DialogResult = DialogResult.OK;
            btnOk.FlatStyle = FlatStyle.Flat;
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.BackColor = accent;
            btnOk.ForeColor = Color.White;
            btnOk.Cursor = Cursors.Hand;
            this.Controls.Add(btnOk);
            this.AcceptButton = btnOk;
            this.CancelButton = btnOk;
        }

        private void AddSection(string text, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(15, 23, 42);
            l.AutoSize = true;
            l.Location = new Point(28, y);
            this.Controls.Add(l);
        }

        private void AddLine(string text, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = Color.FromArgb(51, 65, 85);
            l.AutoSize = false;
            l.Bounds = new Rectangle(32, y, 536, 24);
            this.Controls.Add(l);
        }
    }

    public class TrayApp : ApplicationContext
    {
        private AgentConfig cfg;
        private NotifyIcon tray;
        private ContextMenuStrip menu;
        private ToolStripMenuItem statusItem;
        private ToolStripMenuItem helpItem;
        private ToolStripMenuItem disconnectItem;
        private ToolStripMenuItem infoItem;
        private ToolStripMenuItem syncCapItem;
        private ToolStripMenuItem checkUpdateItem;
        private System.Threading.Timer updateTimer;
        private ToolStripMenuItem capInfoItem;
        private ToolStripMenuItem directItem;
        private Control invoker;
        private AgentClient client;
        private Icon iconOffline, iconOnline, iconBusy;
        private Icon brandIcon = null;
        private string brandIconUrl = "";
        private string currentSessionId = "";
        private string nodeTitle = "";
        private RemoteBannerForm remoteBanner;
        private bool directManaged = false;
        private bool helpPending = false;
        private ConfirmDialog sessionDialog = null;
        private string sessionDialogSid = "";
        private ConfirmDialog actionDialog = null;
        private HelpRequestForm helpForm = null;
        public string CurrentSessionId { get { return currentSessionId; } }
        public bool DirectManaged { get { return directManaged; } }

        public TrayApp(AgentConfig cfg)
        {
            this.cfg = cfg;
            this.nodeTitle = string.IsNullOrEmpty(cfg.NodeName) ? cfg.NodeId : cfg.NodeName;
            invoker = new Control();
            invoker.CreateControl();
            iconOffline = MakeIcon(Color.FromArgb(120, 130, 140));
            iconOnline = MakeIcon(Color.FromArgb(34, 160, 90));
            iconBusy = MakeIcon(Color.FromArgb(235, 140, 30));

            menu = new ContextMenuStrip();
            statusItem = new ToolStripMenuItem("状态：连接中...");
            statusItem.Enabled = false;
            helpItem = new ToolStripMenuItem(Brand.T("申请运维中心 AI 协助"));
            helpItem.Click += delegate { RequestHelp(); };
            disconnectItem = new ToolStripMenuItem("断开当前协助");
            disconnectItem.Enabled = false;
            disconnectItem.Click += delegate { DisconnectSession(); };
            infoItem = new ToolStripMenuItem("查看节点信息");
            infoItem.Click += delegate { ShowInfo(); };
            syncCapItem = new ToolStripMenuItem("同步能力包（拉取/更新）");
            syncCapItem.Click += delegate { SyncCapabilities(); };
            checkUpdateItem = new ToolStripMenuItem("检查更新");
            checkUpdateItem.Click += delegate { AgentUpdater.CheckInBackground(cfg, this, true); };
            capInfoItem = new ToolStripMenuItem("查看已接收能力包");
            capInfoItem.Click += delegate { ShowCapabilitiesInfo(); };
            directItem = new ToolStripMenuItem(Brand.T("运维中心直管（免确认）"));
            directItem.CheckOnClick = false;
            directItem.Enabled = false;
            directItem.Click += delegate { ToggleDirectManaged(); };
            ToolStripMenuItem aboutItem = new ToolStripMenuItem("关于 " + Brand.Name + "代理");
            aboutItem.Click += delegate { ShowAbout(); };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { ExitApp(); };

            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(helpItem);
            menu.Items.Add(disconnectItem);
            menu.Items.Add(infoItem);
            menu.Items.Add(syncCapItem);
            menu.Items.Add(checkUpdateItem);
            menu.Items.Add(capInfoItem);
            menu.Items.Add(directItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(aboutItem);
            menu.Items.Add(exitItem);

            tray = new NotifyIcon();
            tray.Icon = iconOffline;
            tray.Text = Truncate(Brand.T("云枢桌面运维代理 - ") + nodeTitle, 63);
            tray.ContextMenuStrip = menu;
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowInfo(); };

            client = new AgentClient(cfg, this);
            client.Start();
            ThreadPool.QueueUserWorkItem(delegate
            {
                Brand.Fetch(cfg.ServerUrl);
                Ui(delegate { ApplyBrandLabels(); });
                try { Thread.Sleep(1200); AgentUpdater.CheckInBackground(cfg, this, false); } catch { }
            });
            try
            {
                updateTimer = new System.Threading.Timer(delegate { AgentUpdater.CheckInBackground(cfg, this, false); }, null, TimeSpan.FromMinutes(10), TimeSpan.FromHours(2));
            }
            catch { }
        }

        public void ApplyBrandLabels()
        {
            try
            {
                if (helpItem != null) helpItem.Text = Brand.HelpTitle + (helpPending ? "（申请中）" : "");
                if (directItem != null) directItem.Text = Brand.Dept + "直管（免确认）";
                if (capInfoItem != null) capInfoItem.Text = "查看已接收能力包（" + CapabilityStore.Count + "）";
                if (tray != null)
                {
                    bool on = client != null && client.IsOnline;
                    tray.Text = Truncate(Brand.Name + "代理 - " + (on ? "在线" : "离线") + " - " + nodeTitle, 63);
                }
                if (Brand.LogoUrl != brandIconUrl)
                {
                    brandIconUrl = Brand.LogoUrl;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        Icon ic = Brand.FetchLogoIcon();
                        Ui(delegate { brandIcon = ic; RefreshTrayIcon(); });
                    });
                }
            }
            catch { }
        }

        private void RefreshTrayIcon()
        {
            try
            {
                if (tray == null) return;
                if (!string.IsNullOrEmpty(currentSessionId)) { tray.Icon = iconBusy; return; }
                bool on = client != null && client.IsOnline;
                if (helpPending && on) { tray.Icon = iconBusy; return; }
                if (on) tray.Icon = brandIcon != null ? brandIcon : iconOnline;
                else tray.Icon = iconOffline;
            }
            catch { }
        }

        public void SetHelpPending(bool pending, string detail)
        {
            Ui(delegate
            {
                helpPending = pending;
                if (pending)
                {
                    if (helpItem != null) helpItem.Text = Brand.HelpTitle + "（申请中）";
                }
                else
                {
                    if (helpItem != null) helpItem.Text = Brand.HelpTitle;
                }
                if (!string.IsNullOrEmpty(currentSessionId))
                {
                    if (statusItem != null) statusItem.Text = "状态：协助中";
                    if (tray != null) tray.Text = Truncate(Brand.Name + "代理 - 协助中 - " + nodeTitle, 63);
                    return;
                }
                bool on = client != null && client.IsOnline;
                string st;
                if (pending)
                {
                    string d = string.IsNullOrEmpty(detail) ? Brand.T("等待运维中心接入") : detail;
                    st = "申请中 · " + d;
                    if (tray != null) tray.Text = Truncate(Brand.Name + "代理 - 申请中 - " + nodeTitle, 63);
                }
                else
                {
                    st = on ? ("在线" + (directManaged ? " · " + Brand.Dept + "直管" : "")) : "离线";
                    if (tray != null) tray.Text = Truncate(Brand.Name + "代理 - " + (on ? "在线" : "离线") + " - " + nodeTitle, 63);
                }
                if (statusItem != null) statusItem.Text = "状态：" + st;
                RefreshTrayIcon();
            });
        }

        private void SyncCapabilities()
        {
            if (client == null || !client.IsOnline)
            {
                Balloon("当前离线", "需要先连接" + Brand.Dept + "服务器，才能同步能力包。", ToolTipIcon.Warning);
                return;
            }
            client.RequestCapabilitySync();
            Balloon("正在同步能力包", "已向" + Brand.Dept + "服务器请求最新能力包；如有待确认能力包会弹窗由您确认，未确认不会生效。", ToolTipIcon.Info);
        }

        private void ShowAbout()
        {
            Ui(delegate
            {
                using (AboutForm f = new AboutForm(cfg))
                {
                    f.ShowDialog();
                }
            });
        }

        private void ShowCapabilitiesInfo()
        {
            List<LocalCapability> list = CapabilityStore.ListAll();
            StringBuilder sb = new StringBuilder();
            if (list.Count == 0)
            {
                sb.Append("当前未接收任何能力包。\r\n\r\n管理员在管理后台下发后，托盘会弹出确认窗口；点击「接收并使用」后才会生效。\r\n也可右键托盘点「同步能力包」主动拉取。");
            }
            else
            {
                sb.Append("已接收并生效的能力包（" + list.Count + " 个）：\r\n\r\n");
                foreach (LocalCapability c in list)
                {
                    sb.Append("• " + c.Name + "（" + c.PackId + "）v" + c.Version + "\r\n  接收时间：" + c.AcceptedAt + "\r\n");
                }
                sb.Append("\r\n未接收、已拒绝或已被管理员撤销的能力包不会在本机生效。");
            }
            MessageBox.Show(sb.ToString(), Brand.Name + " - 已接收能力包", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public bool AskCapability(string packId, string name, string version, string author, string description, string specSummary)
        {
            bool result = false;
            try
            {
                invoker.Invoke(new Action(delegate
                {
                    string msg = Brand.Dept + " 管理后台请求向本机下发能力包（规则集）：\r\n\r\n"
                        + "名称：" + name + "\r\n"
                        + "ID：" + packId + "\r\n"
                        + "版本：v" + version + "\r\n"
                        + (string.IsNullOrEmpty(author) ? "" : "作者：" + author + "\r\n")
                        + (string.IsNullOrEmpty(description) ? "" : "说明：" + description + "\r\n")
                        + "\r\n包含规则：\r\n" + (string.IsNullOrEmpty(specSummary) ? "（无规则摘要）" : specSummary)
                        + "\r\n\r\n只有点击「接收并使用」后，该能力包才会在本机生效；点击「暂不接收」或关闭窗口则不会生效，也不会保存到本机。\r\n\r\n是否接收？";
                    using (ConfirmDialog f = new ConfirmDialog(Brand.Name + " - 能力包接收确认", msg, "接收并使用", "暂不接收", false))
                    {
                        result = (f.ShowDialog() == DialogResult.Yes);
                    }
                }));
            }
            catch { result = false; }
            return result;
        }

        private static string Truncate(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= n ? s : s.Substring(0, n);
        }

        internal static Icon MakeIcon(Color c)
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                Rectangle r = new Rectangle(1, 1, 30, 30);
                using (GraphicsPath path = ModernButton.RoundedPath(r, 7))
                using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(Math.Min(255, c.R + 28), Math.Min(255, c.G + 28), Math.Min(255, c.B + 28)), c, 90f))
                    g.FillPath(br, path);
                using (Pen p = new Pen(Color.FromArgb(235, 255, 255, 255), 2.6f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    g.DrawLines(p, new PointF[] { new PointF(6, 17), new PointF(11, 17), new PointF(14, 10), new PointF(18, 22), new PointF(21, 17), new PointF(26, 17) });
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private void Ui(Action a)
        {
            try
            {
                if (invoker.InvokeRequired) invoker.BeginInvoke(a);
                else a();
            }
            catch { }
        }

        public void SetStatus(bool online, string text)
        {
            Ui(delegate
            {
                string st = text;
                string tag = online ? "在线" : "离线";
                if (helpPending && online)
                {
                    st = "申请中" + (text.IndexOf("直管") >= 0 ? " · " + Brand.Dept + "直管" : "");
                    tag = "申请中";
                }
                statusItem.Text = "状态：" + st;
                tray.Text = Truncate(Brand.T("云枢桌面运维代理 - ") + tag + " - " + nodeTitle, 63);
                if (directItem != null) directItem.Enabled = online;
                RefreshTrayIcon();
            });
        }

        public void ApplyDirectManaged(bool enabled, bool notify)
        {
            Ui(delegate
            {
                bool changed = directManaged != enabled;
                directManaged = enabled;
                if (directItem != null) directItem.Checked = enabled;
                if (notify && changed)
                {
                    try
                    {
                        tray.ShowBalloonTip(4000, enabled ? Brand.T("运维中心直管模式已开启") : Brand.T("运维中心直管模式已关闭"),
                            enabled ? Brand.T("本机由运维中心直接管理：运维中心发起协助和敏感操作将不再弹窗确认，员工可随时在托盘菜单取消勾选。")
                                    : Brand.T("本机恢复为员工确认模式：运维中心发起协助和执行敏感操作时需要您确认。"),
                            ToolTipIcon.Info);
                    }
                    catch { }
                }
            });
        }

        private void ToggleDirectManaged()
        {
            bool target = !directManaged;
            if (!client.IsOnline)
            {
                Balloon("当前离线", Brand.T("需要先连接运维中心服务器，才能切换运维中心直管模式。"), ToolTipIcon.Warning);
                return;
            }
            if (target && MessageBox.Show(Brand.T("开启「运维中心直管（免确认）」后，运维中心发起协助和敏感操作将不再弹窗确认，本机将处于运维中心直接管理状态。\r\n\r\n确认开启吗？"), Brand.T("运维中心直管"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            client.SendDirectManaged(target);
        }

        public void SetBusy(bool busy, string sessionId)
        {
            Ui(delegate
            {
                currentSessionId = busy ? sessionId : "";
                disconnectItem.Enabled = busy;
                if (busy)
                {
                    statusItem.Text = "状态：协助中";
                    tray.Text = Truncate(Brand.T("云枢桌面运维代理 - 协助中 - ") + nodeTitle, 63);
                }
                else if (helpPending)
                {
                    statusItem.Text = "状态：申请中 · " + Brand.T("等待运维中心接入");
                    tray.Text = Truncate(Brand.T("云枢桌面运维代理 - 申请中 - ") + nodeTitle, 63);
                }
                else
                {
                    bool on = client != null && client.IsOnline;
                    statusItem.Text = "状态：" + (on ? ("在线" + (directManaged ? " · " + Brand.Dept + "直管" : "")) : "离线");
                    tray.Text = Truncate(Brand.T("云枢桌面运维代理 - ") + (on ? "在线" : "离线") + " - " + nodeTitle, 63);
                }
                RefreshTrayIcon();
            });
        }

        public void Balloon(string title, string text, ToolTipIcon icon)
        {
            Ui(delegate
            {
                try { tray.ShowBalloonTip(4000, title, text, icon); } catch { }
            });
        }

        public void RequestHelp()
        {
            if (helpForm != null)
            {
                try { helpForm.Activate(); helpForm.BringToFront(); } catch { }
                return;
            }
            if (client == null || !client.IsOnline)
            {
                Balloon(Brand.T("云枢桌面运维代理"), "当前离线，无法发送申请，请检查网络后稍后再试。", ToolTipIcon.Warning);
                return;
            }
            HelpFormConfig hf = HelpFormConfig.Fetch(cfg.ServerUrl);
            ApplyBrandLabels();
            using (HelpRequestForm form = new HelpRequestForm(hf))
            {
                helpForm = form;
                try
                {
                    if (form.ShowDialog() != DialogResult.OK) return;
                    client.SendHelpRequest(form.Description, form.ProblemType, form.ConsentGiven);
                    SetHelpPending(true, Brand.T("等待运维中心接入"));
                    Balloon("协助申请已提交（申请中）", "问题类型：" + form.ProblemType + Brand.T("\r\n当前状态：申请中，等待运维中心接入。运维中心会收到提醒并接入协助，请保持客户端在线。"), ToolTipIcon.Info);
                }
                finally { helpForm = null; }
            }
        }

        /// <summary>二次启动客户端时唤起已存在实例的员工申请窗口（同一 Windows 会话只允许一个客户端进程）。</summary>
        public void ActivateFromSecondInstance()
        {
            Ui(delegate { RequestHelp(); });
        }

        private void DisconnectSession()
        {
            if (!string.IsNullOrEmpty(currentSessionId)) client.EndSessionByEmployee(currentSessionId);
        }

        public void OnRemoteDesktopActive(string sessionId, bool active)
        {
            Ui(delegate
            {
                if (active)
                {
                    if (remoteBanner != null) { try { remoteBanner.Close(); } catch { } remoteBanner = null; }
                    remoteBanner = new RemoteBannerForm(nodeTitle, delegate { DisconnectSession(); });
                    remoteBanner.FormClosed += delegate { remoteBanner = null; };
                    remoteBanner.Show();
                    tray.Icon = iconBusy;
                    tray.ShowBalloonTip(5000, Brand.T("运维中心正在远程协助"), Brand.T("运维中心已打开您的桌面进行人工协助。屏幕顶部悬浮条可随时点击「断开协助」。"), ToolTipIcon.Info);
                }
                else
                {
                    if (remoteBanner != null) { try { remoteBanner.Close(); } catch { } remoteBanner = null; }
                    tray.Icon = string.IsNullOrEmpty(currentSessionId) ? (brandIcon != null ? brandIcon : iconOnline) : iconBusy;
                }
            });
        }

        public void ShowCaseResult(Dictionary<string, object> msg)
        {
            string problem = Helpers.DictStr(msg, "problem", "");
            string cause = Helpers.DictStr(msg, "cause", "");
            string solution = Helpers.DictStr(msg, "solution", "");
            string sender = Helpers.DictStr(msg, "sender", Brand.T("运维中心"));
            Ui(delegate
            {
                try
                {
                    using (CaseResultForm f = new CaseResultForm(sender, problem, cause, solution))
                    {
                        f.ShowDialog();
                    }
                }
                catch { }
            });
        }

        private void ShowInfo()
        {
            string msg = "节点 ID：" + cfg.NodeId + "\r\n"
                + "电脑名称：" + (string.IsNullOrEmpty(cfg.NodeName) ? Environment.MachineName : cfg.NodeName) + "\r\n"
                + "服务器：" + cfg.ServerUrl + "\r\n"
                + "主机名：" + Environment.MachineName + "\r\n"
                + "登录用户：" + Environment.UserDomainName + "\\" + Environment.UserName + "\r\n"
                + "本机 IP：" + Helpers.GetLocalIPv4() + "\r\n"
                + "当前状态：" + (client != null && client.IsOnline ? "在线" : "离线/重连中");
            MessageBox.Show(msg, Brand.T("云枢桌面运维代理"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public bool AskSession(string sid, string requester, string reason, int expiresIn)
        {
            bool result = false;
            try
            {
                invoker.Invoke(new Action(delegate
                {
                    string msg = (string.IsNullOrEmpty(requester) ? Brand.T("运维中心 AI") : requester)
                        + " 申请远程协助排查本机问题。\r\n\r\n原因：" + (string.IsNullOrEmpty(reason) ? "桌面运维排查" : reason)
                        + "\r\n\r\n允许后对方可在 " + Math.Max(1, expiresIn / 60) + " 分钟内执行白名单内的只读诊断/修复动作，并可在您同意后查看桌面、人工协助；您随时可在托盘中断开。\r\n\r\n是否允许本次协助？";
                    using (ConfirmDialog f = new ConfirmDialog(Brand.T("运维中心 AI 申请协助"), msg, "允许协助", "拒绝", true))
                    {
                        sessionDialog = f;
                        sessionDialogSid = sid ?? "";
                        try
                        {
                            result = (f.ShowDialog() == DialogResult.Yes);
                        }
                        finally
                        {
                            sessionDialog = null;
                            sessionDialogSid = "";
                        }
                    }
                }));
            }
            catch { result = false; }
            return result;
        }

        public void CloseSessionConfirm(string sid)
        {
            Ui(delegate
            {
                try
                {
                    if (sessionDialog != null && (string.IsNullOrEmpty(sid) || sessionDialogSid == sid))
                    {
                        sessionDialog.DialogResult = DialogResult.No;
                        sessionDialog.Close();
                    }
                }
                catch { }
            });
        }

        public void CloseAllConfirms()
        {
            Ui(delegate
            {
                try
                {
                    if (sessionDialog != null) { sessionDialog.DialogResult = DialogResult.No; sessionDialog.Close(); }
                    if (actionDialog != null) { actionDialog.DialogResult = DialogResult.No; actionDialog.Close(); }
                }
                catch { }
            });
        }

        public void OnDisconnected(string statusText)
        {
            Ui(delegate
            {
                try
                {
                    if (sessionDialog != null) { sessionDialog.DialogResult = DialogResult.No; sessionDialog.Close(); }
                    if (actionDialog != null) { actionDialog.DialogResult = DialogResult.No; actionDialog.Close(); }
                    if (remoteBanner != null) { try { remoteBanner.Close(); } catch { } remoteBanner = null; }
                }
                catch { }
                currentSessionId = "";
                if (disconnectItem != null) disconnectItem.Enabled = false;
                if (statusItem != null) statusItem.Text = "状态：" + statusText;
                if (tray != null)
                {
                    tray.Icon = iconOffline;
                    tray.Text = Truncate(Brand.Name + "代理 - " + statusText + " - " + nodeTitle, 63);
                }
            });
        }

        public bool AskAction(string action, string confirmText)
        {
            bool result = false;
            try
            {
                invoker.Invoke(new Action(delegate
                {
                    string msg = Brand.T("运维中心 AI 请求执行操作：\r\n\r\n") + (string.IsNullOrEmpty(confirmText) ? action : confirmText)
                        + "\r\n\r\n动作：" + action + "\r\n\r\n是否允许执行？";
                    using (ConfirmDialog f = new ConfirmDialog(Brand.T("运维中心 AI 请求执行操作"), msg, "允许执行", "拒绝", true))
                    {
                        actionDialog = f;
                        try
                        {
                            result = (f.ShowDialog() == DialogResult.Yes);
                        }
                        finally
                        {
                            actionDialog = null;
                        }
                    }
                }));
            }
            catch { result = false; }
            return result;
        }

        public void ExitForUpdate()
        {
            Ui(delegate { ExitApp(); });
        }

        private void ExitApp()
        {
            try { if (updateTimer != null) { updateTimer.Dispose(); updateTimer = null; } } catch { }
            try { if (client != null) client.Stop(); } catch { }
            try { tray.Visible = false; tray.Dispose(); } catch { }
            ExitThread();
        }
    }

    public class AgentClient
    {
        private AgentConfig cfg;
        private TrayApp tray;
        private ClientWebSocket ws;
        private SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource cts = new CancellationTokenSource();
        private volatile bool online = false;
        private bool authErrorShown = false;
        private readonly object askLock = new object();
        private readonly HashSet<string> pendingAskSessions = new HashSet<string>();
        private readonly object capOfferLock = new object();
        private readonly HashSet<string> pendingCapOffers = new HashSet<string>();
        private readonly SemaphoreSlim actionLock = new SemaphoreSlim(1, 1);
        private DateTime connectedAt = DateTime.MinValue;
        private volatile string rdSessionId = "";
        private volatile bool rdRunning = false;
        private Thread rdThread = null;

        public bool IsOnline { get { return online; } }

        public AgentClient(AgentConfig cfg, TrayApp tray)
        {
            this.cfg = cfg;
            this.tray = tray;
        }

        public void Start()
        {
            Task.Run((Func<Task>)RunLoop);
        }

        public void Stop()
        {
            try { cts.Cancel(); } catch { }
            try { if (ws != null) ws.Abort(); } catch { }
        }

        public void SendDirectManaged(bool enabled)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["type"] = "set_direct_managed";
            m["enabled"] = enabled;
            Task.Run((Func<Task>)(() => SendAsync(m, cts.Token)));
        }

        public void SendHelpRequest(string note, string problemType, bool consent)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["type"] = "help_request";
            m["problem_type"] = problemType ?? "";
            m["note"] = note ?? "";
            m["consent"] = consent;
            Task.Run((Func<Task>)(() => SendAsync(m, cts.Token)));
        }

        public void RequestCapabilitySync()
        {
            Task.Run(async delegate
            {
                try { await SendCapabilitySyncAsync(cts.Token); } catch { }
            });
        }

        private async Task SendCapabilitySyncAsync(CancellationToken ct)
        {
            if (ws == null || ws.State != WebSocketState.Open) return;
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["type"] = "capability_sync";
            m["accepted"] = CapabilityStore.AcceptedIds();
            await SendAsync(m, ct);
        }

        public void EndSessionByEmployee(string sessionId)
        {
            StopRemoteDesktop(sessionId, true);
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["type"] = "session_end_by_employee";
            m["session_id"] = sessionId;
            Task.Run((Func<Task>)(() => SendAsync(m, cts.Token)));
            tray.SetBusy(false, "");
            tray.Balloon("已断开协助", Brand.T("已断开本次运维中心协助和远程桌面连接。"), ToolTipIcon.Info);
        }

        private void StartRemoteDesktop(string sid, int fps, int maxWidth, int quality)
        {
            if (string.IsNullOrEmpty(sid)) return;
            StopRemoteDesktop("", false);
            rdSessionId = sid;
            rdRunning = true;
            Thread th = new Thread(delegate () { RemoteCaptureLoop(sid, fps, maxWidth, quality); });
            th.IsBackground = true;
            th.Name = "HkOpsRemoteDesktop";
            rdThread = th;
            th.Start();
            tray.OnRemoteDesktopActive(sid, true);
            SendRdStatus(sid, true);
        }

        private void StopRemoteDesktop(string sid, bool sendStatus)
        {
            string cur = rdSessionId;
            if (!string.IsNullOrEmpty(sid) && !string.IsNullOrEmpty(cur) && sid != cur) return;
            rdRunning = false;
            rdSessionId = "";
            if (!string.IsNullOrEmpty(cur))
            {
                tray.OnRemoteDesktopActive(cur, false);
                if (sendStatus) SendRdStatus(cur, false);
            }
        }

        private void SendRdStatus(string sid, bool active)
        {
            if (string.IsNullOrEmpty(sid)) return;
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["type"] = "rd_status";
            m["session_id"] = sid;
            m["active"] = active;
            Task.Run((Func<Task>)(() => SendAsync(m, cts.Token)));
        }

        private static void SaveJpeg(Image img, Stream stream, int quality)
        {
            ImageCodecInfo codec = null;
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.MimeType == "image/jpeg") { codec = c; break; }
            EncoderParameters eps = new EncoderParameters(1);
            eps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(20, Math.Min(90, quality)));
            if (codec != null) img.Save(stream, codec, eps);
            else img.Save(stream, ImageFormat.Jpeg);
        }

        private void RemoteCaptureLoop(string sid, int fps, int maxWidth, int quality)
        {
            try
            {
                Native.SetProcessDPIAware();
                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                fps = Math.Max(1, Math.Min(8, fps));
                if (maxWidth < 640 || maxWidth > 1920) maxWidth = 1280;
                if (quality < 25 || quality > 80) quality = 45;
                int delay = 1000 / fps;
                int seq = 0;
                using (Bitmap full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb))
                {
                    while (rdRunning && rdSessionId == sid && !cts.IsCancellationRequested)
                    {
                        try
                        {
                            using (Graphics g = Graphics.FromImage(full))
                            {
                                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                            }
                            int tw = bounds.Width, th = bounds.Height;
                            if (tw > maxWidth)
                            {
                                th = (int)Math.Round(th * (maxWidth / (double)tw));
                                tw = maxWidth;
                            }
                            using (Bitmap small = new Bitmap(tw, th, PixelFormat.Format24bppRgb))
                            using (Graphics g2 = Graphics.FromImage(small))
                            {
                                g2.InterpolationMode = InterpolationMode.Bilinear;
                                g2.DrawImage(full, 0, 0, tw, th);
                                using (MemoryStream ms = new MemoryStream())
                                {
                                    SaveJpeg(small, ms, quality);
                                    seq++;
                                    Dictionary<string, object> m = new Dictionary<string, object>();
                                    m["type"] = "rd_frame";
                                    m["session_id"] = sid;
                                    m["seq"] = seq;
                                    m["w"] = tw;
                                    m["h"] = th;
                                    m["jpeg"] = Convert.ToBase64String(ms.ToArray());
                                    try { SendAsync(m, cts.Token).Wait(1500); } catch { }
                                }
                            }
                        }
                        catch { }
                        try { Thread.Sleep(delay); } catch { break; }
                    }
                }
            }
            catch { }
            finally
            {
                if (rdSessionId == sid)
                {
                    rdSessionId = "";
                    rdRunning = false;
                    tray.OnRemoteDesktopActive(sid, false);
                }
            }
        }

        private void HandleRdInput(Dictionary<string, object> msg)
        {
            try
            {
                string sid = Helpers.DictStr(msg, "session_id", "");
                if (!rdRunning || string.IsNullOrEmpty(rdSessionId) || sid != rdSessionId) return;
                string kind = Helpers.DictStr(msg, "kind", "");
                if (kind == "mouse")
                {
                    string action = Helpers.DictStr(msg, "action", "");
                    double nx = 0, ny = 0;
                    try { nx = Convert.ToDouble(msg.ContainsKey("x") ? msg["x"] : 0); } catch { }
                    try { ny = Convert.ToDouble(msg.ContainsKey("y") ? msg["y"] : 0); } catch { }
                    if (nx < 0) nx = 0; if (nx > 1) nx = 1; if (ny < 0) ny = 0; if (ny > 1) ny = 1;
                    Rectangle b = Screen.PrimaryScreen.Bounds;
                    int px = b.Left + (int)Math.Round(nx * (b.Width - 1));
                    int py = b.Top + (int)Math.Round(ny * (b.Height - 1));
                    if (action == "wheel")
                    {
                        int delta = 0;
                        try { delta = Convert.ToInt32(msg.ContainsKey("delta") ? msg["delta"] : 0); } catch { }
                        if (delta > 10) delta = 10; if (delta < -10) delta = -10;
                        Native.SetCursorPos(px, py);
                        Native.mouse_event(0x0800, 0, 0, delta * 120, UIntPtr.Zero);
                        return;
                    }
                    Native.SetCursorPos(px, py);
                    uint flags = 0;
                    if (action == "left_down") flags = 0x0002;
                    else if (action == "left_up") flags = 0x0004;
                    else if (action == "right_down") flags = 0x0008;
                    else if (action == "right_up") flags = 0x0010;
                    if (flags != 0) Native.mouse_event(flags, 0, 0, 0, UIntPtr.Zero);
                }
                else if (kind == "key")
                {
                    string action = Helpers.DictStr(msg, "action", "");
                    int vk = 0;
                    try { vk = Convert.ToInt32(msg.ContainsKey("vk") ? msg["vk"] : 0); } catch { }
                    if (vk < 1 || vk > 255) return;
                    if (action == "down") Native.keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
                    else if (action == "up") Native.keybd_event((byte)vk, 0, 0x0002, UIntPtr.Zero);
                }
            }
            catch { }
        }

        private Dictionary<string, object> BuildInfo()
        {
            Dictionary<string, object> info = new Dictionary<string, object>();
            info["hostname"] = Environment.MachineName;
            info["user"] = Environment.UserName;
            info["domain"] = Environment.UserDomainName;
            info["os"] = Environment.OSVersion.VersionString;
            info["ip"] = Helpers.GetLocalIPv4();
            info["agent_version"] = Brand.Version;
            info["is_admin"] = Helpers.IsAdmin();
            return info;
        }

        private async Task RunLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    ws = new ClientWebSocket();
                    ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                    tray.SetStatus(false, "连接中...");
                    await ws.ConnectAsync(new Uri(cfg.ServerUrl), cts.Token);
                    Dictionary<string, object> hello = new Dictionary<string, object>();
                    hello["type"] = "hello";
                    hello["node_id"] = cfg.NodeId;
                    hello["token"] = cfg.Token;
                    hello["agent_version"] = Brand.Version;
                    hello["info"] = BuildInfo();
                    await SendAsync(hello, cts.Token);
                    connectedAt = DateTime.UtcNow;
                    Task heartbeat = Task.Run((Func<Task>)(() => HeartbeatLoop(cts.Token)));
                    await ReceiveLoop(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    tray.SetStatus(false, "离线/重连中");
                    if (!authErrorShown && ex.Message != null && ex.Message.IndexOf("401", StringComparison.Ordinal) >= 0)
                    {
                        authErrorShown = true;
                    }
                }
                finally
                {
                    online = false;
                    lock (askLock) { pendingAskSessions.Clear(); }
                    try { if (ws != null) { ws.Dispose(); ws = null; } } catch { }
                    tray.OnDisconnected("离线/重连中");
                }
                if (cts.IsCancellationRequested) break;
                try { await Task.Delay(5000, cts.Token); } catch { break; }
            }
        }

        private async Task HeartbeatLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && ws != null && ws.State == WebSocketState.Open)
            {
                try
                {
                    Dictionary<string, object> hb = new Dictionary<string, object>();
                    hb["type"] = "heartbeat";
                    hb["info"] = BuildInfo();
                    await SendAsync(hb, ct);
                }
                catch { break; }
                try { await Task.Delay(15000, ct); } catch { break; }
            }
        }

        private async Task SendAsync(Dictionary<string, object> obj, CancellationToken ct)
        {
            ClientWebSocket sock = ws;
            if (sock == null || sock.State != WebSocketState.Open) return;
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = int.MaxValue;
            string text = js.Serialize(obj);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            await sendLock.WaitAsync(ct);
            try
            {
                if (sock != ws || sock.State != WebSocketState.Open) return;
                await sock.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
            }
            finally
            {
                sendLock.Release();
            }
        }

        private async Task ReceiveLoop(CancellationToken ct)
        {
            byte[] buffer = new byte[8192];
            MemoryStream ms = new MemoryStream();
            while (!ct.IsCancellationRequested && ws != null && ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (res.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buffer, 0, res.Count);
                if (!res.EndOfMessage) continue;
                string text = Encoding.UTF8.GetString(ms.ToArray());
                ms.SetLength(0);
                try
                {
                    await HandleMessage(text, ct);
                }
                catch (Exception ex)
                {
                    tray.Balloon("处理消息出错", ex.Message, ToolTipIcon.Error);
                }
            }
        }

        private static Dictionary<string, object> JsonParse(string text)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 20 * 1024 * 1024;
            return js.Deserialize<Dictionary<string, object>>(text);
        }

        private async Task HandleMessage(string text, CancellationToken ct)
        {
            Dictionary<string, object> msg = JsonParse(text);
            string type = Helpers.DictStr(msg, "type", "");
            if (type == "hello_ok")
            {
                online = true;
                string nm = Helpers.DictStr(msg, "name", cfg.NodeName);
                if (!string.IsNullOrEmpty(nm)) cfg.NodeName = nm;
                bool dm = false;
                try { dm = msg.ContainsKey("direct_managed") && Convert.ToBoolean(msg["direct_managed"]); } catch { }
                object bobj;
                if (msg.TryGetValue("brand", out bobj) && bobj is Dictionary<string, object>)
                {
                    Brand.ApplyBrandDict((Dictionary<string, object>)bobj);
                    tray.ApplyBrandLabels();
                    Brand.SyncAutostart();
                }
                tray.ApplyDirectManaged(dm, false);
                bool hp = false;
                try { hp = msg.ContainsKey("help_pending") && Convert.ToBoolean(msg["help_pending"]); } catch { }
                tray.SetHelpPending(hp, hp ? Brand.T("等待运维中心接入") : "");
                tray.SetStatus(true, "在线" + (dm ? " · " + Brand.Dept + "直管" : ""));
                tray.Balloon(Brand.Name + "代理", "已连接" + Brand.Dept + "服务器，节点 " + cfg.NodeId + " 在线。", ToolTipIcon.Info);
                try { await SendCapabilitySyncAsync(ct); } catch { }
                return;
            }
            if (type == "brand_update")
            {
                object bobj;
                if (msg.TryGetValue("brand", out bobj) && bobj is Dictionary<string, object>)
                {
                    Brand.ApplyBrandDict((Dictionary<string, object>)bobj);
                    tray.ApplyBrandLabels();
                    Brand.SyncAutostart();
                }
                return;
            }
            if (type == "hello_err")
            {
                online = false;
                string err = Helpers.DictStr(msg, "error", "接入失败");
                if (!authErrorShown)
                {
                    authErrorShown = true;
                    tray.Balloon("接入失败", err + "，请检查节点 ID 和接入码。", ToolTipIcon.Error);
                }
                return;
            }
            if (type == "direct_managed_update" || type == "direct_managed_ack")
            {
                bool dm = false;
                try { dm = msg.ContainsKey("enabled") && Convert.ToBoolean(msg["enabled"]); } catch { }
                tray.ApplyDirectManaged(dm, true);
                tray.SetStatus(true, "在线" + (dm ? Brand.T(" · 运维中心直管") : ""));
                return;
            }
            if (type == "capability_offer")
            {
                ProcessCapabilityOffer(msg, ct);
                return;
            }
            if (type == "capability_revoke")
            {
                string revPackId = Helpers.DictStr(msg, "pack_id", "");
                if (!string.IsNullOrEmpty(revPackId))
                {
                    CapabilityStore.Remove(revPackId);
                    tray.ApplyBrandLabels();
                    tray.Balloon("能力包已撤销", Helpers.DictStr(msg, "reason", "管理员已撤销能力包：" + revPackId), ToolTipIcon.Info);
                }
                return;
            }
            if (type == "capability_decision_ack")
            {
                bool ackOk = false;
                try { ackOk = msg.ContainsKey("ok") && Convert.ToBoolean(msg["ok"]); } catch { }
                if (!ackOk)
                {
                    string packIdAck = Helpers.DictStr(msg, "pack_id", "");
                    tray.Balloon("能力包同步失败", Helpers.DictStr(msg, "error", "能力包确认未被服务端接受：" + packIdAck), ToolTipIcon.Warning);
                }
                return;
            }
            if (type == "session_request")
            {
                string sid = Helpers.DictStr(msg, "session_id", "");
                string requester = Helpers.DictStr(msg, "requester", Brand.T("运维中心 AI"));
                string reason = Helpers.DictStr(msg, "reason", "");
                int expSec = 300;
                try { expSec = Convert.ToInt32(msg.ContainsKey("expires_in") ? msg["expires_in"] : 300); } catch { }
                if (string.IsNullOrEmpty(sid)) return;
                // 关键：确认弹窗放到后台线程执行，绝不阻塞 WebSocket 接收循环（否则心跳/帧无法处理会掉线）
                lock (askLock)
                {
                    if (pendingAskSessions.Contains(sid)) return;
                    pendingAskSessions.Add(sid);
                }
                ClientWebSocket reqSock = ws;
                Task.Run(async delegate
                {
                    bool allow = false;
                    try
                    {
                        allow = tray.DirectManaged ? true : tray.AskSession(sid, requester, reason, expSec);
                        if (!allow && tray.DirectManaged)
                        {
                            // 弹窗期间被后台切换成直管，按直管放行
                            allow = true;
                        }
                        // 若连接已切换，不向新连接误发旧会话响应，等重连后服务端重发确认请求
                        if (reqSock == null || reqSock != ws) return;
                        Dictionary<string, object> r = new Dictionary<string, object>();
                        r["type"] = allow ? "session_accept" : "session_deny";
                        r["session_id"] = sid;
                        await SendAsync(r, ct);
                        if (!allow)
                        {
                            tray.Balloon("已拒绝协助", "已拒绝本次" + Brand.Dept + " AI 协助请求。", ToolTipIcon.Info);
                        }
                    }
                    catch { }
                    finally
                    {
                        lock (askLock) { pendingAskSessions.Remove(sid); }
                    }
                });
                return;
            }
            if (type == "session_started")
            {
                string sid = Helpers.DictStr(msg, "session_id", "");
                int expSec = 900;
                try { expSec = Convert.ToInt32(msg.ContainsKey("expires_in") ? msg["expires_in"] : 900); } catch { }
                tray.CloseSessionConfirm(sid);
                tray.SetBusy(true, sid);
                tray.Balloon(Brand.T("运维中心 AI 已接入"), Brand.T("运维中心 AI 已接入本次协助（约 ") + Math.Max(1, expSec / 60) + " 分钟），您可在托盘右键随时断开。", ToolTipIcon.Info);
                return;
            }
            if (type == "session_expired")
            {
                string sid = Helpers.DictStr(msg, "session_id", "");
                tray.CloseSessionConfirm(sid);
                if (!string.IsNullOrEmpty(tray.CurrentSessionId) && (string.IsNullOrEmpty(sid) || tray.CurrentSessionId == sid))
                {
                    StopRemoteDesktop(sid, false);
                    tray.SetBusy(false, "");
                }
                tray.Balloon("协助请求已失效", Helpers.DictStr(msg, "reason", "本次协助请求已超时，请重新申请。"), ToolTipIcon.Info);
                return;
            }
            if (type == "session_closed")
            {
                string sid = Helpers.DictStr(msg, "session_id", "");
                tray.CloseSessionConfirm(sid);
                StopRemoteDesktop(sid, false);
                tray.SetBusy(false, "");
                tray.Balloon("协助已结束", Helpers.DictStr(msg, "reason", Brand.T("运维中心 AI 已结束协助。")), ToolTipIcon.Info);
                return;
            }
            if (type == "case_result")
            {
                tray.ShowCaseResult(msg);
                return;
            }
            if (type == "rd_start")
            {
                string sid = Helpers.DictStr(msg, "session_id", "");
                if (sid != tray.CurrentSessionId)
                {
                    SendRdStatus(sid, false);
                }
                else
                {
                    int fps = 4; int maxWidth = 1280; int quality = 45;
                    try { if (msg.ContainsKey("fps")) fps = Convert.ToInt32(msg["fps"]); } catch { }
                    try { if (msg.ContainsKey("max_width")) maxWidth = Convert.ToInt32(msg["max_width"]); } catch { }
                    try { if (msg.ContainsKey("quality")) quality = Convert.ToInt32(msg["quality"]); } catch { }
                    StartRemoteDesktop(sid, fps, maxWidth, quality);
                }
                return;
            }
            if (type == "rd_stop")
            {
                StopRemoteDesktop(Helpers.DictStr(msg, "session_id", ""), true);
                return;
            }
            if (type == "rd_input")
            {
                HandleRdInput(msg);
                return;
            }
            if (type == "help_ack")
            {
                tray.SetHelpPending(true, Brand.T("已收到，等待运维中心接入"));
                tray.Balloon("协助申请已收到（申请中）", Helpers.DictStr(msg, "message", "请保持客户端在线"), ToolTipIcon.Info);
                return;
            }
            if (type == "help_resolved")
            {
                tray.SetHelpPending(false, "");
                tray.Balloon("协助申请已处理", Helpers.DictStr(msg, "message", Brand.T("运维中心已处理您的协助申请。")), ToolTipIcon.Info);
                return;
            }
            if (type == "action")
            {
                // 动作执行/确认走后台串行队列，避免阻塞 WebSocket 接收循环导致掉线
                Task.Run(async delegate
                {
                    await actionLock.WaitAsync();
                    try { await HandleAction(msg, ct); }
                    catch { }
                    finally { actionLock.Release(); }
                });
                return;
            }
        }

        private async Task SendCapabilityDecisionAsync(string packId, string version, bool accept, CancellationToken ct)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["type"] = "capability_decision";
            r["pack_id"] = packId ?? "";
            r["version"] = version ?? "";
            r["accept"] = accept;
            await SendAsync(r, ct);
        }

        private static string BuildCapabilitySummary(object specObj)
        {
            try
            {
                Dictionary<string, object> spec = specObj as Dictionary<string, object>;
                if (spec == null) return "";
                object rulesObj;
                if (!spec.TryGetValue("rules", out rulesObj)) return "";
                IEnumerable rules = rulesObj as IEnumerable;
                if (rules == null || rulesObj is string) return "";
                StringBuilder sb = new StringBuilder();
                int idx = 0;
                foreach (object ro in rules)
                {
                    Dictionary<string, object> rd = ro as Dictionary<string, object>;
                    if (rd == null) continue;
                    idx++;
                    string rname = Helpers.DictStr(rd, "name", Helpers.DictStr(rd, "id", "规则" + idx));
                    string rid = Helpers.DictStr(rd, "id", "");
                    List<string> steps = new List<string>();
                    object stepsObj;
                    if (rd.TryGetValue("steps", out stepsObj))
                    {
                        IEnumerable en = stepsObj as IEnumerable;
                        if (en != null && !(stepsObj is string))
                        {
                            foreach (object so in en)
                            {
                                Dictionary<string, object> sd = so as Dictionary<string, object>;
                                if (sd == null) continue;
                                string act = Helpers.DictStr(sd, "action", "");
                                string lab = Helpers.DictStr(sd, "label", "");
                                steps.Add(string.IsNullOrEmpty(lab) ? act : (lab + "(" + act + ")"));
                            }
                        }
                    }
                    sb.Append("• " + rname + " [" + rid + "]：" + string.Join(" → ", steps.ToArray()) + "\r\n");
                }
                return sb.ToString().TrimEnd();
            }
            catch { return ""; }
        }

        private void ProcessCapabilityOffer(Dictionary<string, object> msg, CancellationToken ct)
        {
            string packId = Helpers.DictStr(msg, "pack_id", "");
            string version = Helpers.DictStr(msg, "version", "");
            if (string.IsNullOrEmpty(packId) || string.IsNullOrEmpty(version)) return;
            if (CapabilityStore.IsAccepted(packId, version))
            {
                Task.Run(async delegate
                {
                    try { await SendCapabilityDecisionAsync(packId, version, true, ct); } catch { }
                });
                return;
            }
            string key = packId + "@" + version;
            lock (capOfferLock)
            {
                if (pendingCapOffers.Contains(key)) return;
                pendingCapOffers.Add(key);
            }
            string name = Helpers.DictStr(msg, "name", packId);
            string author = Helpers.DictStr(msg, "author", "");
            string description = Helpers.DictStr(msg, "description", "");
            object specObj = msg.ContainsKey("spec") ? msg["spec"] : null;
            string specJson = "{}";
            string summary = "";
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                js.MaxJsonLength = 10 * 1024 * 1024;
                specJson = js.Serialize(specObj);
                summary = BuildCapabilitySummary(specObj);
            }
            catch { }
            ClientWebSocket reqSock = ws;
            Task.Run(async delegate
            {
                bool accept = false;
                try
                {
                    accept = tray.AskCapability(packId, name, version, author, description, summary);
                    if (accept)
                    {
                        CapabilityStore.Accept(packId, version, name, specJson);
                        tray.ApplyBrandLabels();
                    }
                    if (reqSock == null || reqSock != ws)
                    {
                        // 连接已切换：本地已接收的包会在重连后的 capability_sync 中自动与服务端对齐
                        if (accept) tray.Balloon("能力包已在本机接收", name + " v" + version + " 将在重新连接服务器后同步生效。", ToolTipIcon.Info);
                        return;
                    }
                    await SendCapabilityDecisionAsync(packId, version, accept, ct);
                    if (accept) tray.Balloon("能力包已接收并生效", name + " v" + version + " 已在本机生效，管理后台 AI 现在可以使用其中的规则。", ToolTipIcon.Info);
                    else tray.Balloon("已暂不接收能力包", name + " v" + version + " 未在本机生效；如需启用，请在管理后台重新下发或托盘「同步能力包」后确认。", ToolTipIcon.Info);
                }
                catch { }
                finally
                {
                    lock (capOfferLock) { pendingCapOffers.Remove(key); }
                }
            });
        }

        private async Task HandleCapabilityAction(Dictionary<string, object> msg, CancellationToken ct)
        {
            string actionId = Helpers.DictStr(msg, "action_id", "");
            string sessionId = Helpers.DictStr(msg, "session_id", "");
            string packId = Helpers.DictStr(msg, "capability_id", "");
            string packVersion = Helpers.DictStr(msg, "pack_version", "");
            string ruleId = Helpers.DictStr(msg, "rule_id", "");
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["type"] = "action_result";
            result["action_id"] = actionId;
            result["session_id"] = sessionId;
            LocalCapabilityRule rule = CapabilityStore.FindRule(packId, packVersion, ruleId);
            if (rule == null || rule.Steps.Count == 0)
            {
                result["ok"] = false;
                result["denied"] = true;
                result["error"] = "本机未接收该能力包或版本/规则不一致（" + packId + " v" + packVersion + " / " + ruleId + "），拒绝执行";
                await SendAsync(result, ct);
                return;
            }
            bool needConfirm = rule.RequiresConfirm;
            try
            {
                if (msg.ContainsKey("requires_confirm") && msg["requires_confirm"] != null && Convert.ToBoolean(msg["requires_confirm"])) needConfirm = true;
            }
            catch { }
            if (needConfirm && tray.DirectManaged) result["direct_managed_auto_approved"] = true;
            List<string> labels = new List<string>();
            foreach (LocalCapabilityStep s in rule.Steps) labels.Add(string.IsNullOrEmpty(s.Label) ? s.Action : s.Label);
            string confirmText = "执行能力包「" + rule.PackName + "」规则「" + rule.Name + "」：" + string.Join(" → ", labels.ToArray());
            if (needConfirm && !tray.DirectManaged && !tray.AskAction("capability", confirmText))
            {
                result["ok"] = false;
                result["denied"] = true;
                result["error"] = "员工拒绝执行";
                await SendAsync(result, ct);
                return;
            }
            Stopwatch sw = Stopwatch.StartNew();
            List<Dictionary<string, object>> stepResults = new List<Dictionary<string, object>>();
            StringBuilder aggOut = new StringBuilder();
            StringBuilder aggErr = new StringBuilder();
            bool allOk = true;
            string firstErr = "";
            foreach (LocalCapabilityStep step in rule.Steps)
            {
                Dictionary<string, object> sr = new Dictionary<string, object>();
                sr["action"] = step.Action;
                sr["label"] = step.Label;
                try
                {
                    string so = "";
                    string se = "";
                    object d = DoAction(step.Action, step.Params, out so, out se);
                    sr["ok"] = true;
                    sr["data"] = d;
                    if (!string.IsNullOrEmpty(so))
                    {
                        sr["stdout"] = so;
                        aggOut.AppendLine("[" + (string.IsNullOrEmpty(step.Label) ? step.Action : step.Label) + "] " + so);
                    }
                    if (!string.IsNullOrEmpty(se)) aggErr.AppendLine("[" + step.Action + "] " + se);
                }
                catch (Exception ex)
                {
                    sr["ok"] = false;
                    sr["error"] = ex.Message;
                    allOk = false;
                    if (string.IsNullOrEmpty(firstErr)) firstErr = (string.IsNullOrEmpty(step.Label) ? step.Action : step.Label) + "：" + ex.Message;
                    if (!step.ContinueOnError)
                    {
                        stepResults.Add(sr);
                        break;
                    }
                }
                stepResults.Add(sr);
            }
            Dictionary<string, object> data = new Dictionary<string, object>();
            data["capability_id"] = packId;
            data["capability_name"] = rule.PackName;
            data["pack_version"] = packVersion;
            data["rule_id"] = ruleId;
            data["rule_name"] = rule.Name;
            data["steps"] = stepResults;
            result["ok"] = allOk;
            if (!allOk) result["error"] = string.IsNullOrEmpty(firstErr) ? "能力包规则执行失败" : firstErr;
            result["stdout"] = aggOut.ToString();
            result["stderr"] = aggErr.ToString();
            result["data"] = data;
            result["duration_ms"] = (int)sw.ElapsedMilliseconds;
            await SendAsync(result, ct);
        }

        private async Task HandleAction(Dictionary<string, object> msg, CancellationToken ct)
        {
            string actionId = Helpers.DictStr(msg, "action_id", "");
            string sessionId = Helpers.DictStr(msg, "session_id", "");
            string action = Helpers.DictStr(msg, "action", "");
            if (action == "capability")
            {
                await HandleCapabilityAction(msg, ct);
                return;
            }
            bool needConfirm = false;
            try { needConfirm = msg.ContainsKey("requires_confirm") && Convert.ToBoolean(msg["requires_confirm"]); } catch { }
            string confirmText = Helpers.DictStr(msg, "confirm_text", action);
            Dictionary<string, object> parameters = Helpers.ToDict(msg.ContainsKey("params") ? msg["params"] : null);

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["type"] = "action_result";
            result["action_id"] = actionId;
            result["session_id"] = sessionId;
            if (needConfirm && tray.DirectManaged) result["direct_managed_auto_approved"] = true;

            if (needConfirm && !tray.DirectManaged && !tray.AskAction(action, confirmText))
            {
                result["ok"] = false;
                result["denied"] = true;
                result["error"] = "员工拒绝执行";
                await SendAsync(result, ct);
                return;
            }
            Stopwatch sw = Stopwatch.StartNew();
            string stdout = "";
            string stderr = "";
            try
            {
                object data = DoAction(action, parameters, out stdout, out stderr);
                result["ok"] = true;
                result["data"] = data;
                result["stdout"] = stdout;
                result["stderr"] = stderr;
                result["duration_ms"] = (int)sw.ElapsedMilliseconds;
            }
            catch (Exception ex)
            {
                result["ok"] = false;
                result["error"] = ex.Message;
                result["stdout"] = stdout;
                result["stderr"] = stderr;
                result["duration_ms"] = (int)sw.ElapsedMilliseconds;
            }
            await SendAsync(result, ct);
        }

        private object DoAction(string action, Dictionary<string, object> p, out string stdout, out string stderr)
        {
            stdout = "";
            stderr = "";
            switch (action)
            {
                case "sys_info": return ActionSysInfo();
                case "net_diag": return ActionNetDiag(p);
                case "port_test": return ActionPortTest(p);
                case "installed_apps": return ActionInstalledApps();
                case "dns_flush": return ActionDnsFlush(out stdout, out stderr);
                case "dns_set_dhcp": return ActionDnsSet(false, p, out stdout, out stderr);
                case "dns_set_company": return ActionDnsSet(true, p, out stdout, out stderr);
                default: throw new Exception("不支持的动作：" + action);
            }
        }

        private object ActionSysInfo()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["hostname"] = Environment.MachineName;
            d["user"] = Environment.UserName;
            d["domain"] = Environment.UserDomainName;
            d["os"] = Environment.OSVersion.VersionString;
            d["is_64bit_os"] = Environment.Is64BitOperatingSystem;
            d["is_64bit_process"] = Environment.Is64BitProcess;
            d["is_admin"] = Helpers.IsAdmin();
            d["ips"] = Helpers.GetLocalIPv4().Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            d["agent_version"] = Brand.Version;
            return d;
        }

        private object ActionNetDiag(Dictionary<string, object> p)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            List<Dictionary<string, object>> ifaces = new List<Dictionary<string, object>>();
            List<IPAddress> gateways = new List<IPAddress>();
            List<string> dnsList = new List<string>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    Dictionary<string, object> it = new Dictionary<string, object>();
                    it["name"] = ni.Name;
                    it["description"] = ni.Description;
                    it["type"] = ni.NetworkInterfaceType.ToString();
                    List<string> ips = new List<string>();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) ips.Add(ua.Address.ToString());
                    }
                    List<string> gws = new List<string>();
                    foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                    {
                        if (gw.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            gws.Add(gw.Address.ToString());
                            gateways.Add(gw.Address);
                        }
                    }
                    List<string> dns = new List<string>();
                    foreach (IPAddress a in props.DnsAddresses)
                    {
                        dns.Add(a.ToString());
                        if (a.AddressFamily == AddressFamily.InterNetwork) dnsList.Add(a.ToString());
                    }
                    it["ipv4"] = ips;
                    it["gateways"] = gws;
                    it["dns"] = dns;
                    ifaces.Add(it);
                }
            }
            catch (Exception ex) { result["interfaces_error"] = ex.Message; }
            result["interfaces"] = ifaces;

            // 域名解析测试
            List<string> domains = new List<string>();
            object domObj;
            if (p != null && p.TryGetValue("domains", out domObj) && domObj != null)
            {
                IEnumerable en = domObj as IEnumerable;
                if (en != null && !(domObj is string))
                {
                    foreach (object o in en) if (o != null) domains.Add(Convert.ToString(o));
                }
            }
            // 未指定域名时不硬编码任何客户域名，由服务端按部署配置下发测试域名
            List<Dictionary<string, object>> dnsTests = new List<Dictionary<string, object>>();
            foreach (string domain in domains)
            {
                Dictionary<string, object> t = new Dictionary<string, object>();
                t["domain"] = domain;
                Stopwatch sw = Stopwatch.StartNew();
                try
                {
                    IPAddress[] addrs = Dns.GetHostAddresses(domain);
                    List<string> ips = new List<string>();
                    foreach (IPAddress a in addrs) if (a.AddressFamily == AddressFamily.InterNetwork) ips.Add(a.ToString());
                    t["ok"] = ips.Count > 0;
                    t["ips"] = ips;
                    if (ips.Count == 0) t["error"] = "仅解析到 IPv6 或无地址";
                }
                catch (Exception ex)
                {
                    t["ok"] = false;
                    t["error"] = ex.Message;
                }
                t["ms"] = (int)sw.ElapsedMilliseconds;
                dnsTests.Add(t);
            }
            result["dns_tests"] = dnsTests;

            // 网关/ DNS 服务器可达性
            List<Dictionary<string, object>> pings = new List<Dictionary<string, object>>();
            List<IPAddress> pingTargets = new List<IPAddress>();
            if (gateways.Count > 0) pingTargets.Add(gateways[0]);
            foreach (string ds in dnsList) { IPAddress ip; if (IPAddress.TryParse(ds, out ip) && !pingTargets.Contains(ip)) pingTargets.Add(ip); }
            foreach (IPAddress ip in pingTargets)
            {
                Dictionary<string, object> pr = new Dictionary<string, object>();
                pr["target"] = ip.ToString();
                try
                {
                    Ping ping = new Ping();
                    PingReply reply = ping.Send(ip, 1500);
                    pr["ok"] = reply.Status == IPStatus.Success;
                    pr["status"] = reply.Status.ToString();
                    pr["ms"] = reply.RoundtripTime;
                }
                catch (Exception ex) { pr["ok"] = false; pr["error"] = ex.Message; }
                pings.Add(pr);
            }
            result["pings"] = pings;

            // 控制面连接测试
            try
            {
                Uri u = new Uri(cfg.ServerUrl);
                int port = u.Port;
                Dictionary<string, object> cp = PortTest(u.Host, port, 2500);
                result["control_plane"] = cp;
            }
            catch (Exception ex)
            {
                Dictionary<string, object> cp = new Dictionary<string, object>();
                cp["ok"] = false; cp["error"] = ex.Message;
                result["control_plane"] = cp;
            }

            // hosts
            try
            {
                string hostsPath = Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows", "System32\\drivers\\etc\\hosts");
                List<string> lines = new List<string>();
                if (File.Exists(hostsPath))
                {
                    foreach (string line in File.ReadAllLines(hostsPath))
                    {
                        string tr = line.Trim();
                        if (tr.Length == 0 || tr.StartsWith("#")) continue;
                        lines.Add(tr);
                        if (lines.Count >= 50) break;
                    }
                }
                result["hosts_entries"] = lines;
            }
            catch (Exception ex) { result["hosts_error"] = ex.Message; }

            // 代理配置
            Dictionary<string, object> proxy = new Dictionary<string, object>();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings"))
                {
                    if (k != null)
                    {
                        proxy["proxy_enable"] = k.GetValue("ProxyEnable");
                        proxy["proxy_server"] = k.GetValue("ProxyServer");
                        proxy["auto_config_url"] = k.GetValue("AutoConfigURL");
                    }
                }
            }
            catch (Exception ex) { proxy["error"] = ex.Message; }
            proxy["http_proxy"] = Environment.GetEnvironmentVariable("HTTP_PROXY") ?? "";
            proxy["https_proxy"] = Environment.GetEnvironmentVariable("HTTPS_PROXY") ?? "";
            result["proxy"] = proxy;
            return result;
        }

        private object ActionPortTest(Dictionary<string, object> p)
        {
            string host = Helpers.DictStr(p, "host", "");
            int port = 0;
            try { port = Convert.ToInt32(p.ContainsKey("port") ? p["port"] : 0); } catch { port = 0; }
            int timeout = 2500;
            try { if (p.ContainsKey("timeout_ms")) timeout = Convert.ToInt32(p["timeout_ms"]); } catch { }
            if (host.Length == 0 || !Regex.IsMatch(host, "^[A-Za-z0-9][A-Za-z0-9_.\\-:]+$")) throw new Exception("host 参数不合法");
            if (port < 1 || port > 65535) throw new Exception("port 参数不合法");
            if (timeout < 500) timeout = 500;
            if (timeout > 5000) timeout = 5000;
            return PortTest(host, port, timeout);
        }

        private Dictionary<string, object> PortTest(string host, int port, int timeoutMs)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["host"] = host;
            r["port"] = port;
            Stopwatch sw = Stopwatch.StartNew();
            TcpClient client = new TcpClient();
            try
            {
                IAsyncResult ar = client.BeginConnect(host, port, null, null);
                bool okWait = ar.AsyncWaitHandle.WaitOne(timeoutMs, false);
                if (!okWait)
                {
                    r["ok"] = false;
                    r["error"] = "连接超时(" + timeoutMs + "ms)";
                    r["ms"] = (int)sw.ElapsedMilliseconds;
                    return r;
                }
                client.EndConnect(ar);
                r["ok"] = true;
                r["ms"] = (int)sw.ElapsedMilliseconds;
            }
            catch (Exception ex)
            {
                r["ok"] = false;
                r["error"] = ex.Message;
                r["ms"] = (int)sw.ElapsedMilliseconds;
            }
            finally
            {
                try { client.Close(); } catch { }
            }
            return r;
        }

        private object ActionInstalledApps()
        {
            List<Dictionary<string, object>> apps = new List<Dictionary<string, object>>();
            HashSet<string> seen = new HashSet<string>();
            CollectApps(RegistryHive.LocalMachine, RegistryView.Registry64, apps, seen);
            CollectApps(RegistryHive.LocalMachine, RegistryView.Registry32, apps, seen);
            CollectApps(RegistryHive.CurrentUser, RegistryView.Default, apps, seen);
            apps = apps.OrderBy(delegate(Dictionary<string, object> d) { return Convert.ToString(d["name"]); }).ToList();
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["count"] = apps.Count;
            result["apps"] = apps;
            return result;
        }

        private void CollectApps(RegistryHive hive, RegistryView view, List<Dictionary<string, object>> apps, HashSet<string> seen)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey uninstall = baseKey.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall"))
                {
                    if (uninstall == null) return;
                    foreach (string sub in uninstall.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey k = uninstall.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                string name = Convert.ToString(k.GetValue("DisplayName") ?? "").Trim();
                                if (name.Length == 0) continue;
                                string ver = Convert.ToString(k.GetValue("DisplayVersion") ?? "").Trim();
                                string pub = Convert.ToString(k.GetValue("Publisher") ?? "").Trim();
                                string key = name.ToLowerInvariant() + "|" + ver;
                                if (seen.Contains(key)) continue;
                                seen.Add(key);
                                Dictionary<string, object> d = new Dictionary<string, object>();
                                d["name"] = name;
                                d["version"] = ver;
                                d["publisher"] = pub;
                                apps.Add(d);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private object ActionDnsFlush(out string stdout, out string stderr)
        {
            string ps = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; Clear-DnsClientCache -ErrorAction Stop; Write-Output 'DNS cache flushed'";
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(ps));
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell\\v1.0\\powershell.exe");
            psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + b64;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            stdout = ""; stderr = "";
            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.Start();
                stdout = proc.StandardOutput.ReadToEnd();
                stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(15000))
                {
                    try { proc.Kill(); } catch { }
                    throw new Exception("刷新 DNS 缓存超时");
                }
                if (proc.ExitCode != 0) throw new Exception("刷新 DNS 缓存失败：" + (stderr + stdout).Trim());
            }
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["output"] = stdout.Trim();
            return d;
        }

        private object ActionDnsSet(bool company, Dictionary<string, object> p, out string stdout, out string stderr)
        {
            stdout = "";
            stderr = "";
            List<string> servers = new List<string>();
            if (company)
            {
                object sObj;
                if (p != null && p.TryGetValue("servers", out sObj) && sObj != null)
                {
                    IEnumerable en = sObj as IEnumerable;
                    if (en != null && !(sObj is string))
                    {
                        foreach (object o in en)
                        {
                            IPAddress ip;
                            if (o != null && IPAddress.TryParse(Convert.ToString(o), out ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                                servers.Add(ip.ToString());
                        }
                    }
                }
                if (servers.Count == 0) throw new Exception("未提供有效的公司 DNS 地址");
            }
            string mode = company ? "static" : "dhcp";
            string serversCsv = string.Join(",", servers.ToArray());
            if (!Helpers.IsAdmin())
            {
                string resultPath = Path.Combine(Path.GetTempPath(), "deskops_dns_" + Guid.NewGuid().ToString("N") + ".txt");
                string argCsv = serversCsv.Length == 0 ? "-" : serversCsv;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Application.ExecutablePath;
                psi.Arguments = "--elevate-dns " + mode + " " + argCsv + " \"" + resultPath + "\"";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                try
                {
                    using (Process proc = Process.Start(psi))
                    {
                        if (proc == null) throw new Exception("未能启动管理员授权进程");
                        if (!proc.WaitForExit(90000))
                        {
                            try { proc.Kill(); } catch { }
                            throw new Exception("等待管理员授权/执行超时");
                        }
                    }
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch { }
                    throw new Exception("未获得管理员授权（UAC 已取消或拒绝），无法修改 DNS：" + ex.Message);
                }
                try
                {
                    stdout = File.Exists(resultPath) ? File.ReadAllText(resultPath, Encoding.UTF8).Trim() : "";
                }
                catch { stdout = ""; }
                try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch { }
                Dictionary<string, object> de = new Dictionary<string, object>();
                de["mode"] = mode;
                de["servers"] = servers;
                de["output"] = stdout;
                de["elevated"] = true;
                if (stdout.IndexOf("OK ", StringComparison.Ordinal) != 0)
                {
                    throw new Exception("修改 DNS 失败：" + (stdout.Length > 0 ? stdout : "管理员授权进程未返回结果"));
                }
                return de;
            }
            int code = DnsTools.RunScript(mode, serversCsv, out stdout, out stderr);
            if (code != 0) throw new Exception("修改 DNS 失败：" + (stderr + stdout).Trim());
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["mode"] = mode;
            d["servers"] = servers;
            d["output"] = stdout.Trim();
            return d;
        }

        private string RunProcess(string fileName, string args, int timeoutMs, Encoding outputEncoding, out string stderr, out int exitCode)
        {
            stderr = "";
            exitCode = -1;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = args;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            if (outputEncoding != null)
            {
                psi.StandardOutputEncoding = outputEncoding;
                psi.StandardErrorEncoding = outputEncoding;
            }
            using (Process proc = new Process())
            {
                proc.StartInfo = psi;
                proc.Start();
                string outText = proc.StandardOutput.ReadToEnd();
                stderr = proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(); } catch { }
                    throw new Exception(fileName + " 执行超时");
                }
                exitCode = proc.ExitCode;
                return outText;
            }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppBootstrap.Load();
            if (args != null && args.Length >= 4 && args[0] == "--elevate-dns")
            {
                string mode = args[1];
                string csv = args[2] == "-" ? "" : args[2];
                string resultPath = args[3];
                string outText = "";
                string errText = "";
                try
                {
                    int code = DnsTools.RunScript(mode, csv, out outText, out errText);
                    string content = code == 0 ? outText : ((errText + " " + outText).Trim());
                    File.WriteAllText(resultPath, content, Encoding.UTF8);
                    return code;
                }
                catch (Exception ex)
                {
                    try { File.WriteAllText(resultPath, ex.Message, Encoding.UTF8); } catch { }
                    return 1;
                }
            }
            if (args != null && args.Length > 0 && args[0] == "--enroll")
            {
                if (args.Length < 4)
                {
                    Console.WriteLine("用法: DeskOpsAgent.exe --enroll <ws_url> <node_id> <token> [node_name]");
                    return 2;
                }
                AgentConfig cfg = new AgentConfig();
                cfg.ServerUrl = args[1];
                cfg.NodeId = args[2];
                cfg.Token = args[3];
                cfg.NodeName = args.Length > 4 ? args[4] : Environment.MachineName;
                AgentConfig.Save(cfg);
                Console.WriteLine("enrolled node=" + cfg.NodeId);
                return 0;
            }
            if (args != null && args.Length > 0 && args[0] == "--print-config")
            {
                AgentConfig cfg = AgentConfig.Load();
                if (cfg == null) { Console.WriteLine("not enrolled"); return 1; }
                Console.WriteLine("server=" + cfg.ServerUrl);
                Console.WriteLine("node_id=" + cfg.NodeId);
                Console.WriteLine("node_name=" + cfg.NodeName);
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Native.SetProcessDPIAware();

            // 单实例保护：同一 Windows 会话只允许一个员工端进程（--elevate-dns / --enroll / --print-config 辅助模式不受限）。
            const string mutexName = @"Local\DeskOpsAgent_SingleInstance_v1";
            const string activateEventName = @"Local\DeskOpsAgent_Activate_v1";
            bool createdNew;
            Mutex singleInstance = new Mutex(true, mutexName, out createdNew);
            if (!createdNew)
            {
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    try
                    {
                        using (EventWaitHandle ev = EventWaitHandle.OpenExisting(activateEventName))
                        {
                            ev.Set();
                            break;
                        }
                    }
                    catch { Thread.Sleep(80); }
                }
                try { singleInstance.Dispose(); } catch { }
                return 0;
            }

            EventWaitHandle activateEvent = null;
            try
            {
                AgentConfig config = AgentConfig.Load();
                if (config == null)
                {
                    using (SetupForm sf = new SetupForm())
                    {
                        if (sf.ShowDialog() != DialogResult.OK) return 0;
                    }
                    config = AgentConfig.Load();
                    if (config == null) return 1;
                }
                TrayApp trayApp = new TrayApp(config);
                activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, activateEventName);
                Thread listener = new Thread(delegate()
                {
                    while (true)
                    {
                        try
                        {
                            if (!activateEvent.WaitOne(500)) continue;
                            try { trayApp.ActivateFromSecondInstance(); } catch { }
                        }
                        catch (ObjectDisposedException) { break; }
                        catch { Thread.Sleep(150); }
                    }
                });
                listener.IsBackground = true;
                listener.Start();
                Application.Run(trayApp);
            }
            finally
            {
                if (activateEvent != null)
                {
                    try { activateEvent.Set(); } catch { }
                    try { activateEvent.Dispose(); } catch { }
                }
                try { singleInstance.ReleaseMutex(); } catch { }
                try { singleInstance.Dispose(); } catch { }
            }
            return 0;
        }
    }
}
