// DeskOps (云枢桌面运维)
// Copyright (c) 2026 xrfish. All rights reserved.
// Licensed under the MIT License. The copyright notice and this permission notice must be retained.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeskOpsAdmin
{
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
        public static string Version = "0.8.0";

        public static void ApplyBrandDict(Dictionary<string, object> b)
        {
            if (b == null) return;
            Name = Str(b, "name", Name);
            ShortName = Str(b, "short_name", ShortName);
            Company = Str(b, "company_name", Company);
            Dept = Str(b, "support_dept", Dept);
            PrimaryColor = Str(b, "primary_color", PrimaryColor);
            LogoUrl = Str(b, "logo_url", LogoUrl);
            Footer = Str(b, "footer", Footer);
            CopyHelpTemplate = Str(b, "copy_help_text", CopyHelpTemplate);
            object v;
            if (b.TryGetValue("admin_autostart", out v) && v != null) { try { AdminAutostart = Convert.ToBoolean(v); } catch { } }
            if (b.TryGetValue("agent_autostart", out v) && v != null) { try { AgentAutostart = Convert.ToBoolean(v); } catch { } }
        }

        public static string T(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Replace("云枢桌面运维", Name).Replace("运维中心", Dept).Replace("云枢", ShortName);
        }

        public static string BuildHelpText(string nodeId)
        {
            string tpl = string.IsNullOrEmpty(CopyHelpTemplate) ? "请通过{brand_name} MCP 查看节点 ID：{node_id} 的远程协助申请并接入协助。" : CopyHelpTemplate;
            return tpl.Replace("{brand_name}", Name).Replace("{support_dept}", Dept).Replace("{node_id}", nodeId ?? "");
        }

        public static Icon FetchLogoIcon()
        {
            try
            {
                if (string.IsNullOrEmpty(LogoUrl)) return null;
                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "DeskOpsAdmin/" + Version);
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

        private static string Str(Dictionary<string, object> b, string k, string def)
        {
            object v;
            if (b != null && b.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return def;
        }
    }

    public static class AppBootstrap
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("DSKBOOT1");
        public static Dictionary<string, object> Data;
        public static string ServerBase = "";
        public static string ServerUrl = "";
        public static bool Loaded = false;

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
                    int blobLen = BitConverter.ToInt32(tail, 0);
                    if (blobLen <= 0 || blobLen > 512000 || len < 16L + blobLen) return;
                    fs.Seek(-(16L + blobLen), SeekOrigin.End);
                    byte[] blob = new byte[blobLen];
                    int got = 0;
                    while (got < blobLen) { int n = fs.Read(blob, got, blobLen - got); if (n <= 0) break; got += n; }
                    if (got < blobLen) return;
                    Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(blob));
                    if (d == null) return;
                    Data = d;
                    ServerBase = AdminConfig.Str(d, "server_base", "");
                    ServerUrl = AdminConfig.Str(d, "server_url", "");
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

    public class AdminConfig
    {
        public string ServerBase = "http://127.0.0.1:8095";
        public string Username = "admin";
        public string Password = "";
        public bool RememberPassword = true;
        public int PollSeconds = 2;
        public int RepeatMinutes = 5;
        public bool SoundEnabled = true;
        public bool PopupEnabled = true;
        public bool MinimizeToTray = true;
        public bool AutoStart = true;

        private static string DirPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAdmin"); }
        }
        private static string LegacyFilePath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LegacyOpsAdmin"), "config.dat"); }
        }
        private static string FilePath { get { return Path.Combine(DirPath, "config.dat"); } }

        public static AdminConfig Load()
        {
            try
            {
                string file = FilePath;
                bool legacy = false;
                if (!File.Exists(file))
                {
                    if (File.Exists(LegacyFilePath)) { file = LegacyFilePath; legacy = true; }
                    else
                    {
                        AdminConfig fresh = new AdminConfig();
                        if (!string.IsNullOrEmpty(AppBootstrap.ServerBase)) fresh.ServerBase = AppBootstrap.ServerBase;
                        return fresh;
                    }
                }
                string b64 = File.ReadAllText(file, Encoding.UTF8).Trim();
                byte[] raw = ProtectedData.Unprotect(Convert.FromBase64String(b64), null, DataProtectionScope.CurrentUser);
                Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(raw));
                AdminConfig c = new AdminConfig();
                c.ServerBase = Str(d, "server_base", c.ServerBase).TrimEnd('/');
                if (string.IsNullOrEmpty(c.ServerBase) && !string.IsNullOrEmpty(AppBootstrap.ServerBase)) c.ServerBase = AppBootstrap.ServerBase;
                c.Username = Str(d, "username", c.Username);
                c.Password = Str(d, "password", "");
                c.RememberPassword = Bool(d, "remember_password", true);
                c.PollSeconds = Math.Max(1, Math.Min(60, Int(d, "poll_seconds", 2)));
                c.RepeatMinutes = Math.Max(0, Math.Min(240, Int(d, "repeat_minutes", 5)));
                c.SoundEnabled = Bool(d, "sound_enabled", true);
                c.PopupEnabled = Bool(d, "popup_enabled", true);
                c.MinimizeToTray = Bool(d, "minimize_to_tray", true);
                c.AutoStart = Bool(d, "auto_start", true);
                if (legacy)
                {
                    try { Directory.CreateDirectory(DirPath); File.Copy(file, FilePath, true); } catch { }
                }
                return c;
            }
            catch { return new AdminConfig(); }
        }

        public static void Save(AdminConfig c)
        {
            Directory.CreateDirectory(DirPath);
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["server_base"] = c.ServerBase;
            d["username"] = c.Username;
            d["password"] = c.RememberPassword ? c.Password : "";
            d["remember_password"] = c.RememberPassword;
            d["poll_seconds"] = c.PollSeconds;
            d["repeat_minutes"] = c.RepeatMinutes;
            d["sound_enabled"] = c.SoundEnabled;
            d["popup_enabled"] = c.PopupEnabled;
            d["minimize_to_tray"] = c.MinimizeToTray;
            d["auto_start"] = c.AutoStart;
            byte[] raw = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(d));
            byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            File.WriteAllText(FilePath, Convert.ToBase64String(enc), Encoding.UTF8);
        }

        /// <summary>写入/删除当前用户的开机启动项（HKCU Run），启动参数 --minimized 直接驻留托盘。</summary>
        public static void ApplyAutoStart(bool enabled)
        {
            try
            {
                if (string.Equals(Environment.GetEnvironmentVariable("DESKOPS_NO_AUTOSTART"), "1", StringComparison.Ordinal)) return;
                string exe = Application.ExecutablePath;
                try
                {
                    string inst = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskOpsAdmin", "DeskOpsAdmin.exe");
                    if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(inst), StringComparison.OrdinalIgnoreCase))
                    {
                        bool needCopy = !File.Exists(inst);
                        if (!needCopy)
                        {
                            try
                            {
                                FileInfo a = new FileInfo(exe); FileInfo b = new FileInfo(inst);
                                needCopy = a.Length != b.Length || File.GetLastWriteTimeUtc(exe) > File.GetLastWriteTimeUtc(inst);
                            }
                            catch { }
                        }
                        if (needCopy)
                        {
                            try { Directory.CreateDirectory(Path.GetDirectoryName(inst)); File.Copy(exe, inst, true); } catch { }
                        }
                        if (File.Exists(inst) && new FileInfo(inst).Length > 10000) exe = inst;
                    }
                }
                catch { }
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    try { k.DeleteValue("LegacyOpsAdmin", false); } catch { }
                    if (enabled)
                    {
                        string cmd = "\"" + exe + "\" --minimized";
                        k.SetValue("DeskOpsAdmin", cmd, RegistryValueKind.String);
                    }
                    else
                    {
                        k.DeleteValue("DeskOpsAdmin", false);
                    }
                }
            }
            catch { }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (k == null) return false;
                    object v = k.GetValue("DeskOpsAdmin");
                    return v != null && v.ToString().IndexOf("DeskOpsAdmin", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        public static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null) return Convert.ToString(v);
            return def;
        }
        public static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToBoolean(v); } catch { }
            }
            return def;
        }
        public static int Int(Dictionary<string, object> d, string k, int def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToInt32(v); } catch { }
            }
            return def;
        }
        public static long Long(Dictionary<string, object> d, string k, long def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToInt64(v); } catch { }
            }
            return def;
        }
        public static double Double(Dictionary<string, object> d, string k, double def)
        {
            object v;
            if (d != null && d.TryGetValue(k, out v) && v != null)
            {
                try { return Convert.ToDouble(v); } catch { }
            }
            return def;
        }
        public static List<Dictionary<string, object>> DictList(Dictionary<string, object> d, string key)
        {
            List<Dictionary<string, object>> outList = new List<Dictionary<string, object>>();
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return outList;
            IEnumerable en = v as IEnumerable;
            if (en == null || v is string) return outList;
            foreach (object item in en)
            {
                Dictionary<string, object> di = item as Dictionary<string, object>;
                if (di != null) outList.Add(di);
            }
            return outList;
        }
    }

    public class ApiException : Exception
    {
        public int StatusCode;
        public ApiException(int status, string message) : base(message) { StatusCode = status; }
    }

    public class ApiClient
    {
        private readonly string baseUrl;
        private string cookieHeader = "";
        private readonly object gate = new object();
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 20 * 1024 * 1024 };

        public ApiClient(string baseUrl)
        {
            this.baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
        }

        private string Send(string path, string method, object body)
        {
            lock (gate)
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(baseUrl + path);
                req.Method = method;
                req.Timeout = 12000;
                req.ReadWriteTimeout = 12000;
                req.UserAgent = "DeskOpsAdmin/" + Brand.Version;
                req.AllowAutoRedirect = false;
                if (!string.IsNullOrEmpty(cookieHeader)) req.Headers["Cookie"] = cookieHeader;
                if (body != null && method != "GET")
                {
                    byte[] data = Encoding.UTF8.GetBytes(body is string ? (string)body : Json.Serialize(body));
                    req.ContentType = "application/json; charset=utf-8";
                    req.ContentLength = data.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                }
                try
                {
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    {
                        string setCookie = resp.Headers["Set-Cookie"];
                        if (!string.IsNullOrEmpty(setCookie))
                        {
                            string first = setCookie.Split(';')[0].Trim();
                            if (first.StartsWith("deskops_admin=")) cookieHeader = first;
                        }
                        using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                            return sr.ReadToEnd();
                    }
                }
                catch (WebException we)
                {
                    HttpWebResponse er = we.Response as HttpWebResponse;
                    if (er != null)
                    {
                        string txt = "";
                        try
                        {
                            using (er)
                            using (StreamReader sr = new StreamReader(er.GetResponseStream(), Encoding.UTF8))
                                txt = sr.ReadToEnd();
                        }
                        catch { }
                        string msg = "请求失败（HTTP " + (int)er.StatusCode + "）";
                        try
                        {
                            Dictionary<string, object> ed = Json.Deserialize<Dictionary<string, object>>(txt);
                            if (ed != null && ed.ContainsKey("error")) msg = Convert.ToString(ed["error"]);
                        }
                        catch { }
                        throw new ApiException((int)er.StatusCode, msg);
                    }
                    throw new ApiException(0, "无法连接管理服务：" + we.Message);
                }
                catch (Exception ex)
                {
                    throw new ApiException(0, "请求异常：" + ex.Message);
                }
            }
        }

        private Dictionary<string, object> Parse(string text)
        {
            try
            {
                return Json.Deserialize<Dictionary<string, object>>(text);
            }
            catch (Exception ex)
            {
                throw new ApiException(0, "服务端返回格式异常：" + ex.Message);
            }
        }

        private Dictionary<string, object> Post(string path, object body)
        {
            return Parse(Send(path, "POST", body == null ? new Dictionary<string, object>() : body));
        }
        private Dictionary<string, object> Get(string path) { return Parse(Send(path, "GET", null)); }
        private Dictionary<string, object> Put(string path, object body) { return Parse(Send(path, "PUT", body == null ? new Dictionary<string, object>() : body)); }
        private Dictionary<string, object> Delete(string path) { return Parse(Send(path, "DELETE", null)); }

        public Dictionary<string, object> Login(string username, string password)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["username"] = username;
            body["password"] = password;
            return Post("/api/admin/login", body);
        }
        public Dictionary<string, object> Overview() { return Get("/api/admin/overview"); }
        public Dictionary<string, object> HelpHandled(long id) { return Post("/api/admin/help-requests/" + id + "/handled", null); }
        public Dictionary<string, object> ApproveEnrollment(string regId, string employeeName, string department)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["employee_name"] = employeeName;
            body["department"] = department;
            return Post("/api/admin/enrollments/" + Uri.EscapeDataString(regId) + "/approve", body);
        }
        public Dictionary<string, object> RejectEnrollment(string regId) { return Post("/api/admin/enrollments/" + Uri.EscapeDataString(regId) + "/reject", null); }
        public Dictionary<string, object> ClientAction(string clientId, string action, Dictionary<string, object> body = null)
        {
            if (action == "delete") return Delete("/api/admin/clients/" + Uri.EscapeDataString(clientId));
            return Post("/api/admin/clients/" + Uri.EscapeDataString(clientId) + "/" + action, body);
        }
        public Dictionary<string, object> UpdateRuntimeSettings(bool adminAutostart)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["admin_autostart"] = adminAutostart;
            return Post("/api/admin/runtime-settings", body);
        }
        public Dictionary<string, object> CreateNode(string nodeId, string name, string employee, string dept)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["node_id"] = nodeId;
            body["name"] = name;
            body["employee_name"] = employee;
            body["department"] = dept;
            return Post("/api/admin/nodes", body);
        }
        public Dictionary<string, object> ResetNodeToken(string nodeId) { return Post("/api/admin/nodes/" + Uri.EscapeDataString(nodeId) + "/reset-token", null); }
        public Dictionary<string, object> SetNodeDirectManaged(string nodeId, bool enabled)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["direct_managed"] = enabled;
            return Post("/api/admin/nodes/" + Uri.EscapeDataString(nodeId) + "/direct-managed", body);
        }
        public Dictionary<string, object> DeleteNode(string nodeId) { return Delete("/api/admin/nodes/" + Uri.EscapeDataString(nodeId)); }
        public Dictionary<string, object> CloseSession(string sid) { return Post("/api/admin/sessions/" + Uri.EscapeDataString(sid) + "/close", null); }
        public Dictionary<string, object> RdStart(string sid) { return Post("/api/admin/sessions/" + Uri.EscapeDataString(sid) + "/rd/start", null); }
        public Dictionary<string, object> RdStop(string sid) { return Post("/api/admin/sessions/" + Uri.EscapeDataString(sid) + "/rd/stop", null); }
        public Dictionary<string, object> RdFrame(string sid) { return Get("/api/admin/sessions/" + Uri.EscapeDataString(sid) + "/rd/frame"); }
        public Dictionary<string, object> RdInput(string sid, Dictionary<string, object> body) { return Post("/api/admin/sessions/" + Uri.EscapeDataString(sid) + "/rd/input", body); }
        public Dictionary<string, object> SendSessionResult(string sid, string problem, string cause, string solution)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["problem"] = problem;
            body["cause"] = cause;
            body["solution"] = solution;
            return Post("/api/admin/sessions/" + Uri.EscapeDataString(sid) + "/result", body);
        }
        public Dictionary<string, object> SearchAudits(string q, string ev, int limit)
        {
            string path = "/api/admin/audits?limit=" + limit;
            if (!string.IsNullOrEmpty(q)) path += "&q=" + Uri.EscapeDataString(q);
            if (!string.IsNullOrEmpty(ev)) path += "&event=" + Uri.EscapeDataString(ev);
            return Get(path);
        }
        public Dictionary<string, object> GetHelpForm() { return Get("/api/admin/help-form"); }
        public Dictionary<string, object> SaveHelpForm(Dictionary<string, object> body) { return Post("/api/admin/help-form", body); }
        public Dictionary<string, object> CreateHelpType(string name, bool enabled, bool requiresDesc, int sortOrder)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["name"] = name;
            body["enabled"] = enabled;
            body["requires_desc"] = requiresDesc;
            body["sort_order"] = sortOrder;
            return Post("/api/admin/help-problem-types", body);
        }
        public Dictionary<string, object> UpdateHelpType(long id, string name, bool enabled, bool requiresDesc, int sortOrder)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["name"] = name;
            body["enabled"] = enabled;
            body["requires_desc"] = requiresDesc;
            body["sort_order"] = sortOrder;
            return Put("/api/admin/help-problem-types/" + id, body);
        }
        public Dictionary<string, object> DeleteHelpType(long id) { return Delete("/api/admin/help-problem-types/" + id); }
    }

    public class AppIcons
    {
        public static Icon Make()
        {
            try
            {
                Bitmap bmp = new Bitmap(32, 32);
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    Rectangle r = new Rectangle(1, 1, 30, 30);
                    using (GraphicsPath path = RoundRect(r, 7))
                    using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(37, 99, 235), Color.FromArgb(15, 46, 90), 90f))
                        g.FillPath(br, path);
                    using (Pen p = new Pen(Color.FromArgb(245, 255, 255, 255), 2.6f))
                    {
                        p.StartCap = LineCap.Round;
                        p.EndCap = LineCap.Round;
                        p.LineJoin = LineJoin.Round;
                        g.DrawLines(p, new PointF[] { new PointF(6, 17), new PointF(11, 17), new PointF(14, 10), new PointF(18, 22), new PointF(21, 17), new PointF(26, 17) });
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
            catch { return SystemIcons.Application; }
        }

        private static GraphicsPath RoundRect(Rectangle rect, int radius)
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

    public class ToastForm : Form
    {
        private System.Windows.Forms.Timer autoClose;
        public ToastForm(string title, string message, Action onView, Action onCopy)
        {
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.TopMost = true;
            this.StartPosition = FormStartPosition.Manual;
            this.BackColor = Color.FromArgb(255, 250, 235);
            this.Size = new Size(390, 190);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(wa.Right - this.Width - 16, wa.Bottom - this.Height - 16);
            this.Padding = new Padding(1);
            Panel border = new Panel();
            border.Dock = DockStyle.Fill;
            border.BackColor = Color.FromArgb(255, 250, 235);
            this.Controls.Add(border);

            Label lblTitle = new Label();
            lblTitle.Text = title;
            lblTitle.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            lblTitle.ForeColor = Color.FromArgb(180, 35, 24);
            lblTitle.Location = new Point(16, 12);
            lblTitle.Size = new Size(350, 26);
            border.Controls.Add(lblTitle);

            Label lblMsg = new Label();
            lblMsg.Text = message;
            lblMsg.Font = new Font("Microsoft YaHei UI", 9f);
            lblMsg.ForeColor = Color.FromArgb(50, 60, 75);
            lblMsg.Location = new Point(16, 42);
            lblMsg.Size = new Size(358, 90);
            border.Controls.Add(lblMsg);

            Button btnView = new Button();
            btnView.Text = "查看并处理";
            btnView.BackColor = Color.FromArgb(25, 90, 170);
            btnView.ForeColor = Color.White;
            btnView.FlatStyle = FlatStyle.Flat;
            btnView.FlatAppearance.BorderSize = 0;
            btnView.Location = new Point(16, 142);
            btnView.Size = new Size(110, 32);
            btnView.Click += delegate
            {
                this.Close();
                if (onView != null) onView();
            };
            border.Controls.Add(btnView);

            Button btnCopy = new Button();
            btnCopy.Text = "复制节点ID";
            btnCopy.Location = new Point(136, 142);
            btnCopy.Size = new Size(120, 32);
            btnCopy.Click += delegate
            {
                if (onCopy != null) onCopy();
                this.Close();
            };
            border.Controls.Add(btnCopy);

            Button btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.Location = new Point(286, 142);
            btnClose.Size = new Size(80, 32);
            btnClose.Click += delegate { this.Close(); };
            border.Controls.Add(btnClose);

            autoClose = new System.Windows.Forms.Timer();
            autoClose.Interval = 20000;
            autoClose.Tick += delegate { autoClose.Stop(); this.Close(); };
            autoClose.Start();
            this.FormClosed += delegate { autoClose.Stop(); };
        }
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    public class EnrollApproveForm : Form
    {
        public TextBox TbEmployee, TbDept;
        public EnrollApproveForm(string regId, string hostname, string username)
        {
            this.Text = "允许员工电脑接入";
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(430, 220);

            Label l1 = new Label();
            l1.Text = "主机：" + hostname + "（注册编号 " + regId + "）";
            l1.Location = new Point(20, 18);
            l1.Size = new Size(390, 24);
            this.Controls.Add(l1);

            Label l2 = new Label();
            l2.Text = "员工姓名（可留空，默认使用登录用户名 " + username + "）";
            l2.Location = new Point(20, 52);
            l2.AutoSize = true;
            this.Controls.Add(l2);
            TbEmployee = new TextBox();
            TbEmployee.Location = new Point(20, 76);
            TbEmployee.Size = new Size(390, 28);
            TbEmployee.Text = username;
            this.Controls.Add(TbEmployee);

            Label l3 = new Label();
            l3.Text = "部门（可留空）";
            l3.Location = new Point(20, 114);
            l3.AutoSize = true;
            this.Controls.Add(l3);
            TbDept = new TextBox();
            TbDept.Location = new Point(20, 138);
            TbDept.Size = new Size(390, 28);
            this.Controls.Add(TbDept);

            Button ok = new Button();
            ok.Text = "允许接入";
            ok.Location = new Point(230, 178);
            ok.Size = new Size(86, 30);
            ok.Click += delegate { this.DialogResult = DialogResult.OK; this.Close(); };
            this.Controls.Add(ok);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(324, 178);
            cancel.Size = new Size(86, 30);
            cancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(cancel);
            this.AcceptButton = ok;
            this.CancelButton = cancel;
        }
    }

    public class TextInputForm : Form
    {
        public TextBox Tb;
        public TextInputForm(string title, string prompt, string defaultText)
        {
            this.Text = title;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(420, 150);
            Label l = new Label();
            l.Text = prompt;
            l.Location = new Point(18, 16);
            l.Size = new Size(384, 28);
            this.Controls.Add(l);
            Tb = new TextBox();
            Tb.Location = new Point(18, 48);
            Tb.Size = new Size(384, 28);
            Tb.Text = defaultText ?? "";
            this.Controls.Add(Tb);
            Button ok = new Button();
            ok.Text = "确定";
            ok.Location = new Point(224, 102);
            ok.Size = new Size(84, 30);
            ok.Click += delegate { this.DialogResult = DialogResult.OK; this.Close(); };
            this.Controls.Add(ok);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(318, 102);
            cancel.Size = new Size(84, 30);
            cancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(cancel);
            this.AcceptButton = ok;
            this.CancelButton = cancel;
        }
    }

    public class HelpTypeEditForm : Form
    {
        public TextBox TbName;
        public CheckBox CbEnabled, CbReqDesc;
        public NumericUpDown NumSort;
        public HelpTypeEditForm(string title, string name, bool enabled, bool requiresDesc, int sortOrder)
        {
            this.Text = title;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(440, 240);

            Label l1 = new Label();
            l1.Text = "问题类型名称：";
            l1.Location = new Point(18, 18);
            l1.AutoSize = true;
            this.Controls.Add(l1);
            TbName = new TextBox();
            TbName.Location = new Point(130, 15);
            TbName.Size = new Size(290, 28);
            TbName.Text = name ?? "";
            this.Controls.Add(TbName);

            CbEnabled = new CheckBox();
            CbEnabled.Text = "启用（员工端弹窗显示）";
            CbEnabled.Checked = enabled;
            CbEnabled.AutoSize = true;
            CbEnabled.Location = new Point(130, 56);
            this.Controls.Add(CbEnabled);

            CbReqDesc = new CheckBox();
            CbReqDesc.Text = "选择该类型时必须填写问题描述";
            CbReqDesc.Checked = requiresDesc;
            CbReqDesc.AutoSize = true;
            CbReqDesc.Location = new Point(130, 88);
            this.Controls.Add(CbReqDesc);

            Label l2 = new Label();
            l2.Text = "排序（越小越靠前）：";
            l2.Location = new Point(18, 124);
            l2.AutoSize = true;
            this.Controls.Add(l2);
            NumSort = new NumericUpDown();
            NumSort.Minimum = -9999;
            NumSort.Maximum = 9999;
            NumSort.Value = Math.Max(-9999, Math.Min(9999, sortOrder));
            NumSort.Location = new Point(150, 121);
            NumSort.Width = 90;
            this.Controls.Add(NumSort);

            Button ok = new Button();
            ok.Text = "保存";
            ok.Location = new Point(236, 186);
            ok.Size = new Size(86, 30);
            ok.Click += delegate
            {
                if ((TbName.Text ?? "").Trim().Length == 0)
                {
                    MessageBox.Show(this, "问题类型名称不能为空。", "提示");
                    TbName.Focus();
                    return;
                }
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(ok);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(334, 186);
            cancel.Size = new Size(86, 30);
            cancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(cancel);
            this.AcceptButton = ok;
            this.CancelButton = cancel;
        }
    }

    public class NodeCreateForm : Form
    {
        public TextBox TbId, TbName, TbEmployee, TbDept;
        public NodeCreateForm()
        {
            this.Text = "新增桌面节点";
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(450, 290);
            int y = 18;
            AddRow("节点 ID（如 HK-PC-001）", out TbId, ref y, "HK-PC-");
            AddRow("电脑名称", out TbName, ref y, "");
            AddRow("员工姓名", out TbEmployee, ref y, "");
            AddRow("部门", out TbDept, ref y, "");
            Button ok = new Button();
            ok.Text = "创建节点";
            ok.Location = new Point(244, 246);
            ok.Size = new Size(90, 30);
            ok.Click += delegate
            {
                if (string.IsNullOrEmpty(TbId.Text.Trim()) || string.IsNullOrEmpty(TbName.Text.Trim()))
                {
                    MessageBox.Show("节点 ID 和电脑名称不能为空", "提示");
                    return;
                }
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(ok);
            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(344, 246);
            cancel.Size = new Size(90, 30);
            cancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(cancel);
            this.AcceptButton = ok;
            this.CancelButton = cancel;
        }
        private void AddRow(string label, out TextBox tb, ref int y, string def)
        {
            Label l = new Label();
            l.Text = label;
            l.Location = new Point(18, y);
            l.AutoSize = true;
            this.Controls.Add(l);
            tb = new TextBox();
            tb.Location = new Point(18, y + 22);
            tb.Size = new Size(414, 26);
            tb.Text = def;
            this.Controls.Add(tb);
            y += 54;
        }
    }

    public class SessionResultForm : Form
    {
        public TextBox TbProblem, TbCause, TbSolution;
        public SessionResultForm(string nodeTitle, string problem, string cause, string solution)
        {
            this.Text = "发送处理结果给员工";
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.StartPosition = FormStartPosition.CenterParent;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ClientSize = new Size(660, 568);
            this.BackColor = Color.White;

            Panel head = new Panel();
            head.Location = new Point(0, 0);
            head.Size = new Size(660, 72);
            head.Paint += delegate(object s, PaintEventArgs e)
            {
                using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, 660, 72), Color.FromArgb(20, 78, 158), Color.FromArgb(37, 130, 220), 0f))
                    e.Graphics.FillRectangle(br, 0, 0, 660, 72);
                using (Font tf = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, "发送本次协助处理结果", tf, new Point(24, 14), Color.White);
                using (Font sf = new Font("Microsoft YaHei UI", 8.8f))
                    TextRenderer.DrawText(e.Graphics, "员工端会弹窗展示以下内容，说明问题、成因与解决办法" + (string.IsNullOrEmpty(nodeTitle) ? "" : " · " + nodeTitle), sf, new Point(26, 44), Color.FromArgb(219, 234, 254));
            };
            this.Controls.Add(head);

            int y = 90;
            y = AddField("问题是什么", "简要说明员工遇到的现象或故障点", problem, out TbProblem, y);
            y = AddField("怎么出现的", "说明故障原因或触发条件", cause, out TbCause, y);
            y = AddField("怎么解决的", Brand.T("说明运维中心执行的处理步骤与结果"), solution, out TbSolution, y);

            Button btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.Size = new Size(90, 34);
            btnCancel.Location = new Point(400, 512);
            btnCancel.DialogResult = DialogResult.Cancel;
            this.Controls.Add(btnCancel);

            Button btnSend = new Button();
            btnSend.Text = "发送给员工";
            btnSend.Size = new Size(132, 34);
            btnSend.Location = new Point(504, 512);
            btnSend.BackColor = Color.FromArgb(25, 90, 170);
            btnSend.ForeColor = Color.White;
            btnSend.FlatStyle = FlatStyle.Flat;
            btnSend.FlatAppearance.BorderSize = 0;
            btnSend.Click += delegate
            {
                if (TbProblem.Text.Trim().Length == 0 || TbCause.Text.Trim().Length == 0 || TbSolution.Text.Trim().Length == 0)
                {
                    MessageBox.Show(this, "三项内容均需填写完整后再发送。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                this.DialogResult = DialogResult.OK;
                this.Close();
            };
            this.Controls.Add(btnSend);
            this.AcceptButton = btnSend;
            this.CancelButton = btnCancel;
        }

        private int AddField(string label, string hint, string value, out TextBox tb, int y)
        {
            Label lbl = new Label();
            lbl.Text = label + "  （" + hint + "）";
            lbl.ForeColor = Color.FromArgb(30, 64, 110);
            lbl.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lbl.Location = new Point(24, y);
            lbl.AutoSize = true;
            this.Controls.Add(lbl);

            tb = new TextBox();
            tb.Multiline = true;
            tb.ScrollBars = ScrollBars.Vertical;
            tb.Location = new Point(24, y + 24);
            tb.Size = new Size(612, 98);
            tb.Text = value ?? "";
            tb.Font = new Font("Microsoft YaHei UI", 10f);
            this.Controls.Add(tb);
            return y + 140;
        }
    }

    public class RemoteDesktopForm : Form
    {
        private readonly ApiClient api;
        private readonly string sid;
        private readonly string nodeTitle;
        private PictureBox pb;
        private Label lblStatus;
        private Label lblHint;
        private volatile bool running = false;
        private Thread pollThread;
        private Bitmap current;
        private readonly object frameGate = new object();
        private DateTime lastMove = DateTime.MinValue;
        private HashSet<int> downKeys = new HashSet<int>();
        private long frames = 0;
        private bool started = false;

        public RemoteDesktopForm(ApiClient api, string sid, string nodeTitle)
        {
            this.api = api;
            this.sid = sid;
            this.nodeTitle = nodeTitle ?? "";
            this.Text = "远程桌面协助 - " + this.nodeTitle + "（" + sid + "）";
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.Size = new Size(1160, 820);
            this.MinimumSize = new Size(900, 640);
            this.StartPosition = FormStartPosition.CenterParent;
            this.BackColor = Color.FromArgb(11, 18, 32);
            this.KeyPreview = true;

            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 46;
            top.BackColor = Color.FromArgb(15, 46, 90);
            this.Controls.Add(top);

            lblStatus = new Label();
            lblStatus.ForeColor = Color.White;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            lblStatus.Location = new Point(18, 12);
            lblStatus.AutoSize = true;
            lblStatus.Text = "正在连接员工桌面…";
            top.Controls.Add(lblStatus);

            Button btnStop = new Button();
            btnStop.Text = "停止并关闭远程桌面";
            btnStop.Size = new Size(164, 30);
            btnStop.Location = new Point(top.Width - 178, 8);
            btnStop.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnStop.BackColor = Color.FromArgb(200, 45, 45);
            btnStop.ForeColor = Color.White;
            btnStop.FlatStyle = FlatStyle.Flat;
            btnStop.FlatAppearance.BorderSize = 0;
            btnStop.Click += delegate { this.Close(); };
            top.Controls.Add(btnStop);

            lblHint = new Label();
            lblHint.Dock = DockStyle.Bottom;
            lblHint.Height = 34;
            lblHint.BackColor = Color.FromArgb(17, 24, 39);
            lblHint.ForeColor = Color.FromArgb(180, 195, 215);
            lblHint.TextAlign = ContentAlignment.MiddleCenter;
            lblHint.Text = "点击画面即可操作员工鼠标与键盘；UAC 安全桌面 / Ctrl+Alt+Del 无法远程操作，需员工本机配合。员工可随时点击顶部悬浮条「断开协助」。";
            this.Controls.Add(lblHint);

            pb = new PictureBox();
            pb.Dock = DockStyle.Fill;
            pb.BackColor = Color.FromArgb(17, 24, 39);
            pb.SizeMode = PictureBoxSizeMode.Zoom;
            pb.TabStop = true;
            pb.MouseMove += PbMouseMove;
            pb.MouseDown += PbMouseDown;
            pb.MouseUp += PbMouseUp;
            pb.MouseWheel += PbMouseWheel;
            this.Controls.Add(pb);
            pb.BringToFront();
            lblHint.BringToFront();
            top.BringToFront();

            this.Shown += delegate { StartSession(); };
            this.FormClosing += delegate { StopSession(); };
            this.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (!started || e.KeyValue <= 0 || e.KeyValue > 255) return;
                if (downKeys.Add(e.KeyValue)) SendKey("down", e.KeyValue);
                e.Handled = true;
            };
            this.KeyUp += delegate(object s, KeyEventArgs e)
            {
                if (downKeys.Remove(e.KeyValue)) SendKey("up", e.KeyValue);
                e.Handled = true;
            };
            this.Deactivate += delegate { ReleaseKeys(); };
            this.Resize += delegate { UpdateStatusText(); };
        }

        private void StartSession()
        {
            try
            {
                Dictionary<string, object> r = api.RdStart(sid);
                started = true;
                running = true;
                pollThread = new Thread(PollLoop);
                pollThread.IsBackground = true;
                pollThread.Name = "DeskOpsRdPoll";
                pollThread.Start();
                UpdateStatusText();
                pb.Focus();
            }
            catch (ApiException ex)
            {
                MessageBox.Show(this, "无法打开员工远程桌面：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开员工远程桌面：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.Close();
            }
        }

        private void StopSession()
        {
            running = false;
            ReleaseKeys();
            if (started)
            {
                started = false;
                string s = sid;
                Task.Run(delegate
                {
                    try { api.RdStop(s); } catch { }
                });
            }
            lock (frameGate)
            {
                if (pb != null) pb.Image = null;
                if (current != null) { try { current.Dispose(); } catch { } current = null; }
            }
        }

        private void ReleaseKeys()
        {
            foreach (int vk in new List<int>(downKeys)) SendKey("up", vk);
            downKeys.Clear();
        }

        private void SendKey(string action, int vk)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["kind"] = "key";
            m["action"] = action;
            m["vk"] = vk;
            SendInputAsync(m);
        }

        private void SendInputAsync(Dictionary<string, object> body)
        {
            if (!started) return;
            string s = sid;
            Task.Run(delegate
            {
                try { api.RdInput(s, body); } catch { }
            });
        }

        private void PollLoop()
        {
            JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            while (running)
            {
                try
                {
                    Dictionary<string, object> r = api.RdFrame(sid);
                    if (r != null && r.ContainsKey("frame") && r["frame"] is Dictionary<string, object>)
                    {
                        Dictionary<string, object> f = (Dictionary<string, object>)r["frame"];
                        string b64 = f.ContainsKey("jpeg") ? Convert.ToString(f["jpeg"]) : "";
                        string st = f.ContainsKey("session_status") ? Convert.ToString(f["session_status"]) : "";
                        bool stale = f.ContainsKey("stale") && Convert.ToBoolean(f["stale"]);
                        long ts = f.ContainsKey("ts") ? Convert.ToInt64(f["ts"]) : 0;
                        int w = f.ContainsKey("w") ? Convert.ToInt32(f["w"]) : 0;
                        int h = f.ContainsKey("h") ? Convert.ToInt32(f["h"]) : 0;
                        if (b64.Length > 0)
                        {
                            byte[] bytes = Convert.FromBase64String(b64);
                            Bitmap bmp;
                            using (MemoryStream ms = new MemoryStream(bytes))
                            using (Image img = Image.FromStream(ms))
                            {
                                bmp = new Bitmap(img);
                            }
                            if (IsDisposed) { bmp.Dispose(); break; }
                            try
                            {
                                this.BeginInvoke((Action)delegate
                                {
                                    if (IsDisposed) { bmp.Dispose(); return; }
                                    lock (frameGate)
                                    {
                                        Image old = pb.Image;
                                        pb.Image = bmp;
                                        if (current != null) { try { current.Dispose(); } catch { } }
                                        current = bmp;
                                        if (old != null && old != current) { try { old.Dispose(); } catch { } }
                                    }
                                    frames++;
                                    UpdateStatusText(w, h, ts, stale, st);
                                });
                            }
                            catch { bmp.Dispose(); }
                        }
                        else if (st != "" && st != "accepted")
                        {
                            try
                            {
                                this.BeginInvoke((Action)delegate
                                {
                                    if (IsDisposed) return;
                                    lblStatus.Text = "会话已结束或已过期（" + st + "），远程桌面不可用";
                                });
                            }
                            catch { }
                            break;
                        }
                    }
                }
                catch (ApiException ex)
                {
                    if (ex.StatusCode == 401 || ex.StatusCode == 403 || ex.StatusCode == 404)
                    {
                        try
                        {
                            this.BeginInvoke((Action)delegate
                            {
                                if (!IsDisposed) lblStatus.Text = "远程桌面已断开：" + ex.Message;
                            });
                        }
                        catch { }
                        break;
                    }
                }
                catch { }
                Thread.Sleep(160);
            }
        }

        private void UpdateStatusText()
        {
            UpdateStatusText(0, 0, 0, false, "");
        }

        private void UpdateStatusText(int w, int h, long ts, bool stale, string sessionStatus)
        {
            if (IsDisposed || lblStatus.IsDisposed) return;
            string s = "节点：" + nodeTitle + "  ｜  会话：" + sid;
            if (w > 0) s += "  ｜  画面：" + w + "×" + h;
            if (ts > 0)
            {
                long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                long ago = Math.Max(0, now - ts);
                s += "  ｜  延迟：" + ago + "s" + (stale ? "（画面延迟）" : "");
            }
            if (sessionStatus != "") s += "  ｜  状态：" + sessionStatus;
            lblStatus.Text = s;
        }

        private bool TryMap(Point p, out double nx, out double ny)
        {
            nx = 0; ny = 0;
            Image img = pb.Image;
            if (img == null || pb.Width <= 0 || pb.Height <= 0) return false;
            double scale = Math.Min(pb.Width / (double)img.Width, pb.Height / (double)img.Height);
            double dw = img.Width * scale, dh = img.Height * scale;
            double rx = (pb.Width - dw) / 2.0, ry = (pb.Height - dh) / 2.0;
            double x = (p.X - rx) / dw, y = (p.Y - ry) / dh;
            if (x < 0 || x > 1 || y < 0 || y > 1) return false;
            nx = x; ny = y;
            return true;
        }

        private void PbMouseMove(object sender, MouseEventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - lastMove).TotalMilliseconds < 45) return;
            double nx, ny;
            if (!TryMap(e.Location, out nx, out ny)) return;
            lastMove = now;
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["kind"] = "mouse"; m["action"] = "move"; m["x"] = nx; m["y"] = ny;
            SendInputAsync(m);
        }

        private void PbMouseDown(object sender, MouseEventArgs e)
        {
            double nx, ny;
            if (!TryMap(e.Location, out nx, out ny)) return;
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["kind"] = "mouse";
            m["action"] = e.Button == MouseButtons.Left ? "left_down" : "right_down";
            m["x"] = nx; m["y"] = ny;
            SendInputAsync(m);
        }

        private void PbMouseUp(object sender, MouseEventArgs e)
        {
            double nx, ny;
            if (!TryMap(e.Location, out nx, out ny)) return;
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["kind"] = "mouse";
            m["action"] = e.Button == MouseButtons.Left ? "left_up" : "right_up";
            m["x"] = nx; m["y"] = ny;
            SendInputAsync(m);
        }

        private void PbMouseWheel(object sender, MouseEventArgs e)
        {
            double nx, ny;
            if (!TryMap(e.Location, out nx, out ny)) return;
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["kind"] = "mouse"; m["action"] = "wheel";
            m["x"] = nx; m["y"] = ny;
            int delta = e.Delta / 120;
            if (delta == 0) delta = e.Delta > 0 ? 1 : -1;
            if (delta > 10) delta = 10; if (delta < -10) delta = -10;
            m["delta"] = delta;
            SendInputAsync(m);
        }
    }

    public class MainForm : Form
    {
        private AdminConfig cfg;
        private ApiClient api;
        private bool loggedIn = false;
        private bool polling = false;
        private bool allowExit = false;
        private bool firstSnapshot = true;
        private bool muted = false;

        private NotifyIcon tray;
        private ToolStripMenuItem trayStatusItem;
        private ToolStripMenuItem trayMuteItem;
        private Icon appIcon;
        private Icon brandIcon = null;
        private string brandIconUrl = "";
        private System.Windows.Forms.Timer pollTimer;
        private ToastForm activeToast;

        private Panel loginPanel;
        private TextBox tbServer, tbUser, tbPass;
        private CheckBox cbRemember;
        private Button btnLogin;
        private Label lblLoginErr;
        private Label lblLoginTitle, lblLoginSub, lblHeaderTitle, lblHeaderSub;
        private bool startMinimized = false;
        private bool? lastAutoStartApplied = null;

        private Panel mainPanel;
        private Label lblStatus, lblLastRefresh;
        private Dictionary<string, Label> statLabels = new Dictionary<string, Label>();
        private TabControl tabs;

        private ListView lvHelp, lvEnroll, lvClients, lvNodes, lvSessions, lvAudits;
        private Button btnHelpCopy, btnHelpHandled;
        private Button btnEnrollApprove, btnEnrollReject;
        private Button btnClientAuthorize, btnClientReject, btnClientRevoke, btnClientDelete, btnClientBlacklist, btnClientUnblacklist;
        private Button btnNodeCreate, btnNodeReset, btnNodeDelete, btnNodeDirect;
        private Button btnSessionClose, btnSessionRd, btnSessionResult;
        private TextBox tbAuditQ;
        private ComboBox cbAuditEvent;
        private Button btnAuditSearch;
        private Button btnRefreshMain;

        private NumericUpDown numPoll, numRepeat;
        private CheckBox cbSound, cbPopup, cbTray, cbAutoStart;
        private TextBox tbSetServer, tbSetUser;

        private TabPage tabHelpForm;
        private TextBox tbHfTitle, tbHfPrompt, tbHfDescLabel, tbHfTip, tbHfConsent;
        private CheckBox cbHfDescEnabled, cbHfDescRequired, cbHfOtherReq, cbHfConsentRequired;
        private ListView lvHelpTypes;
        private Button btnHfSave, btnHelpTypeAdd, btnHelpTypeEdit, btnHelpTypeToggle, btnHelpTypeDelete, btnHelpTypeRefresh;
        private List<Dictionary<string, object>> helpTypes = new List<Dictionary<string, object>>();
        private bool helpFormLoaded = false;

        private List<Dictionary<string, object>> helpList = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> enrollList = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> clientList = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> nodeList = new List<Dictionary<string, object>>();
        private List<Dictionary<string, object>> sessionList = new List<Dictionary<string, object>>();

        private HashSet<string> knownHelp = new HashSet<string>();
        private HashSet<string> knownEnroll = new HashSet<string>();
        private HashSet<string> knownClient = new HashSet<string>();
        private Dictionary<string, DateTime> helpLastRemind = new Dictionary<string, DateTime>();

        private Dictionary<string, string> eventLabels = new Dictionary<string, string>()
        {
            {"device_register","电脑申请接入"}, {"device_authorized","管理员授权电脑"}, {"device_rejected","管理员拒绝电脑"},
            {"device_revoked","管理员吊销电脑"}, {"device_deleted","管理员删除电脑"},
            {"admin_login","管理员登录"}, {"admin_login_fail","管理员登录失败"},
            {"session_request","发起协助会话"}, {"session_accept","员工允许协助"}, {"session_deny","员工拒绝协助"},
            {"session_close","结束协助会话"}, {"session_end_by_employee","员工主动断开协助"},
            {"action_send","下发动作"}, {"action_result","动作结果"},
            {"agent_online","节点上线"}, {"agent_offline","节点离线"},
            {"node_create","新增桌面节点"}, {"node_token_reset","重置节点接入码"}, {"node_delete","删除桌面节点"},
            {"mcp_token_rotate","轮换 MCP 主 Token"},
            {"enrollment_register","员工电脑自动注册"}, {"enrollment_approved","审核通过员工电脑"},
            {"enrollment_rejected","拒绝员工电脑接入"}, {"enrollment_deleted","删除员工电脑注册申请"},
            {"help_request","员工主动申请协助"}, {"help_handled","管理员标记协助已处理"},
            {"help_form_update","修改员工申请弹窗设置"}, {"help_type_create","新增问题类型"},
            {"help_type_update","修改问题类型"}, {"help_type_delete","删除问题类型"},
            {"rd_start","开启远程桌面"}, {"rd_stop","关闭远程桌面"}, {"rd_status","员工端远程桌面状态"}, {"case_result","发送处理结果给员工"},
            {"device_blacklisted","拉黑电脑"}, {"device_unblacklisted","解除拉黑"}, {"device_register_blocked","黑名单拦截接入"},
            {"brand_update","修改品牌配置"}, {"runtime_setting_update","修改运行配置"}, {"client_build","生成客户端"}, {"client_build_delete","删除客户端"},
            {"node_direct_managed",Brand.T("运维中心直管开关")}
        };

        public MainForm(bool minimized)
        {
            startMinimized = minimized;
            cfg = AdminConfig.Load();
            this.Text = Brand.Name + " · " + Brand.Dept + "管理端";
            this.AutoScaleMode = AutoScaleMode.None;
            this.Font = new Font("Microsoft YaHei UI", 9.5f);
            this.Size = new Size(1220, 780);
            this.MinimumSize = new Size(1040, 660);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(245, 247, 251);
            try { appIcon = AppIcons.Make(); this.Icon = appIcon; } catch { appIcon = SystemIcons.Application; this.Icon = appIcon; }

            BuildTray();
            BuildLoginPanel();
            BuildMainPanel();
            this.Resize += delegate
            {
                if (loginPanel != null && loginPanel.Visible) CenterLoginCard();
            };
            this.Shown += delegate
            {
                CenterLoginCard();
                if (!string.IsNullOrEmpty(cfg.Password))
                {
                    tbPass.Text = cfg.Password;
                    DoLogin();
                }
                else
                {
                    startMinimized = false;
                }
            };
            this.FormClosing += OnMainFormClosing;
        }

        // ------------------------------------------------------------------
        // Tray
        // ------------------------------------------------------------------
        private void BuildTray()
        {
            tray = new NotifyIcon();
            tray.Icon = appIcon;
            tray.Text = Brand.Name + " · " + Brand.Dept + "管理端";
            tray.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("打开管理端");
            openItem.Click += delegate { ShowMainWindow(); };
            trayStatusItem = new ToolStripMenuItem("待处理协助：-");
            trayStatusItem.Enabled = false;
            trayMuteItem = new ToolStripMenuItem("临时静音提醒");
            trayMuteItem.Click += delegate
            {
                muted = !muted;
                trayMuteItem.Text = muted ? "开启提醒声音" : "临时静音提醒";
                if (!muted) PlayAlertSound();
                UpdateTrayText();
            };
            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出管理端");
            exitItem.Click += delegate
            {
                allowExit = true;
                pollTimer.Stop();
                tray.Visible = false;
                this.Close();
            };
            menu.Items.Add(openItem);
            menu.Items.Add(trayStatusItem);
            menu.Items.Add(trayMuteItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowMainWindow(); };
            tray.BalloonTipClicked += delegate { ShowMainWindow(); };
        }

        private void UpdateTrayText()
        {
            if (tray == null) return;
            int helpN = helpList.Count;
            string text = Brand.T("云枢桌面运维");
            if (loggedIn) text += helpN > 0 ? (" · 待处理协助 " + helpN) : " · 无待处理协助";
            try { tray.Text = text.Length > 63 ? text.Substring(0, 63) : text; } catch { }
            if (trayStatusItem != null)
                trayStatusItem.Text = loggedIn ? ("待处理协助：" + helpN + (muted ? "（已静音）" : "")) : "未登录";
        }

        private void PlayAlertSound()
        {
            if (muted || !cfg.SoundEnabled) return;
            try
            {
                System.Media.SystemSounds.Exclamation.Play();
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Thread.Sleep(350);
                    try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                });
            }
            catch { }
        }

        // ------------------------------------------------------------------
        // Login UI
        // ------------------------------------------------------------------
        private void BuildLoginPanel()
        {
            loginPanel = new Panel();
            loginPanel.Dock = DockStyle.Fill;
            loginPanel.BackColor = Color.FromArgb(238, 243, 250);

            Panel card = new Panel();
            card.Name = "loginCard";
            card.Size = new Size(440, 390);
            card.BackColor = Color.White;
            card.BorderStyle = BorderStyle.FixedSingle;
            loginPanel.Controls.Add(card);

            Label title = new Label();
            lblLoginTitle = title;
            title.Text = Brand.Name + " · " + Brand.Dept + "管理端";
            title.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(20, 55, 105);
            title.Location = new Point(34, 28);
            title.Size = new Size(380, 36);
            card.Controls.Add(title);

            Label sub = new Label();
            lblLoginSub = sub;
            sub.Text = Brand.Company.Length > 0 ? (Brand.Company + " · 协助与接入提醒") : "员工发起协助 / 电脑自动注册 / MCP 授权 实时提醒";
            sub.ForeColor = Color.FromArgb(95, 110, 130);
            sub.Location = new Point(36, 66);
            sub.Size = new Size(380, 22);
            card.Controls.Add(sub);

            int y = 105;
            AddLabeledBox(card, "服务器地址", cfg.ServerBase, false, ref y, out tbServer);
            AddLabeledBox(card, "管理员账号", cfg.Username, false, ref y, out tbUser);
            AddLabeledBox(card, "管理员密码", "", true, ref y, out tbPass);

            cbRemember = new CheckBox();
            cbRemember.Text = "记住密码（本机 DPAPI 加密保存）";
            cbRemember.Checked = cfg.RememberPassword;
            cbRemember.Location = new Point(36, y);
            cbRemember.AutoSize = true;
            card.Controls.Add(cbRemember);
            y += 34;

            btnLogin = new Button();
            btnLogin.Text = "登录管理端";
            btnLogin.BackColor = Color.FromArgb(25, 90, 170);
            btnLogin.ForeColor = Color.White;
            btnLogin.FlatStyle = FlatStyle.Flat;
            btnLogin.FlatAppearance.BorderSize = 0;
            btnLogin.Location = new Point(36, y);
            btnLogin.Size = new Size(368, 42);
            btnLogin.Click += delegate { DoLogin(); };
            card.Controls.Add(btnLogin);
            y += 52;

            lblLoginErr = new Label();
            lblLoginErr.ForeColor = Color.FromArgb(180, 35, 24);
            lblLoginErr.Location = new Point(36, y);
            lblLoginErr.Size = new Size(368, 40);
            card.Controls.Add(lblLoginErr);

            this.Controls.Add(loginPanel);
            tbPass.KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) DoLogin(); };
        }

        private void AddLabeledBox(Panel parent, string label, string value, bool password, ref int y, out TextBox tb)
        {
            Label l = new Label();
            l.Text = label;
            l.Location = new Point(36, y);
            l.Size = new Size(368, 22);
            parent.Controls.Add(l);
            tb = new TextBox();
            tb.Location = new Point(36, y + 22);
            tb.Size = new Size(368, 28);
            tb.Text = value;
            if (password) tb.UseSystemPasswordChar = true;
            parent.Controls.Add(tb);
            y += 62;
        }

        private void CenterLoginCard()
        {
            Control card = null;
            foreach (Control c in loginPanel.Controls) if (c.Name == "loginCard") card = c;
            if (card != null)
                card.Location = new Point(Math.Max(0, (loginPanel.ClientSize.Width - card.Width) / 2), Math.Max(0, (loginPanel.ClientSize.Height - card.Height) / 2));
        }

        private void DoLogin()
        {
            string server = (tbServer.Text ?? "").Trim().TrimEnd('/');
            string user = (tbUser.Text ?? "").Trim();
            string pass = tbPass.Text ?? "";
            if (!(server.StartsWith("http://") || server.StartsWith("https://")))
            {
                lblLoginErr.Text = "服务器地址需以 http:// 或 https:// 开头，例如 http://127.0.0.1:8095";
                return;
            }
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
            {
                lblLoginErr.Text = "请输入管理员账号和密码";
                return;
            }
            lblLoginErr.Text = "";
            btnLogin.Enabled = false;
            btnLogin.Text = "登录中...";
            Thread th = new Thread(delegate ()
            {
                try
                {
                    ApiClient a = new ApiClient(server);
                    a.Login(user, pass);
                    this.BeginInvoke((Action)delegate
                    {
                        api = a;
                        cfg.ServerBase = server;
                        cfg.Username = user;
                        cfg.RememberPassword = cbRemember.Checked;
                        cfg.Password = cbRemember.Checked ? pass : "";
                        AdminConfig.Save(cfg);
                        EnterMain();
                    });
                }
                catch (Exception ex)
                {
                    this.BeginInvoke((Action)delegate
                    {
                        btnLogin.Enabled = true;
                        btnLogin.Text = "登录管理端";
                        lblLoginErr.Text = ex.Message;
                    });
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        private void EnterMain()
        {
            loggedIn = true;
            btnLogin.Enabled = true;
            btnLogin.Text = "登录管理端";
            loginPanel.Visible = false;
            mainPanel.Visible = true;
            firstSnapshot = true;
            knownHelp.Clear();
            knownEnroll.Clear();
            knownClient.Clear();
            helpLastRemind.Clear();
            helpFormLoaded = false;
            RefreshSettingsUi();
            pollTimer.Interval = Math.Max(1, cfg.PollSeconds) * 1000;
            pollTimer.Start();
            SetStatus("已登录，正在加载...", false);
            StartPoll();
            if (tabs.SelectedTab == tabHelpForm) LoadHelpFormConfig();
            if (startMinimized)
            {
                startMinimized = false;
                this.WindowState = FormWindowState.Minimized;
                this.Hide();
            }
        }

        private void ApplyBrandUi()
        {
            try
            {
                this.Text = Brand.Name + " · " + Brand.Dept + "管理端";
                string title = Brand.Name + " · " + Brand.Dept + "管理端";
                if (lblLoginTitle != null) lblLoginTitle.Text = title;
                if (lblHeaderTitle != null) lblHeaderTitle.Text = title;
                if (lblLoginSub != null) lblLoginSub.Text = Brand.Company.Length > 0 ? (Brand.Company + " · 协助与接入提醒") : "员工发起协助 / 电脑自动注册 / MCP 授权 实时提醒";
                if (lblHeaderSub != null) lblHeaderSub.Text = Brand.Dept + " AI · 员工协助申请提醒 · 自动注册审核 · MCP 授权 · 协助会话";
                RefreshAutoStartUi();
                ApplyBrandIcon();
                UpdateTrayText();
            }
            catch { }
        }

        private void Logout()
        {
            loggedIn = false;
            polling = false;
            helpFormLoaded = false;
            pollTimer.Stop();
            if (activeToast != null) { try { activeToast.Close(); } catch { } activeToast = null; }
            tbPass.Text = "";
            mainPanel.Visible = false;
            loginPanel.Visible = true;
            loginPanel.BringToFront();
            CenterLoginCard();
            this.Show();
            this.Activate();
            UpdateTrayText();
        }

        // ------------------------------------------------------------------
        // Main UI build
        // ------------------------------------------------------------------
        private void BuildMainPanel()
        {
            mainPanel = new Panel();
            mainPanel.Dock = DockStyle.Fill;
            mainPanel.Visible = false;
            mainPanel.BackColor = Color.FromArgb(245, 247, 251);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            mainPanel.Controls.Add(root);

            // Header
            Panel header = new Panel();
            header.Dock = DockStyle.Fill;
            header.Size = new Size(1220, 66);
            header.BackColor = Color.FromArgb(18, 52, 92);
            root.Controls.Add(header, 0, 0);

            Label title = new Label();
            lblHeaderTitle = title;
            title.Text = Brand.Name + " · " + Brand.Dept + "管理端";
            title.Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.Location = new Point(20, 12);
            title.Size = new Size(600, 32);
            header.Controls.Add(title);

            Label sub = new Label();
            lblHeaderSub = sub;
            sub.Text = Brand.Dept + " AI · 员工协助申请提醒 · 自动注册审核 · MCP 授权 · 协助会话";
            sub.ForeColor = Color.FromArgb(190, 210, 235);
            sub.Location = new Point(22, 42);
            sub.Size = new Size(560, 20);
            header.Controls.Add(sub);

            btnRefreshMain = new Button();
            btnRefreshMain.Text = "立即刷新";
            btnRefreshMain.Location = new Point(800, 18);
            btnRefreshMain.Size = new Size(96, 30);
            btnRefreshMain.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnRefreshMain.FlatStyle = FlatStyle.Flat;
            btnRefreshMain.FlatAppearance.BorderColor = Color.FromArgb(120, 165, 220);
            btnRefreshMain.BackColor = Color.FromArgb(35, 82, 138);
            btnRefreshMain.ForeColor = Color.White;
            btnRefreshMain.Cursor = Cursors.Hand;
            btnRefreshMain.Click += delegate { StartPoll(); };
            header.Controls.Add(btnRefreshMain);

            Button btnWeb = new Button();
            btnWeb.Text = "打开网页后台";
            btnWeb.Location = new Point(906, 18);
            btnWeb.Size = new Size(118, 30);
            btnWeb.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnWeb.FlatStyle = FlatStyle.Flat;
            btnWeb.FlatAppearance.BorderColor = Color.FromArgb(120, 165, 220);
            btnWeb.BackColor = Color.FromArgb(35, 82, 138);
            btnWeb.ForeColor = Color.White;
            btnWeb.Cursor = Cursors.Hand;
            btnWeb.Click += delegate { OpenWebAdmin(); };
            header.Controls.Add(btnWeb);

            lblStatus = new Label();
            lblStatus.Text = "";
            lblStatus.ForeColor = Color.FromArgb(220, 235, 250);
            lblStatus.TextAlign = ContentAlignment.MiddleRight;
            lblStatus.Location = new Point(980, 14);
            lblStatus.Size = new Size(210, 40);
            lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            header.Controls.Add(lblStatus);

            // Stats
            FlowLayoutPanel stats = new FlowLayoutPanel();
            stats.Dock = DockStyle.Fill;
            stats.Padding = new Padding(12, 8, 12, 4);
            stats.BackColor = Color.FromArgb(245, 247, 251);
            root.Controls.Add(stats, 0, 1);
            AddStat(stats, "nodes_online", "在线节点", Color.FromArgb(6, 118, 71));
            AddStat(stats, "help_pending", "待处理协助", Color.FromArgb(180, 35, 24));
            AddStat(stats, "enrollments_pending", "待审核员工电脑", Color.FromArgb(181, 71, 8));
            AddStat(stats, "clients_pending", "待授权 MCP 电脑", Color.FromArgb(181, 71, 8));
            AddStat(stats, "clients_authorized", "已授权 MCP 电脑", Color.FromArgb(29, 78, 216));
            AddStat(stats, "active_sessions", "进行中会话", Color.FromArgb(60, 70, 90));

            // Tabs
            tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Font = new Font("Microsoft YaHei UI", 9.5f);
            root.Controls.Add(tabs, 0, 2);
            BuildHelpTab();
            BuildEnrollTab();
            BuildClientTab();
            BuildNodeTab();
            BuildSessionTab();
            BuildAuditTab();
            BuildHelpFormTab();
            BuildSettingsTab();
            tabs.SelectedIndexChanged += delegate
            {
                if (tabs.SelectedTab == tabHelpForm && !helpFormLoaded) LoadHelpFormConfig();
            };

            // Status bar
            lblLastRefresh = new Label();
            lblLastRefresh.Dock = DockStyle.Fill;
            lblLastRefresh.TextAlign = ContentAlignment.MiddleLeft;
            lblLastRefresh.BackColor = Color.FromArgb(235, 240, 247);
            lblLastRefresh.ForeColor = Color.FromArgb(90, 105, 125);
            lblLastRefresh.Padding = new Padding(12, 0, 0, 0);
            lblLastRefresh.Text = "未登录";
            root.Controls.Add(lblLastRefresh, 0, 3);

            this.Controls.Add(mainPanel);
            mainPanel.BringToFront();

            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = Math.Max(1, cfg.PollSeconds) * 1000;
            pollTimer.Tick += delegate { StartPoll(); };
        }

        private void AddStat(FlowLayoutPanel parent, string key, string title, Color color)
        {
            Panel p = new Panel();
            p.Size = new Size(176, 64);
            p.BackColor = Color.White;
            p.BorderStyle = BorderStyle.FixedSingle;
            p.Margin = new Padding(4, 3, 4, 3);
            Label num = new Label();
            num.Text = "-";
            num.Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold);
            num.ForeColor = color;
            num.Location = new Point(12, 4);
            num.Size = new Size(152, 34);
            p.Controls.Add(num);
            Label lab = new Label();
            lab.Text = title;
            lab.ForeColor = Color.FromArgb(100, 112, 128);
            lab.Location = new Point(14, 38);
            lab.Size = new Size(152, 20);
            p.Controls.Add(lab);
            parent.Controls.Add(p);
            statLabels[key] = num;
        }

        private TableLayoutPanel MakeTabLayout(TabPage page, int rows)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 1;
            t.RowCount = rows;
            t.Padding = new Padding(10);
            page.Controls.Add(t);
            return t;
        }

        private ListView MakeListView()
        {
            ListView lv = new ListView();
            lv.Dock = DockStyle.Fill;
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.MultiSelect = false;
            lv.HideSelection = false;
            lv.GridLines = true;
            lv.Font = new Font("Microsoft YaHei UI", 9f);
            lv.DoubleClick += delegate { };
            return lv;
        }

        private void AddColumns(ListView lv, string[] names, int[] widths)
        {
            for (int i = 0; i < names.Length; i++) lv.Columns.Add(names[i], widths[i]);
        }

        private FlowLayoutPanel MakeButtonBar(TableLayoutPanel parent, int row)
        {
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.FlowDirection = FlowDirection.LeftToRight;
            bar.Padding = new Padding(0, 6, 0, 0);
            bar.BackColor = Color.Transparent;
            parent.Controls.Add(bar, 0, row);
            return bar;
        }

        private Button MakeButton(string text, Color? back, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = false;
            b.Size = new Size(110, 30);
            b.Margin = new Padding(0, 0, 8, 0);
            if (back.HasValue)
            {
                b.BackColor = back.Value;
                b.ForeColor = Color.White;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
            }
            if (click != null) b.Click += click;
            return b;
        }

        private void BuildHelpTab()
        {
            TabPage page = new TabPage("待处理协助");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            TableLayoutPanel layout = MakeTabLayout(page, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            lvHelp = MakeListView();
            AddColumns(lvHelp, new string[] { "编号", "员工 / 部门", "电脑 / 节点", "在线", "主机 / IP", "申请时间", "问题类型", "问题描述" }, new int[] { 50, 120, 150, 50, 120, 110, 150, 230 });
            lvHelp.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                ListViewHitTestInfo hit = lvHelp.HitTest(e.Location);
                if (hit.Item != null && hit.Item.Tag is string) CopyHelpCommand((string)hit.Item.Tag);
            };
            layout.Controls.Add(lvHelp, 0, 0);
            FlowLayoutPanel bar = MakeButtonBar(layout, 1);
            btnHelpCopy = MakeButton("复制协助说明", Color.FromArgb(25, 90, 170), delegate { CopySelectedHelpCommand(); });
            btnHelpHandled = MakeButton("标记已处理", Color.FromArgb(6, 118, 71), delegate { MarkSelectedHelpHandled(); });
            bar.Controls.Add(btnHelpCopy);
            bar.Controls.Add(btnHelpHandled);
            Label hint = new Label();
            hint.Text = Brand.T("单击申请行或点「复制节点ID」→ 只复制节点ID，粘贴发给 WorkBuddy；运维中心 AI 会自动从后台拉取问题类型与描述并接入；处理完成后点「标记已处理」。");
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(100, 112, 128);
            hint.Margin = new Padding(8, 8, 0, 0);
            bar.Controls.Add(hint);
        }

        private void BuildEnrollTab()
        {
            TabPage page = new TabPage("员工电脑审核");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            TableLayoutPanel layout = MakeTabLayout(page, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            lvEnroll = MakeListView();
            AddColumns(lvEnroll, new string[] { "注册编号", "预分配节点", "主机名", "登录用户", "系统", "IP", "申请时间" }, new int[] { 110, 120, 170, 120, 190, 130, 130 });
            layout.Controls.Add(lvEnroll, 0, 0);
            FlowLayoutPanel bar = MakeButtonBar(layout, 1);
            btnEnrollApprove = MakeButton("允许接入", Color.FromArgb(6, 118, 71), delegate { ApproveSelectedEnrollment(); });
            btnEnrollReject = MakeButton("拒绝", Color.FromArgb(180, 35, 24), delegate { RejectSelectedEnrollment(); });
            bar.Controls.Add(btnEnrollApprove);
            bar.Controls.Add(btnEnrollReject);
            Label hint = new Label();
            hint.Text = "员工电脑运行 DeskOpsAgent.exe 后自动注册；允许接入后电脑端自动上线。";
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(100, 112, 128);
            hint.Margin = new Padding(8, 8, 0, 0);
            bar.Controls.Add(hint);
        }

        private void BuildClientTab()
        {
            TabPage page = new TabPage("MCP 授权");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            TableLayoutPanel layout = MakeTabLayout(page, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            lvClients = MakeListView();
            AddColumns(lvClients, new string[] { "认证编号", "电脑名", "主机指纹", "登录用户", "IP", "状态", "最近连接", "申请时间" }, new int[] { 110, 160, 105, 120, 120, 80, 110, 130 });
            lvClients.SelectedIndexChanged += delegate { UpdateClientButtons(); };
            layout.Controls.Add(lvClients, 0, 0);
            FlowLayoutPanel bar = MakeButtonBar(layout, 1);
            btnClientAuthorize = MakeButton("授权通过", Color.FromArgb(6, 118, 71), delegate { ClientActionSelected("authorize"); });
            btnClientReject = MakeButton("拒绝", Color.FromArgb(180, 35, 24), delegate { ClientActionSelected("reject"); });
            btnClientRevoke = MakeButton("吊销", Color.FromArgb(181, 71, 8), delegate { ClientActionSelected("revoke"); });
            btnClientBlacklist = MakeButton("拉黑", Color.FromArgb(180, 35, 24), delegate { ClientActionSelected("blacklist"); });
            btnClientUnblacklist = MakeButton("解除拉黑", Color.FromArgb(6, 118, 71), delegate { ClientActionSelected("unblacklist"); });
            btnClientDelete = MakeButton("删除", null, delegate { ClientActionSelected("delete"); });
            bar.Controls.Add(btnClientAuthorize);
            bar.Controls.Add(btnClientReject);
            bar.Controls.Add(btnClientRevoke);
            bar.Controls.Add(btnClientBlacklist);
            bar.Controls.Add(btnClientUnblacklist);
            bar.Controls.Add(btnClientDelete);
            Label hint = new Label();
            hint.Text = "未授权电脑不能调用 MCP；吊销可重新申请授权；拉黑后该电脑/机器指纹重跑脚本也会被拒绝，需先解除拉黑。";
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(100, 112, 128);
            hint.Margin = new Padding(8, 8, 0, 0);
            bar.Controls.Add(hint);
        }

        private void BuildNodeTab()
        {
            TabPage page = new TabPage("桌面节点");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            TableLayoutPanel layout = MakeTabLayout(page, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            lvNodes = MakeListView();
            AddColumns(lvNodes, new string[] { "节点 ID", "电脑名称", "员工 / 部门", "状态", "直管", "主机名", "IP", "主动申请协助" }, new int[] { 115, 145, 130, 55, 105, 135, 110, 95 });
            layout.Controls.Add(lvNodes, 0, 0);
            FlowLayoutPanel bar = MakeButtonBar(layout, 1);
            btnNodeCreate = MakeButton("新增节点", Color.FromArgb(25, 90, 170), delegate { CreateNode(); });
            btnNodeReset = MakeButton("重置接入码", null, delegate { ResetSelectedNodeToken(); });
            btnNodeDelete = MakeButton("删除节点", Color.FromArgb(180, 35, 24), delegate { DeleteSelectedNode(); });
            btnNodeDirect = MakeButton(Brand.T("设为/取消运维中心直管"), Color.FromArgb(109, 40, 217), delegate { ToggleSelectedNodeDirectManaged(); });
            btnNodeDirect.Size = new Size(160, 30);
            bar.Controls.Add(btnNodeCreate);
            bar.Controls.Add(btnNodeReset);
            bar.Controls.Add(btnNodeDirect);
            bar.Controls.Add(btnNodeDelete);
            Label hint = new Label();
            hint.Text = Brand.T("「运维中心直管」电脑免员工确认：AI 发起协助和敏感操作直接执行；可在员工端托盘菜单或此处切换。");
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(100, 112, 128);
            hint.Margin = new Padding(8, 8, 0, 0);
            bar.Controls.Add(hint);
        }

        private void BuildSessionTab()
        {
            TabPage page = new TabPage("协助会话");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            TableLayoutPanel layout = MakeTabLayout(page, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            lvSessions = MakeListView();
            AddColumns(lvSessions, new string[] { "会话 ID", "节点 / 员工", "发起人", "原因", "状态", "动作数", "创建时间", "剩余" }, new int[] { 150, 180, 100, 240, 90, 60, 125, 80 });
            ColumnHeader chResultHead = new ColumnHeader(); chResultHead.Text = "处理结果"; chResultHead.Width = 80;
            lvSessions.Columns.Add(chResultHead);
            lvSessions.MouseDoubleClick += delegate { OpenSelectedSessionRd(); };
            lvSessions.SelectedIndexChanged += delegate { UpdateSessionButtons(); };
            layout.Controls.Add(lvSessions, 0, 0);
            FlowLayoutPanel bar = MakeButtonBar(layout, 1);
            btnSessionRd = MakeButton("打开员工桌面（远程协助）", Color.FromArgb(6, 118, 71), delegate { OpenSelectedSessionRd(); });
            btnSessionResult = MakeButton("发送处理结果", Color.FromArgb(25, 90, 170), delegate { SendResultToSelectedSession(); });
            btnSessionClose = MakeButton("结束选中会话", Color.FromArgb(180, 35, 24), delegate { CloseSelectedSession(); });
            bar.Controls.Add(btnSessionRd);
            bar.Controls.Add(btnSessionResult);
            bar.Controls.Add(btnSessionClose);
            Label hint = new Label();
            hint.Text = "仅「协助中」会话可打开员工桌面；处理完成后请发送结果说明，员工端会弹窗展示。";
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(100, 112, 128);
            hint.Margin = new Padding(8, 8, 0, 0);
            bar.Controls.Add(hint);
        }

        private void BuildAuditTab()
        {
            TabPage page = new TabPage("审计查询");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            TableLayoutPanel layout = MakeTabLayout(page, 2);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            layout.Controls.Add(bar, 0, 0);
            tbAuditQ = new TextBox();
            tbAuditQ.Width = 230;
            tbAuditQ.Margin = new Padding(0, 5, 8, 0);
            bar.Controls.Add(tbAuditQ);
            cbAuditEvent = new ComboBox();
            cbAuditEvent.DropDownStyle = ComboBoxStyle.DropDownList;
            cbAuditEvent.Width = 150;
            cbAuditEvent.Margin = new Padding(0, 5, 8, 0);
            cbAuditEvent.Items.Add(new ComboItem("全部事件", ""));
            foreach (KeyValuePair<string, string> kv in eventLabels)
                cbAuditEvent.Items.Add(new ComboItem(kv.Value, kv.Key));
            cbAuditEvent.SelectedIndex = 0;
            bar.Controls.Add(cbAuditEvent);
            btnAuditSearch = MakeButton("查询", Color.FromArgb(25, 90, 170), delegate { SearchAudits(); });
            bar.Controls.Add(btnAuditSearch);
            lvAudits = MakeListView();
            AddColumns(lvAudits, new string[] { "时间", "事件", "操作者", "对象", "详情" }, new int[] { 130, 140, 100, 130, 520 });
            layout.Controls.Add(lvAudits, 0, 1);
        }

        private void BuildHelpFormTab()
        {
            TabPage page = new TabPage("问题类型/表单");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            tabHelpForm = page;
            TableLayoutPanel layout = MakeTabLayout(page, 3);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 270));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

            Panel top = new Panel();
            top.Dock = DockStyle.Fill;
            top.BackColor = Color.FromArgb(248, 250, 253);
            layout.Controls.Add(top, 0, 0);

            Label title = new Label();
            title.Text = Brand.T("员工端「申请运维中心 AI 协助」弹窗配置（保存在服务端，员工下次打开弹窗即生效）");
            title.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            title.Location = new Point(16, 10);
            title.AutoSize = true;
            top.Controls.Add(title);

            int y = 42;
            AddSettingLabel(top, "弹窗标题", 16, y);
            tbHfTitle = new TextBox(); tbHfTitle.Location = new Point(130, y - 4); tbHfTitle.Width = 520; top.Controls.Add(tbHfTitle); y += 34;
            AddSettingLabel(top, "顶部提示语", 16, y);
            tbHfPrompt = new TextBox(); tbHfPrompt.Location = new Point(130, y - 4); tbHfPrompt.Width = 820; top.Controls.Add(tbHfPrompt); y += 34;
            AddSettingLabel(top, "描述框标题", 16, y);
            tbHfDescLabel = new TextBox(); tbHfDescLabel.Location = new Point(130, y - 4); tbHfDescLabel.Width = 300; top.Controls.Add(tbHfDescLabel); y += 34;
            AddSettingLabel(top, "底部提示", 16, y);
            tbHfTip = new TextBox(); tbHfTip.Location = new Point(130, y - 4); tbHfTip.Width = 820; top.Controls.Add(tbHfTip); y += 34;

            cbHfDescEnabled = new CheckBox(); cbHfDescEnabled.Text = "显示问题描述输入框"; cbHfDescEnabled.AutoSize = true; cbHfDescEnabled.Location = new Point(130, y); top.Controls.Add(cbHfDescEnabled);
            cbHfDescRequired = new CheckBox(); cbHfDescRequired.Text = "问题描述必填"; cbHfDescRequired.AutoSize = true; cbHfDescRequired.Location = new Point(300, y); top.Controls.Add(cbHfDescRequired);
            cbHfOtherReq = new CheckBox(); cbHfOtherReq.Text = "标记为「需描述」的类型必须填写"; cbHfOtherReq.AutoSize = true; cbHfOtherReq.Location = new Point(440, y); top.Controls.Add(cbHfOtherReq);
            btnHfSave = MakeButton("保存表单设置", Color.FromArgb(25, 90, 170), delegate { SaveHelpFormSettings(); });
            btnHfSave.Location = new Point(700, y - 4);
            btnHfSave.Size = new Size(120, 30);
            top.Controls.Add(btnHfSave);

            y += 36;
            AddSettingLabel(top, "授权文案", 16, y);
            tbHfConsent = new TextBox(); tbHfConsent.Location = new Point(130, y - 4); tbHfConsent.Width = 690; top.Controls.Add(tbHfConsent);
            cbHfConsentRequired = new CheckBox(); cbHfConsentRequired.Text = "要求员工勾选远程协助授权"; cbHfConsentRequired.AutoSize = true; cbHfConsentRequired.Location = new Point(834, y); top.Controls.Add(cbHfConsentRequired);

            lvHelpTypes = MakeListView();
            AddColumns(lvHelpTypes, new string[] { "ID", "问题类型名称", "启用", "需填描述", "排序" }, new int[] { 60, 520, 80, 100, 80 });
            layout.Controls.Add(lvHelpTypes, 0, 1);

            FlowLayoutPanel bar = MakeButtonBar(layout, 2);
            btnHelpTypeAdd = MakeButton("新增类型", Color.FromArgb(6, 118, 71), delegate { AddHelpType(); });
            btnHelpTypeEdit = MakeButton("编辑选中", Color.FromArgb(25, 90, 170), delegate { EditHelpType(); });
            btnHelpTypeToggle = MakeButton("启用/停用", null, delegate { ToggleHelpType(); });
            btnHelpTypeDelete = MakeButton("删除选中", Color.FromArgb(180, 35, 24), delegate { DeleteHelpType(); });
            btnHelpTypeRefresh = MakeButton("刷新配置", null, delegate { LoadHelpFormConfig(); });
            bar.Controls.Add(btnHelpTypeAdd);
            bar.Controls.Add(btnHelpTypeEdit);
            bar.Controls.Add(btnHelpTypeToggle);
            bar.Controls.Add(btnHelpTypeDelete);
            bar.Controls.Add(btnHelpTypeRefresh);
            Label hint = new Label();
            hint.Text = "问题类型与弹窗文案均由后台控制；删除后员工端不再显示，历史申请记录不受影响。";
            hint.AutoSize = true;
            hint.ForeColor = Color.FromArgb(100, 112, 128);
            hint.Margin = new Padding(8, 8, 0, 0);
            bar.Controls.Add(hint);
        }

        private void LoadHelpFormConfig()
        {
            if (!loggedIn || api == null) return;
            SetStatus("正在加载员工端表单配置…", false);
            Thread th = new Thread(delegate ()
            {
                try
                {
                    Dictionary<string, object> data = api.GetHelpForm();
                    this.BeginInvoke((Action)delegate
                    {
                        helpFormLoaded = true;
                        ApplyHelpForm(data);
                        SetStatus("员工端表单配置已加载", false);
                    });
                }
                catch (ApiException ex)
                {
                    this.BeginInvoke((Action)delegate
                    {
                        if (ex.StatusCode == 401) { Logout(); return; }
                        helpFormLoaded = false;
                        SetStatus("加载表单配置失败：" + ex.Message, true);
                    });
                }
                catch (Exception ex)
                {
                    this.BeginInvoke((Action)delegate
                    {
                        helpFormLoaded = false;
                        SetStatus("加载表单配置失败：" + ex.Message, true);
                    });
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        private void ApplyHelpForm(Dictionary<string, object> data)
        {
            if (data == null) return;
            tbHfTitle.Text = Str(data, "title", "");
            tbHfPrompt.Text = Str(data, "prompt", "");
            tbHfDescLabel.Text = Str(data, "desc_label", "");
            tbHfTip.Text = Str(data, "tip", "");
            cbHfDescEnabled.Checked = AdminConfig.Bool(data, "desc_enabled", true);
            cbHfDescRequired.Checked = AdminConfig.Bool(data, "desc_required", false);
            cbHfOtherReq.Checked = AdminConfig.Bool(data, "other_require_desc", true);
            if (tbHfConsent != null) tbHfConsent.Text = Str(data, "consent_text", "");
            if (cbHfConsentRequired != null) cbHfConsentRequired.Checked = AdminConfig.Bool(data, "consent_required", true);
            helpTypes = AdminConfig.DictList(data, "types");
            RenderHelpTypes();
        }

        private void RenderHelpTypes()
        {
            lvHelpTypes.BeginUpdate();
            lvHelpTypes.Items.Clear();
            foreach (Dictionary<string, object> t in helpTypes)
            {
                string id = Str(t, "id", "");
                ListViewItem it = new ListViewItem(id);
                it.Tag = id;
                it.SubItems.Add(Str(t, "name", ""));
                it.SubItems.Add(AdminConfig.Bool(t, "enabled", false) ? "启用" : "停用");
                it.SubItems.Add(AdminConfig.Bool(t, "requires_desc", false) ? "是" : "否");
                it.SubItems.Add(Str(t, "sort_order", ""));
                if (!AdminConfig.Bool(t, "enabled", false)) it.ForeColor = Color.FromArgb(140, 140, 140);
                lvHelpTypes.Items.Add(it);
            }
            lvHelpTypes.EndUpdate();
            if (lvHelpTypes.Items.Count == 0)
            {
                ListViewItem it = new ListViewItem("当前没有问题类型，请点「新增类型」");
                it.ForeColor = Color.FromArgb(120, 130, 140);
                lvHelpTypes.Items.Add(it);
            }
        }

        private void SaveHelpFormSettings()
        {
            string title = tbHfTitle.Text.Trim();
            string prompt = tbHfPrompt.Text.Trim();
            if (title.Length == 0 || prompt.Length == 0) { MessageBox.Show("弹窗标题和顶部提示语不能为空。", "提示"); return; }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["title"] = title;
            body["prompt"] = prompt;
            body["desc_label"] = tbHfDescLabel.Text.Trim();
            body["tip"] = tbHfTip.Text.Trim();
            body["desc_enabled"] = cbHfDescEnabled.Checked;
            body["desc_required"] = cbHfDescRequired.Checked;
            body["other_require_desc"] = cbHfOtherReq.Checked;
            body["consent_text"] = tbHfConsent != null ? tbHfConsent.Text.Trim() : "";
            body["consent_required"] = cbHfConsentRequired != null && cbHfConsentRequired.Checked;
            try
            {
                Dictionary<string, object> data = api.SaveHelpForm(body);
                ApplyHelpForm(data);
                SetStatus("员工端弹窗设置已保存，员工下次打开弹窗即生效", false);
                MessageBox.Show("表单设置已保存，员工端下次打开申请弹窗时生效。", "提示");
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode == 401) { Logout(); return; }
                MessageBox.Show("保存失败：" + ex.Message, "提示");
            }
            catch (Exception ex) { MessageBox.Show("保存失败：" + ex.Message, "提示"); }
        }

        private Dictionary<string, object> SelectedHelpType()
        {
            if (lvHelpTypes.SelectedItems.Count == 0) return null;
            string id = lvHelpTypes.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(id)) return null;
            foreach (Dictionary<string, object> t in helpTypes) if (Str(t, "id", "") == id) return t;
            return null;
        }

        private void AddHelpType()
        {
            int maxSort = 0;
            foreach (Dictionary<string, object> t in helpTypes) maxSort = Math.Max(maxSort, AdminConfig.Int(t, "sort_order", 0));
            using (HelpTypeEditForm f = new HelpTypeEditForm("新增问题类型", "", true, false, maxSort + 10))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Dictionary<string, object> data = api.CreateHelpType(f.TbName.Text.Trim(), f.CbEnabled.Checked, f.CbReqDesc.Checked, (int)f.NumSort.Value);
                    helpFormLoaded = true;
                    ApplyHelpForm(data);
                    SetStatus("已新增问题类型：" + f.TbName.Text.Trim(), false);
                }
                catch (ApiException ex)
                {
                    if (ex.StatusCode == 401) { Logout(); return; }
                    MessageBox.Show("新增失败：" + ex.Message, "提示");
                }
                catch (Exception ex) { MessageBox.Show("新增失败：" + ex.Message, "提示"); }
            }
        }

        private void EditHelpType()
        {
            Dictionary<string, object> t = SelectedHelpType();
            if (t == null) { MessageBox.Show("请先选中一条问题类型", "提示"); return; }
            using (HelpTypeEditForm f = new HelpTypeEditForm("编辑问题类型", Str(t, "name", ""), AdminConfig.Bool(t, "enabled", true), AdminConfig.Bool(t, "requires_desc", false), AdminConfig.Int(t, "sort_order", 0)))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Dictionary<string, object> data = api.UpdateHelpType(Long(t, "id", 0), f.TbName.Text.Trim(), f.CbEnabled.Checked, f.CbReqDesc.Checked, (int)f.NumSort.Value);
                    helpFormLoaded = true;
                    ApplyHelpForm(data);
                    SetStatus("问题类型已保存", false);
                }
                catch (ApiException ex)
                {
                    if (ex.StatusCode == 401) { Logout(); return; }
                    MessageBox.Show("保存失败：" + ex.Message, "提示");
                }
                catch (Exception ex) { MessageBox.Show("保存失败：" + ex.Message, "提示"); }
            }
        }

        private void ToggleHelpType()
        {
            Dictionary<string, object> t = SelectedHelpType();
            if (t == null) { MessageBox.Show("请先选中一条问题类型", "提示"); return; }
            bool enabled = !AdminConfig.Bool(t, "enabled", true);
            try
            {
                Dictionary<string, object> data = api.UpdateHelpType(Long(t, "id", 0), Str(t, "name", ""), enabled, AdminConfig.Bool(t, "requires_desc", false), AdminConfig.Int(t, "sort_order", 0));
                helpFormLoaded = true;
                ApplyHelpForm(data);
                SetStatus(enabled ? "已启用该问题类型" : "已停用该问题类型", false);
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode == 401) { Logout(); return; }
                MessageBox.Show("操作失败：" + ex.Message, "提示");
            }
            catch (Exception ex) { MessageBox.Show("操作失败：" + ex.Message, "提示"); }
        }

        private void DeleteHelpType()
        {
            Dictionary<string, object> t = SelectedHelpType();
            if (t == null) { MessageBox.Show("请先选中一条问题类型", "提示"); return; }
            if (MessageBox.Show("确认删除问题类型「" + Str(t, "name", "") + "」？删除后员工端不再显示，历史申请记录不受影响。", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                Dictionary<string, object> data = api.DeleteHelpType(Long(t, "id", 0));
                helpFormLoaded = true;
                ApplyHelpForm(data);
                SetStatus("问题类型已删除", false);
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode == 401) { Logout(); return; }
                MessageBox.Show("删除失败：" + ex.Message, "提示");
            }
            catch (Exception ex) { MessageBox.Show("删除失败：" + ex.Message, "提示"); }
        }

        private void BuildSettingsTab()
        {
            TabPage page = new TabPage("设置");
            page.BackColor = Color.White;
            tabs.TabPages.Add(page);
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.AutoScroll = true;
            page.Controls.Add(p);

            Label l0 = new Label();
            l0.Text = "管理端设置（保存在本机 %LOCALAPPDATA%\\DeskOpsAdmin，密码用 DPAPI 加密）";
            l0.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            l0.Location = new Point(20, 18);
            l0.AutoSize = true;
            p.Controls.Add(l0);

            int y = 58;
            AddSettingLabel(p, "服务器地址（修改后需退出重新登录）", 20, y); y += 22;
            tbSetServer = new TextBox(); tbSetServer.Location = new Point(20, y); tbSetServer.Width = 360; p.Controls.Add(tbSetServer); y += 42;
            AddSettingLabel(p, "管理员账号", 20, y); y += 22;
            tbSetUser = new TextBox(); tbSetUser.Location = new Point(20, y); tbSetUser.Width = 360; p.Controls.Add(tbSetUser); y += 42;

            AddSettingLabel(p, "自动刷新间隔（秒，1-60）", 20, y); y += 22;
            numPoll = new NumericUpDown(); numPoll.Minimum = 1; numPoll.Maximum = 60; numPoll.Location = new Point(20, y); numPoll.Width = 100; p.Controls.Add(numPoll); y += 38;

            AddSettingLabel(p, "未处理协助重复提醒（分钟，0=不重复）", 20, y); y += 22;
            numRepeat = new NumericUpDown(); numRepeat.Minimum = 0; numRepeat.Maximum = 240; numRepeat.Location = new Point(20, y); numRepeat.Width = 100; p.Controls.Add(numRepeat); y += 42;

            AddSettingLabel(p, "开机自启（勾选后保存，同步服务端运行设置与 Windows 当前用户启动项）", 20, y); y += 22;
            cbAutoStart = new CheckBox(); cbAutoStart.Text = "随 Windows 登录自动启动管理端（以托盘方式运行）"; cbAutoStart.AutoSize = true; cbAutoStart.Location = new Point(20, y); p.Controls.Add(cbAutoStart); y += 28;
            Label autoHint = new Label();
            autoHint.Text = "开启后以 --minimized 启动驻留托盘；网页后台「运行设置」也会同步显示该状态。";
            autoHint.ForeColor = Color.FromArgb(100, 112, 128);
            autoHint.Location = new Point(38, y);
            autoHint.AutoSize = true;
            p.Controls.Add(autoHint); y += 34;

            cbSound = new CheckBox(); cbSound.Text = "新协助申请时播放提示音"; cbSound.AutoSize = true; cbSound.Location = new Point(20, y); p.Controls.Add(cbSound); y += 28;
            cbPopup = new CheckBox(); cbPopup.Text = "新协助申请时在屏幕右下角弹出提醒卡片"; cbPopup.AutoSize = true; cbPopup.Location = new Point(20, y); p.Controls.Add(cbPopup); y += 28;
            cbTray = new CheckBox(); cbTray.Text = "点击关闭窗口时最小化到托盘（继续接收提醒）"; cbTray.AutoSize = true; cbTray.Location = new Point(20, y); p.Controls.Add(cbTray); y += 40;

            Button btnSave = MakeButton("保存设置", Color.FromArgb(25, 90, 170), delegate { SaveSettings(); });
            btnSave.Location = new Point(20, y);
            p.Controls.Add(btnSave);
            Button btnLogout = MakeButton("退出登录", null, delegate { Logout(); });
            btnLogout.Location = new Point(138, y);
            p.Controls.Add(btnLogout);
            Button btnWeb2 = MakeButton("打开网页后台", null, delegate { OpenWebAdmin(); });
            btnWeb2.Location = new Point(256, y);
            p.Controls.Add(btnWeb2);
            y += 44;

            Label tip = new Label();
            tip.Text = "提醒渠道：管理端弹窗/托盘气泡/提示音 + 服务端按网页后台「通知渠道配置」启用的钉钉/企业微信/飞书/邮件（两边互为兜底）。\r\n" +
                       "品牌 Logo、通知渠道、能力包规则集、帮助申请表单均在网页后台管理；能力包需员工端点击「接收并使用」确认后才生效。";
            tip.ForeColor = Color.FromArgb(100, 112, 128);
            tip.Location = new Point(20, y);
            tip.Size = new Size(760, 60);
            p.Controls.Add(tip);
        }

        private void AddSettingLabel(Panel p, string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.AutoSize = true;
            p.Controls.Add(l);
        }

        public class ComboItem
        {
            public string Text, Value;
            public ComboItem(string t, string v) { Text = t; Value = v; }
            public override string ToString() { return Text; }
        }

        private void RefreshSettingsUi()
        {
            tbSetServer.Text = cfg.ServerBase;
            tbSetUser.Text = cfg.Username;
            numPoll.Value = Math.Max(1, Math.Min(60, cfg.PollSeconds));
            numRepeat.Value = Math.Max(0, Math.Min(240, cfg.RepeatMinutes));
            cbSound.Checked = cfg.SoundEnabled;
            cbPopup.Checked = cfg.PopupEnabled;
            cbTray.Checked = cfg.MinimizeToTray;
            RefreshAutoStartUi();
        }

        private void RefreshAutoStartUi()
        {
            bool on = Brand.AdminAutostart;
            if (cbAutoStart != null)
            {
                cbAutoStart.Checked = on;
                cbAutoStart.Text = "随 Windows 登录自动启动管理端（当前：" + (on ? "已开启" : "已关闭") + "）";
            }
        }

        private void ApplyBrandIcon()
        {
            try
            {
                if (Brand.LogoUrl == brandIconUrl) return;
                brandIconUrl = Brand.LogoUrl;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    Icon ic = Brand.FetchLogoIcon();
                    try
                    {
                        this.BeginInvoke((Action)delegate
                        {
                            brandIcon = ic;
                            Icon use = brandIcon != null ? brandIcon : appIcon;
                            try { this.Icon = use; } catch { }
                            if (tray != null) tray.Icon = use;
                        });
                    }
                    catch { }
                });
            }
            catch { }
        }

        /// <summary>修改管理端开机自启：同步服务端运行设置 + 当前 Windows 用户启动项。</summary>
        private bool SetAdminAutoStart(bool enabled, bool interactive)
        {
            if (!loggedIn || api == null)
            {
                if (interactive) MessageBox.Show("请先登录管理端后再设置开机自启。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshAutoStartUi();
                return false;
            }
            bool old = Brand.AdminAutostart;
            if (old != enabled)
            {
                try
                {
                    api.UpdateRuntimeSettings(enabled);
                }
                catch (ApiException ex)
                {
                    if (ex.StatusCode == 401) { Logout(); return false; }
                    if (interactive) MessageBox.Show("开机启动配置同步失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    SetStatus("开机启动配置同步失败：" + ex.Message, true);
                    RefreshAutoStartUi();
                    return false;
                }
                catch (Exception ex)
                {
                    if (interactive) MessageBox.Show("开机启动配置同步失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    SetStatus("开机启动配置同步失败：" + ex.Message, true);
                    RefreshAutoStartUi();
                    return false;
                }
            }
            Brand.AdminAutostart = enabled;
            lastAutoStartApplied = enabled;
            AdminConfig.ApplyAutoStart(enabled);
            cfg.AutoStart = enabled;
            AdminConfig.Save(cfg);
            bool actual = AdminConfig.IsAutoStartEnabled();
            RefreshAutoStartUi();
            if (enabled != actual)
            {
                if (interactive) MessageBox.Show(enabled ? "写入 Windows 启动项失败，请检查当前用户权限后重试。" : "移除 Windows 启动项失败，请检查当前用户权限后重试。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SetStatus("开机自启写入失败", true);
                return false;
            }
            if (interactive)
            {
                string msg = enabled ? "管理端开机自启已开启，下次登录 Windows 将自动以托盘方式启动。" : "管理端开机自启已关闭。";
                SetStatus(msg, false);
                MessageBox.Show(msg, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return true;
        }

        private void SaveSettings()
        {
            cfg.ServerBase = (tbSetServer.Text ?? "").Trim().TrimEnd('/');
            cfg.PollSeconds = (int)numPoll.Value;
            cfg.RepeatMinutes = (int)numRepeat.Value;
            cfg.SoundEnabled = cbSound.Checked;
            cfg.PopupEnabled = cbPopup.Checked;
            cfg.MinimizeToTray = cbTray.Checked;
            bool wantAutoStart = cbAutoStart != null && cbAutoStart.Checked;
            if (!SetAdminAutoStart(wantAutoStart, false)) return;
            AdminConfig.Save(cfg);
            pollTimer.Interval = cfg.PollSeconds * 1000;
            MessageBox.Show("设置已保存，开机启动已同步为：" + (Brand.AdminAutostart ? "开启" : "关闭") + "。修改服务器地址后请退出登录再重新登录。", "提示");
        }

        // ------------------------------------------------------------------
        // Polling & rendering
        // ------------------------------------------------------------------
        private void StartPoll()
        {
            if (!loggedIn || polling || api == null) return;
            polling = true;
            Thread th = new Thread(delegate ()
            {
                try
                {
                    Dictionary<string, object> data = api.Overview();
                    this.BeginInvoke((Action)delegate
                    {
                        try { ApplyOverview(data); } catch (Exception ex) { SetStatus("解析失败：" + ex.Message, true); }
                        polling = false;
                    });
                }
                catch (ApiException ex)
                {
                    this.BeginInvoke((Action)delegate
                    {
                        polling = false;
                        if (ex.StatusCode == 401) { SetStatus("登录已过期，请重新登录", true); Logout(); }
                        else
                        {
                            SetStatus("连接失败：" + ex.Message, true);
                            lblLastRefresh.Text = "最后刷新：" + DateTime.Now.ToString("HH:mm:ss") + " · 连接异常，自动重试中";
                        }
                    });
                }
                catch (Exception ex)
                {
                    this.BeginInvoke((Action)delegate
                    {
                        polling = false;
                        SetStatus("异常：" + ex.Message, true);
                    });
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        private void SetStatus(string text, bool warn)
        {
            lblStatus.Text = text;
            lblStatus.ForeColor = warn ? Color.FromArgb(255, 210, 190) : Color.FromArgb(220, 235, 250);
            lblLastRefresh.Text = "最后刷新：" + DateTime.Now.ToString("HH:mm:ss") + (warn ? " · " + text : " · 运行正常");
        }

        private void ApplyOverview(Dictionary<string, object> data)
        {
            Dictionary<string, object> stats = null;
            object stObj;
            if (data.TryGetValue("stats", out stObj)) stats = stObj as Dictionary<string, object>;
            if (stats == null) stats = new Dictionary<string, object>();

            object brandObj;
            if (data.TryGetValue("brand", out brandObj) && brandObj is Dictionary<string, object>)
            {
                Brand.ApplyBrandDict((Dictionary<string, object>)brandObj);
                ApplyBrandUi();
            }
            object runtimeObj;
            if (data.TryGetValue("runtime_settings", out runtimeObj) && runtimeObj is Dictionary<string, object>)
            {
                Dictionary<string, object> rs = (Dictionary<string, object>)runtimeObj;
                bool adminAuto = AdminConfig.Bool(rs, "admin_autostart", Brand.AdminAutostart);
                if (!lastAutoStartApplied.HasValue || lastAutoStartApplied.Value != adminAuto)
                {
                    Brand.AdminAutostart = adminAuto;
                    AdminConfig.ApplyAutoStart(adminAuto);
                    lastAutoStartApplied = adminAuto;
                    cfg.AutoStart = adminAuto;
                    try { AdminConfig.Save(cfg); } catch { }
                    RefreshAutoStartUi();
                }
            }

            SetStat("nodes_online", AdminConfig.Int(stats, "nodes_online", 0) + " / " + AdminConfig.Int(stats, "nodes_total", 0));
            SetStat("help_pending", AdminConfig.Int(stats, "help_pending", 0).ToString());
            SetStat("enrollments_pending", AdminConfig.Int(stats, "enrollments_pending", 0).ToString());
            SetStat("clients_pending", AdminConfig.Int(stats, "clients_pending", 0).ToString());
            SetStat("clients_authorized", AdminConfig.Int(stats, "clients_authorized", 0).ToString());
            SetStat("active_sessions", AdminConfig.Int(stats, "active_sessions", 0).ToString());

            helpList = AdminConfig.DictList(data, "help_requests");
            enrollList = AdminConfig.DictList(data, "enrollments");
            clientList = AdminConfig.DictList(data, "clients");
            nodeList = AdminConfig.DictList(data, "nodes");
            sessionList = AdminConfig.DictList(data, "sessions");

            RenderHelp();
            RenderEnroll();
            RenderClients();
            RenderNodes();
            RenderSessions();
            UpdateTrayText();
            HandleNotifications();
            lblLastRefresh.Text = "最后刷新：" + DateTime.Now.ToString("HH:mm:ss") + " · 运行正常";
        }

        private void SetStat(string key, string text)
        {
            Label l;
            if (statLabels.TryGetValue(key, out l)) l.Text = text;
        }

        private string Str(Dictionary<string, object> d, string k, string def) { return AdminConfig.Str(d, k, def); }
        private long Long(Dictionary<string, object> d, string k, long def) { return AdminConfig.Long(d, k, def); }

        private string FmtTime(long ts)
        {
            if (ts <= 0) return "-";
            try { return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(ts).ToLocalTime().ToString("MM-dd HH:mm:ss"); }
            catch { return "-"; }
        }
        private string Ago(long ts)
        {
            if (ts <= 0) return "从未";
            long s = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds - ts;
            if (s < 0) s = 0;
            if (s < 60) return s + " 秒前";
            if (s < 3600) return (s / 60) + " 分钟前";
            if (s < 86400) return (s / 3600) + " 小时前";
            return (s / 86400) + " 天前";
        }

        private string SelectedKey(ListView lv)
        {
            if (lv.SelectedItems.Count == 0) return "";
            return lv.SelectedItems[0].Tag as string ?? "";
        }

        private void RestoreSelection(ListView lv, string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            foreach (ListViewItem it in lv.Items)
            {
                if ((it.Tag as string) == key) { it.Selected = true; it.EnsureVisible(); return; }
            }
        }

        private void RenderHelp()
        {
            string sel = SelectedKey(lvHelp);
            lvHelp.BeginUpdate();
            lvHelp.Items.Clear();
            foreach (Dictionary<string, object> h in helpList)
            {
                string id = Str(h, "id", "");
                string who = (Str(h, "employee_name", "") + (Str(h, "department", "") != "" ? " / " + Str(h, "department", "") : "")).Trim(' ', '/');
                string online = AdminConfig.Bool(h, "online", false) ? "在线" : "离线";
                ListViewItem it = new ListViewItem(id);
                it.Tag = id;
                it.SubItems.Add(who == "" ? "-" : who);
                it.SubItems.Add(Str(h, "name", "") + " / " + Str(h, "node_id", ""));
                it.SubItems.Add(online);
                it.SubItems.Add((Str(h, "hostname", "") + " / " + Str(h, "ip", "")).Trim(' ', '/'));
                it.SubItems.Add(Ago(Long(h, "created_at", 0)));
                it.SubItems.Add(Str(h, "problem_type", "") == "" ? "未选择" : Str(h, "problem_type", ""));
                it.SubItems.Add(Str(h, "note", ""));
                if (online == "离线") it.ForeColor = Color.FromArgb(150, 150, 150);
                lvHelp.Items.Add(it);
            }
            lvHelp.EndUpdate();
            RestoreSelection(lvHelp, sel);
            if (lvHelp.Items.Count == 0)
            {
                ListViewItem it = new ListViewItem("当前没有待处理的员工协助申请");
                it.ForeColor = Color.FromArgb(120, 130, 140);
                lvHelp.Items.Add(it);
            }
            bool hasSel = lvHelp.SelectedItems.Count > 0 && (lvHelp.SelectedItems[0].Tag is string);
            btnHelpCopy.Enabled = hasSel;
            btnHelpHandled.Enabled = hasSel;
        }

        private void RenderEnroll()
        {
            string sel = SelectedKey(lvEnroll);
            lvEnroll.BeginUpdate();
            lvEnroll.Items.Clear();
            foreach (Dictionary<string, object> e in enrollList)
            {
                if (Str(e, "status", "") != "pending") continue;
                string id = Str(e, "reg_id", "");
                ListViewItem it = new ListViewItem(id);
                it.Tag = id;
                it.SubItems.Add(Str(e, "node_id", ""));
                it.SubItems.Add(Str(e, "hostname", ""));
                it.SubItems.Add(Str(e, "username", ""));
                it.SubItems.Add(Str(e, "os", ""));
                it.SubItems.Add(Str(e, "ip", ""));
                it.SubItems.Add(Ago(Long(e, "created_at", 0)));
                lvEnroll.Items.Add(it);
            }
            lvEnroll.EndUpdate();
            RestoreSelection(lvEnroll, sel);
            if (lvEnroll.Items.Count == 0)
            {
                ListViewItem it = new ListViewItem("暂无待审核的员工电脑");
                it.ForeColor = Color.FromArgb(120, 130, 140);
                lvEnroll.Items.Add(it);
            }
            bool hasSel = lvEnroll.SelectedItems.Count > 0 && (lvEnroll.SelectedItems[0].Tag is string);
            btnEnrollApprove.Enabled = hasSel;
            btnEnrollReject.Enabled = hasSel;
        }

        private void RenderClients()
        {
            string sel = SelectedKey(lvClients);
            lvClients.BeginUpdate();
            lvClients.Items.Clear();
            foreach (Dictionary<string, object> c in clientList)
            {
                string id = Str(c, "client_id", "");
                ListViewItem it = new ListViewItem(id);
                it.Tag = id;
                it.SubItems.Add(Str(c, "hostname", ""));
                string mid = Str(c, "machine_id", "");
                it.SubItems.Add(mid.Length > 12 ? mid.Substring(0, 12) + "…" : (mid.Length > 0 ? mid : "-"));
                it.SubItems.Add(Str(c, "username", ""));
                it.SubItems.Add(Str(c, "ip", ""));
                string st = Str(c, "status", "");
                it.SubItems.Add(st == "pending" ? "待授权" : st == "authorized" ? "已授权" : st == "rejected" ? "已拒绝" : st == "revoked" ? "已吊销" : st == "blacklisted" ? "已拉黑" : st);
                it.SubItems.Add(Ago(Long(c, "last_seen", 0)));
                it.SubItems.Add(FmtTime(Long(c, "created_at", 0)));
                if (st == "authorized") it.ForeColor = Color.FromArgb(6, 118, 71);
                else if (st == "pending") it.ForeColor = Color.FromArgb(181, 71, 8);
                else if (st == "blacklisted") it.ForeColor = Color.FromArgb(180, 35, 24);
                lvClients.Items.Add(it);
            }
            lvClients.EndUpdate();
            RestoreSelection(lvClients, sel);
            if (lvClients.Items.Count == 0)
            {
                ListViewItem it = new ListViewItem("暂无电脑接入记录");
                it.ForeColor = Color.FromArgb(120, 130, 140);
                lvClients.Items.Add(it);
            }
            UpdateClientButtons();
        }

        private void UpdateClientButtons()
        {
            Dictionary<string, object> c = SelectedDict(lvClients, clientList, "client_id");
            bool hasSel = c != null;
            string st = c != null ? Str(c, "status", "") : "";
            if (btnClientAuthorize != null) btnClientAuthorize.Enabled = hasSel && (st == "pending" || st == "revoked" || st == "rejected");
            if (btnClientReject != null) btnClientReject.Enabled = hasSel && st == "pending";
            if (btnClientRevoke != null) btnClientRevoke.Enabled = hasSel && (st == "authorized" || st == "pending");
            if (btnClientBlacklist != null) btnClientBlacklist.Enabled = hasSel && st != "blacklisted";
            if (btnClientUnblacklist != null) btnClientUnblacklist.Enabled = hasSel && st == "blacklisted";
            if (btnClientDelete != null) btnClientDelete.Enabled = hasSel;
        }

        private void RenderNodes()
        {
            string sel = SelectedKey(lvNodes);
            lvNodes.BeginUpdate();
            lvNodes.Items.Clear();
            foreach (Dictionary<string, object> n in nodeList)
            {
                string id = Str(n, "node_id", "");
                ListViewItem it = new ListViewItem(id);
                it.Tag = id;
                it.SubItems.Add(Str(n, "name", ""));
                string who = Str(n, "employee_name", "") + (Str(n, "department", "") != "" ? " / " + Str(n, "department", "") : "");
                it.SubItems.Add(who.Trim(' ', '/'));
                bool online = AdminConfig.Bool(n, "online", false);
                it.SubItems.Add(online ? "在线" : "离线");
                bool direct = AdminConfig.Bool(n, "direct_managed", false);
                it.SubItems.Add(direct ? "直管（免确认）" : "-");
                it.SubItems.Add(Str(n, "hostname", ""));
                it.SubItems.Add(Str(n, "ip", ""));
                it.SubItems.Add(AdminConfig.Bool(n, "help_requested", false) ? "是" : "-");
                it.ForeColor = online ? Color.FromArgb(6, 118, 71) : Color.FromArgb(150, 150, 150);
                lvNodes.Items.Add(it);
            }
            lvNodes.EndUpdate();
            RestoreSelection(lvNodes, sel);
            if (lvNodes.Items.Count == 0)
            {
                ListViewItem it = new ListViewItem("暂无桌面节点");
                it.ForeColor = Color.FromArgb(120, 130, 140);
                lvNodes.Items.Add(it);
            }
            bool hasSel = lvNodes.SelectedItems.Count > 0 && (lvNodes.SelectedItems[0].Tag is string);
            btnNodeReset.Enabled = hasSel;
            if (btnNodeDirect != null)
            {
                Dictionary<string, object> nd = SelectedDict(lvNodes, nodeList, "node_id");
                bool isDirect = nd != null && AdminConfig.Bool(nd, "direct_managed", false);
                btnNodeDirect.Enabled = hasSel;
                btnNodeDirect.Text = isDirect ? Brand.T("取消运维中心直管") : Brand.T("设为运维中心直管");
            }
            btnNodeDelete.Enabled = hasSel;
        }

        private void RenderSessions()
        {
            string sel = SelectedKey(lvSessions);
            lvSessions.BeginUpdate();
            lvSessions.Items.Clear();
            foreach (Dictionary<string, object> x in sessionList)
            {
                string id = Str(x, "id", "");
                string st = Str(x, "status", "");
                ListViewItem it = new ListViewItem(id);
                it.Tag = id;
                it.SubItems.Add(Str(x, "node_id", "") + " / " + Str(x, "employee_name", ""));
                it.SubItems.Add(Str(x, "requester", ""));
                string reason = Str(x, "reason", "");
                if (reason.Length > 60) reason = reason.Substring(0, 60) + "...";
                it.SubItems.Add(reason);
                it.SubItems.Add(st == "pending" ? "等待员工确认" : st == "accepted" ? "协助中" : st == "denied" ? "员工拒绝" : st == "expired" ? "已过期" : st == "closed" ? "已结束" : st);
                it.SubItems.Add(Str(x, "actions_count", "0"));
                it.SubItems.Add(FmtTime(Long(x, "created_at", 0)));
                bool active = st == "pending" || st == "accepted";
                string remain = "-";
                if (active)
                {
                    long exp = Long(x, "expires_at", 0);
                    long nowUnix = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    long sec = Math.Max(0, exp - nowUnix);
                    remain = (sec / 60) + " 分 " + (sec % 60) + " 秒";
                    it.ForeColor = st == "accepted" ? Color.FromArgb(6, 118, 71) : Color.FromArgb(181, 71, 8);
                }
                else it.ForeColor = Color.FromArgb(120, 130, 140);
                it.SubItems.Add(remain);
                bool hasResult = Str(x, "result_problem", "") != "" || Str(x, "result_solution", "") != "";
                it.SubItems.Add(hasResult ? "已反馈" : "未反馈");
                lvSessions.Items.Add(it);
            }
            lvSessions.EndUpdate();
            RestoreSelection(lvSessions, sel);
            if (lvSessions.Items.Count == 0)
            {
                ListViewItem it = new ListViewItem("暂无协助会话记录");
                it.ForeColor = Color.FromArgb(120, 130, 140);
                lvSessions.Items.Add(it);
            }
            UpdateSessionButtons();
        }

        private void UpdateSessionButtons()
        {
            Dictionary<string, object> x = SelectedDict(lvSessions, sessionList, "id");
            bool has = x != null;
            string st = has ? Str(x, "status", "") : "";
            if (btnSessionRd != null) btnSessionRd.Enabled = has && st == "accepted";
            if (btnSessionResult != null) btnSessionResult.Enabled = has && st != "pending";
            if (btnSessionClose != null) btnSessionClose.Enabled = has && (st == "pending" || st == "accepted");
        }

        // ------------------------------------------------------------------
        // Notifications
        // ------------------------------------------------------------------
        private string BuildHelpCommand(Dictionary<string, object> h)
        {
            // 复制带服务名称与节点 ID 的简短协助说明；申请详情由 AI 调用 desktop_get_help_request 自动从后台拉取
            string nodeId = Str(h, "node_id", "");
            return Brand.BuildHelpText(nodeId);
        }

        private void HandleNotifications()
        {
            // pending sets
            HashSet<string> curHelp = new HashSet<string>();
            foreach (Dictionary<string, object> h in helpList) curHelp.Add(Str(h, "id", ""));
            HashSet<string> curEnroll = new HashSet<string>();
            foreach (Dictionary<string, object> e in enrollList) if (Str(e, "status", "") == "pending") curEnroll.Add(Str(e, "reg_id", ""));
            HashSet<string> curClient = new HashSet<string>();
            foreach (Dictionary<string, object> c in clientList) if (Str(c, "status", "") == "pending") curClient.Add(Str(c, "client_id", ""));

            if (firstSnapshot)
            {
                firstSnapshot = false;
                knownHelp = curHelp;
                knownEnroll = curEnroll;
                knownClient = curClient;
                DateTime now = DateTime.Now;
                foreach (string id in curHelp) helpLastRemind[id] = now;
                if (helpList.Count > 0)
                {
                    try { tray.ShowBalloonTip(8000, Brand.T("云枢桌面运维"), "当前有 " + helpList.Count + " 条员工协助申请待处理，请打开管理端查看。", ToolTipIcon.Warning); } catch { }
                }
                return;
            }

            List<Dictionary<string, object>> newHelp = new List<Dictionary<string, object>>();
            foreach (Dictionary<string, object> h in helpList)
            {
                string id = Str(h, "id", "");
                if (!knownHelp.Contains(id))
                {
                    newHelp.Add(h);
                    helpLastRemind[id] = DateTime.Now;
                }
            }
            bool newEnroll = curEnroll.Count > knownEnroll.Count;
            List<string> newEnrollHosts = new List<string>();
            foreach (Dictionary<string, object> e in enrollList)
            {
                if (Str(e, "status", "") == "pending" && !knownEnroll.Contains(Str(e, "reg_id", "")))
                    newEnrollHosts.Add(Str(e, "hostname", Str(e, "node_id", "")));
            }
            bool newClient = false;
            List<string> newClientHosts = new List<string>();
            foreach (Dictionary<string, object> c in clientList)
            {
                if (Str(c, "status", "") == "pending" && !knownClient.Contains(Str(c, "client_id", "")))
                    newClientHosts.Add(Str(c, "hostname", Str(c, "client_id", "")));
            }
            if (newClientHosts.Count > 0) newClient = true;

            knownHelp = curHelp;
            knownEnroll = curEnroll;
            knownClient = curClient;
            foreach (string id in helpLastRemind.Keys.ToList()) if (!curHelp.Contains(id)) helpLastRemind.Remove(id);

            if (newHelp.Count > 0)
            {
                NotifyHelp(newHelp[0], "新协助申请" + (newHelp.Count > 1 ? "（共 " + newHelp.Count + " 条）" : ""));
            }
            else if (cfg.RepeatMinutes > 0 && helpList.Count > 0)
            {
                DateTime now = DateTime.Now;
                foreach (Dictionary<string, object> h in helpList)
                {
                    string id = Str(h, "id", "");
                    DateTime last;
                    if (helpLastRemind.TryGetValue(id, out last) && (now - last).TotalMinutes >= cfg.RepeatMinutes)
                    {
                        helpLastRemind[id] = now;
                        NotifyHelp(h, "协助申请仍未处理（重复提醒）");
                        break;
                    }
                }
            }

            if (newEnrollHosts.Count > 0)
            {
                tray.ShowBalloonTip(8000, "待审核员工电脑", "有 " + newEnrollHosts.Count + " 台员工电脑自动注册等待接入：" + newEnrollHosts[0], ToolTipIcon.Info);
                PlayAlertSound();
            }
            if (newClient)
            {
                tray.ShowBalloonTip(8000, "MCP 电脑待授权", "有 " + newClientHosts.Count + " 台电脑申请接入 MCP：" + newClientHosts[0], ToolTipIcon.Info);
                PlayAlertSound();
            }
        }

        private void NotifyHelp(Dictionary<string, object> h, string prefix)
        {
            string id = Str(h, "id", "");
            string who = Str(h, "employee_name", "") + (Str(h, "department", "") != "" ? " / " + Str(h, "department", "") : "");
            string msg = (Str(h, "name", Str(h, "hostname", Str(h, "node_id", ""))) + "（节点 " + Str(h, "node_id", "") + "）\n" +
                         "员工：" + (who == "" ? "-" : who) + "\n" +
                         "问题类型：" + (Str(h, "problem_type", "") == "" ? "未选择" : Str(h, "problem_type", "")) + "\n" +
                         "问题描述：" + (Str(h, "note", "") == "" ? "员工未填写描述" : Str(h, "note", "")));
            PlayAlertSound();
            try { tray.ShowBalloonTip(10000, "员工申请协助 · " + prefix, msg, ToolTipIcon.Warning); } catch { }
            if (cfg.PopupEnabled)
            {
                try
                {
                    if (activeToast != null) { activeToast.Close(); activeToast = null; }
                    ToastForm tf = new ToastForm("员工申请协助 · " + prefix, msg, delegate { ShowHandledHelp(id); }, delegate { CopyHelpCommand(id); });
                    activeToast = tf;
                    tf.FormClosed += delegate { if (activeToast == tf) activeToast = null; };
                    tf.Show();
                }
                catch { }
            }
        }

        private void ShowHandledHelp(string id)
        {
            ShowMainWindow();
            tabs.SelectedIndex = 0;
            foreach (ListViewItem it in lvHelp.Items)
            {
                if ((it.Tag as string) == id) { it.Selected = true; it.EnsureVisible(); break; }
            }
        }

        private void CopyHelpCommand(string id)
        {
            foreach (Dictionary<string, object> h in helpList)
            {
                if (Str(h, "id", "") == id)
                {
                    try
                    {
                        string text = BuildHelpCommand(h);
                        Clipboard.SetText(text);
                        tray.ShowBalloonTip(4000, "已复制协助说明", text + " —— 发给 WorkBuddy 即可，AI 会自动拉取申请详情。", ToolTipIcon.Info);
                    }
                    catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message, "提示"); }
                    return;
                }
            }
        }

        // ------------------------------------------------------------------
        // Actions
        // ------------------------------------------------------------------
        private Dictionary<string, object> SelectedDict(ListView lv, List<Dictionary<string, object>> list, string keyName)
        {
            if (lv.SelectedItems.Count == 0) return null;
            string key = lv.SelectedItems[0].Tag as string;
            if (string.IsNullOrEmpty(key)) return null;
            foreach (Dictionary<string, object> d in list) if (Str(d, keyName, "") == key) return d;
            return null;
        }

        private void CopySelectedHelpCommand()
        {
            Dictionary<string, object> h = SelectedDict(lvHelp, helpList, "id");
            if (h == null) { MessageBox.Show("请先选中一条协助申请", "提示"); return; }
            try
            {
                string text = BuildHelpCommand(h);
                Clipboard.SetText(text);
                SetStatus("已复制协助说明：" + text, false);
            }
            catch (Exception ex) { MessageBox.Show("复制失败：" + ex.Message, "提示"); }
        }

        private void MarkSelectedHelpHandled()
        {
            Dictionary<string, object> h = SelectedDict(lvHelp, helpList, "id");
            if (h == null) { MessageBox.Show("请先选中一条协助申请", "提示"); return; }
            if (MessageBox.Show("确认将这条协助申请标记为已处理？", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                api.HelpHandled(Long(h, "id", 0));
                SetStatus("已标记协助申请为已处理", false);
                StartPoll();
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void ApproveSelectedEnrollment()
        {
            Dictionary<string, object> e = SelectedDict(lvEnroll, enrollList, "reg_id");
            if (e == null) { MessageBox.Show("请先选中一台待审核员工电脑", "提示"); return; }
            using (EnrollApproveForm f = new EnrollApproveForm(Str(e, "reg_id", ""), Str(e, "hostname", ""), Str(e, "username", "")))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    api.ApproveEnrollment(Str(e, "reg_id", ""), f.TbEmployee.Text.Trim(), f.TbDept.Text.Trim());
                    MessageBox.Show("已允许接入，员工电脑会自动连接上线。", "提示");
                    StartPoll();
                }
                catch (Exception ex) { ShowApiError(ex); }
            }
        }

        private void RejectSelectedEnrollment()
        {
            Dictionary<string, object> e = SelectedDict(lvEnroll, enrollList, "reg_id");
            if (e == null) { MessageBox.Show("请先选中一台待审核员工电脑", "提示"); return; }
            if (MessageBox.Show("确认拒绝 " + Str(e, "hostname", "") + " 的接入申请？", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                api.RejectEnrollment(Str(e, "reg_id", ""));
                StartPoll();
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void ClientActionSelected(string action)
        {
            Dictionary<string, object> c = SelectedDict(lvClients, clientList, "client_id");
            if (c == null) { MessageBox.Show("请先选中一条电脑记录", "提示"); return; }
            string id = Str(c, "client_id", "");
            string labels = action == "authorize" ? "授权通过" : action == "reject" ? "拒绝" : action == "revoke" ? "吊销" : action == "blacklist" ? "拉黑" : action == "unblacklist" ? "解除拉黑" : "删除";
            Dictionary<string, object> body = null;
            if (action == "blacklist")
            {
                string reason = Brand.T("存在滥用/盗用风险");
                if (MessageBox.Show("确认把电脑 " + id + " 拉入黑名单？\r\n\r\n拉黑后当前凭证立即失效，该电脑主机指纹重新运行接入脚本也会被拒绝，必须后台解除拉黑才能重新授权。", "确认拉黑", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                body = new Dictionary<string, object>();
                body["reason"] = reason;
            }
            else if (action != "authorize" && MessageBox.Show("确认对 " + id + " 执行「" + labels + "」？", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                Dictionary<string, object> r = api.ClientAction(id, action, body);
                SetStatus(Str(r, "message", "已执行：" + labels), false);
                StartPoll();
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void CreateNode()
        {
            using (NodeCreateForm f = new NodeCreateForm())
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Dictionary<string, object> r = api.CreateNode(f.TbId.Text.Trim(), f.TbName.Text.Trim(), f.TbEmployee.Text.Trim(), f.TbDept.Text.Trim());
                    string token = Str(r, "access_token", "");
                    ShowToken("节点创建成功 · " + Str(r, "node_id", ""), token, "接入码只显示一次，请立即复制给员工端。");
                    StartPoll();
                }
                catch (Exception ex) { ShowApiError(ex); }
            }
        }

        private void ResetSelectedNodeToken()
        {
            Dictionary<string, object> n = SelectedDict(lvNodes, nodeList, "node_id");
            if (n == null) { MessageBox.Show("请先选中一个节点", "提示"); return; }
            string nodeId = Str(n, "node_id", "");
            if (MessageBox.Show("确认重置节点 " + nodeId + " 的接入码？旧接入码将立即失效，正在连接的员工端会断开。", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                Dictionary<string, object> r = api.ResetNodeToken(nodeId);
                ShowToken("接入码已重置 · " + nodeId, Str(r, "access_token", ""), "新接入码只显示一次，请立即复制给员工端重新录入。");
                StartPoll();
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void ToggleSelectedNodeDirectManaged()
        {
            Dictionary<string, object> n = SelectedDict(lvNodes, nodeList, "node_id");
            if (n == null) { MessageBox.Show("请先选中一个节点", "提示"); return; }
            string nodeId = Str(n, "node_id", "");
            bool cur = AdminConfig.Bool(n, "direct_managed", false);
            bool target = !cur;
            string msg = target
                ? "确认把节点 " + nodeId + Brand.T(" 设为「运维中心直管（免确认）」？\r\n\r\n开启后，运维中心 AI 发起协助和敏感操作将无需员工确认直接执行，员工电脑托盘会收到模式变更提示，员工仍可随时在托盘取消。")
                : "确认取消节点 " + nodeId + Brand.T(" 的「运维中心直管」？\r\n\r\n取消后，运维中心发起协助和敏感操作将恢复为需要员工弹窗确认。");
            if (MessageBox.Show(msg, Brand.T("运维中心直管"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                api.SetNodeDirectManaged(nodeId, target);
                SetStatus("节点 " + nodeId + (target ? Brand.T(" 已设为运维中心直管（免确认）") : Brand.T(" 已取消运维中心直管")), false);
                StartPoll();
            }
            catch (ApiException ex)
            {
                if (ex.StatusCode == 401) { Logout(); return; }
                MessageBox.Show("设置失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex) { MessageBox.Show("设置失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void DeleteSelectedNode()
        {
            Dictionary<string, object> n = SelectedDict(lvNodes, nodeList, "node_id");
            if (n == null) { MessageBox.Show("请先选中一个节点", "提示"); return; }
            string nodeId = Str(n, "node_id", "");
            if (MessageBox.Show("确认删除节点 " + nodeId + "？该电脑将无法再连接控制面。", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                api.DeleteNode(nodeId);
                StartPoll();
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void OpenSelectedSessionRd()
        {
            Dictionary<string, object> x = SelectedDict(lvSessions, sessionList, "id");
            if (x == null) { MessageBox.Show("请先选中一条协助会话", "提示"); return; }
            string st = Str(x, "status", "");
            if (st != "accepted") { MessageBox.Show("只有员工已接受的「协助中」会话才能打开员工桌面。", "提示"); return; }
            string sid = Str(x, "id", "");
            string title = Str(x, "node_id", "") + (Str(x, "employee_name", "") != "" ? " / " + Str(x, "employee_name", "") : "");
            using (RemoteDesktopForm f = new RemoteDesktopForm(api, sid, title))
            {
                f.ShowDialog(this);
            }
            StartPoll();
        }

        private void SendResultToSelectedSession()
        {
            Dictionary<string, object> x = SelectedDict(lvSessions, sessionList, "id");
            if (x == null) { MessageBox.Show("请先选中一条协助会话", "提示"); return; }
            string st = Str(x, "status", "");
            if (st == "pending") { MessageBox.Show("该会话员工尚未接受，暂不能发送处理结果。", "提示"); return; }
            string sid = Str(x, "id", "");
            string title = Str(x, "node_id", "") + (Str(x, "employee_name", "") != "" ? " / " + Str(x, "employee_name", "") : "");
            using (SessionResultForm f = new SessionResultForm(title, Str(x, "result_problem", ""), Str(x, "result_cause", ""), Str(x, "result_solution", "")))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    api.SendSessionResult(sid, f.TbProblem.Text.Trim(), f.TbCause.Text.Trim(), f.TbSolution.Text.Trim());
                    SetStatus("处理结果已发送给员工（会话 " + sid + "）", false);
                    MessageBox.Show("处理结果已发送，员工端会弹窗展示问题、成因与解决方案。", "已发送", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    StartPoll();
                }
                catch (ApiException ex)
                {
                    if (ex.StatusCode == 401) { Logout(); return; }
                    MessageBox.Show("发送失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("发送失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void CloseSelectedSession()
        {
            Dictionary<string, object> x = SelectedDict(lvSessions, sessionList, "id");
            if (x == null) { MessageBox.Show("请先选中一条会话", "提示"); return; }
            string st = Str(x, "status", "");
            if (st != "pending" && st != "accepted") { MessageBox.Show("该会话已结束，无需操作", "提示"); return; }
            string sid = Str(x, "id", "");
            if (MessageBox.Show("确认结束会话 " + sid + "？员工端会立即收到协助结束通知。", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                api.CloseSession(sid);
                StartPoll();
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void SearchAudits()
        {
            string q = tbAuditQ.Text.Trim();
            string ev = "";
            ComboItem ci = cbAuditEvent.SelectedItem as ComboItem;
            if (ci != null) ev = ci.Value;
            try
            {
                Dictionary<string, object> r = api.SearchAudits(q, ev, 150);
                List<Dictionary<string, object>> rows = AdminConfig.DictList(r, "audits");
                lvAudits.BeginUpdate();
                lvAudits.Items.Clear();
                foreach (Dictionary<string, object> a in rows)
                {
                    string evKey = Str(a, "event", "");
                    string evText = eventLabels.ContainsKey(evKey) ? eventLabels[evKey] : evKey;
                    string target = Str(a, "node_id", "");
                    if (target == "") target = Str(a, "session_id", "");
                    if (target == "") target = Str(a, "action_id", "");
                    string detail = Str(a, "detail", "");
                    if (detail.Length > 160) detail = detail.Substring(0, 160) + "...";
                    ListViewItem it = new ListViewItem(FmtTime(Long(a, "ts", 0)));
                    it.SubItems.Add(evText);
                    it.SubItems.Add(Str(a, "operator", "-"));
                    it.SubItems.Add(target);
                    it.SubItems.Add(detail);
                    lvAudits.Items.Add(it);
                }
                lvAudits.EndUpdate();
                if (rows.Count == 0) MessageBox.Show("没有符合条件的审计记录", "提示");
            }
            catch (Exception ex) { ShowApiError(ex); }
        }

        private void ShowToken(string title, string token, string hint)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.Font = new Font("Microsoft YaHei UI", 9.5f);
                f.StartPosition = FormStartPosition.CenterParent;
                f.ClientSize = new Size(520, 180);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = false;
                f.MinimizeBox = false;
                Label l = new Label();
                l.Text = hint;
                l.Location = new Point(18, 16);
                l.Size = new Size(480, 40);
                f.Controls.Add(l);
                TextBox tb = new TextBox();
                tb.ReadOnly = true;
                tb.Text = token;
                tb.Location = new Point(18, 58);
                tb.Size = new Size(480, 28);
                f.Controls.Add(tb);
                Button copy = new Button();
                copy.Text = "复制";
                copy.Location = new Point(280, 112);
                copy.Size = new Size(90, 32);
                copy.Click += delegate
                {
                    try { Clipboard.SetText(token); MessageBox.Show("已复制", "提示"); } catch { }
                };
                f.Controls.Add(copy);
                Button close = new Button();
                close.Text = "关闭";
                close.Location = new Point(384, 112);
                close.Size = new Size(90, 32);
                close.Click += delegate { f.Close(); };
                f.Controls.Add(close);
                f.ShowDialog(this);
            }
        }

        private void ShowApiError(Exception ex)
        {
            string msg = ex.Message;
            if (ex is ApiException && ((ApiException)ex).StatusCode == 401)
            {
                MessageBox.Show("登录已过期，请重新登录。", "提示");
                Logout();
                return;
            }
            MessageBox.Show(msg, "操作失败");
        }

        private void OpenWebAdmin()
        {
            try { Process.Start(cfg.ServerBase.TrimEnd('/') + "/admin"); }
            catch (Exception ex) { MessageBox.Show("无法打开浏览器：" + ex.Message, "提示"); }
        }

        // ------------------------------------------------------------------
        // Tray / window lifecycle
        // ------------------------------------------------------------------
        private void ShowMainWindow()
        {
            if (!this.Visible) this.Show();
            if (this.WindowState == FormWindowState.Minimized) this.WindowState = FormWindowState.Normal;
            this.ShowInTaskbar = true;
            this.Activate();
            this.BringToFront();
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!allowExit && cfg.MinimizeToTray)
            {
                e.Cancel = true;
                this.Hide();
                if (loggedIn)
                {
                    try { tray.ShowBalloonTip(3000, Brand.T("云枢桌面运维"), "管理端已最小化到托盘，会继续接收员工协助提醒。", ToolTipIcon.Info); } catch { }
                }
                return;
            }
            if (pollTimer != null) pollTimer.Stop();
            if (tray != null) tray.Visible = false;
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppBootstrap.Load();
            if (args != null && args.Length >= 4 && args[0] == "--test")
            {
                try
                {
                    ApiClient api = new ApiClient(args[1]);
                    api.Login(args[2], args[3]);
                    Dictionary<string, object> d = api.Overview();
                    Dictionary<string, object> st = null;
                    object o;
                    if (d.TryGetValue("stats", out o)) st = o as Dictionary<string, object>;
                    if (st == null) st = new Dictionary<string, object>();
                    Console.WriteLine("login=ok nodes_online={0}/{1} help_pending={2} enrollments_pending={3} clients_pending={4} clients_authorized={5} active_sessions={6}",
                        AdminConfig.Int(st, "nodes_online", 0), AdminConfig.Int(st, "nodes_total", 0), AdminConfig.Int(st, "help_pending", 0),
                        AdminConfig.Int(st, "enrollments_pending", 0), AdminConfig.Int(st, "clients_pending", 0), AdminConfig.Int(st, "clients_authorized", 0), AdminConfig.Int(st, "active_sessions", 0));
                    Console.WriteLine("help_requests={0} enrollments={1} clients={2} nodes={3} sessions={4} brand={5}",
                        AdminConfig.DictList(d, "help_requests").Count, AdminConfig.DictList(d, "enrollments").Count,
                        AdminConfig.DictList(d, "clients").Count, AdminConfig.DictList(d, "nodes").Count, AdminConfig.DictList(d, "sessions").Count,
                        AdminConfig.Str((Dictionary<string, object>)(d.ContainsKey("brand") ? d["brand"] : new Dictionary<string, object>()), "name", ""));
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("test failed: " + ex.Message);
                    return 1;
                }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool minimized = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                    if (args[i] == "--minimized" || args[i] == "--min") minimized = true;
            }
            Application.Run(new MainForm(minimized));
            return 0;
        }
    }
}