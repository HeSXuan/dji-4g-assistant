using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Ports;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Management;
using Microsoft.Win32;

namespace Dji4G
{
    // =================================================================
    //  入口
    // =================================================================
    static class Program
    {
        static System.Threading.Mutex singleMutex;
        public static System.Threading.EventWaitHandle ShowEvent;

        public static void Dbg(string s)
        {
            try
            {
                string p = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "debug.log");
                File.AppendAllText(p, DateTime.Now.ToString("HH:mm:ss") + " " + s + "\r\n");
            }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                if (args.Length > 0 && args[0] == "--watchdog" && args.Length > 1)
                {
                    int wpid;
                    if (int.TryParse(args[1], out wpid)) NetSwitch.RunWatchdog(wpid);
                    return;
                }
                if (args.Length > 0 && args[0] == "--install-driver")
                {
                    Environment.Exit(Installer.Run());
                    return;
                }
                bool createdNew;
                Program.singleMutex = new System.Threading.Mutex(true, "DJI4G_Assistant_SingleInstance", out createdNew);
                if (!createdNew)
                {
                    try
                    {
                        using (var ev = System.Threading.EventWaitHandle.OpenExisting("DJI4G_ShowWindow"))
                            ev.Set();
                    }
                    catch { }
                    return;
                }
                Program.ShowEvent = new System.Threading.EventWaitHandle(
                    false, System.Threading.EventResetMode.AutoReset, "DJI4G_ShowWindow");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool startHidden = Array.IndexOf(args, "--tray") >= 0;
                int startTab = 0;
                for (int i = 0; i < args.Length - 1; i++)
                    if (args[i] == "--tab") int.TryParse(args[i + 1], out startTab);
                Application.Run(new MainForm(startTab, startHidden));
            }
            catch (Exception ex)
            {
                try { string cd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DJI4G"); Directory.CreateDirectory(cd); File.WriteAllText(Path.Combine(cd, "crash.log"), ex.ToString()); } catch { }
                MessageBox.Show(ex.Message, "DJI 4G 助手");
            }
        }
    }

    // =================================================================
    //  驱动安装
    // =================================================================
    static class Installer
    {
        public static string DriverDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"DJI4G\driver"); }
        }
        public static string LogPath { get { return Path.Combine(DriverDir, "install.log"); } }

        public static int Run()
        {
            try
            {
                if (Directory.Exists(DriverDir)) Directory.Delete(DriverDir, true);
                Directory.CreateDirectory(Path.Combine(DriverDir, @"serial\amd64"));
                Directory.CreateDirectory(Path.Combine(DriverDir, @"serial\i386"));
                ExtractResource("qcser.inf", Path.Combine(DriverDir, "qcser.inf"));
                ExtractResource("qcusbser.sys", Path.Combine(DriverDir, @"serial\amd64\qcusbser.sys"));
                ExtractResource("qcusbser_x86.sys", Path.Combine(DriverDir, @"serial\i386\qcusbser.sys"));
                string script = Path.Combine(Path.GetTempPath(), "dji4g-install.ps1");
                ExtractResource("install.ps1", script);

                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit(180000);
                }
                try { File.Delete(script); } catch { }
                return 0;
            }
            catch { return 1; }
        }

        public static void ExtractResource(string name, string path)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null) throw new Exception("missing resource " + name);
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write)) s.CopyTo(fs);
            }
        }
    }

    // =================================================================
    //  系统接口
    // =================================================================
    static class Sys
    {
        public static string Netsh(params string[] args)
        {
            var psi = new ProcessStartInfo("netsh.exe", string.Join(" ", args));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            try
            {
                using (var p = Process.Start(psi))
                {
                    var ms = new MemoryStream();
                    p.StandardOutput.BaseStream.CopyTo(ms);
                    p.WaitForExit(8000);
                    byte[] b = ms.ToArray();
                    string u = Encoding.UTF8.GetString(b);
                    if (u.IndexOf('\uFFFD') >= 0) return Encoding.GetEncoding(936).GetString(b);
                    return u;
                }
            }
            catch { return ""; }
        }

        public static Dictionary<string, string> ParseKv(string text)
        {
            var d = new Dictionary<string, string>();
            if (text == null) return d;
            foreach (string raw in text.Split('\n'))
            {
                Match m = Regex.Match(raw.TrimEnd('\r'), @"^\s{2,}(\S.*?)\s+:\s*(.*)$");
                if (m.Success)
                {
                    string k = m.Groups[1].Value.Trim();
                    string v = m.Groups[2].Value.Trim();
                    if (k.Length > 0 && !d.ContainsKey(k)) d[k] = v;
                }
            }
            return d;
        }

        public static string Pick(Dictionary<string, string> d, params string[] keys)
        {
            foreach (string k in keys)
            {
                string v;
                if (d.TryGetValue(k, out v) && !string.IsNullOrEmpty(v)) return v;
            }
            return "";
        }

        public static List<string> BaiwangComPorts()
        {
            var list = new List<string>();
            try
            {
                using (var q = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_2CA3%'"))
                {
                    foreach (ManagementObject mo in q.Get())
                    {
                        string name = Convert.ToString(mo["Name"]);
                        string id = Convert.ToString(mo["PNPDeviceID"]);
                        if (name == null) continue;
                        Match m = Regex.Match(name, @"COM\d+");
                        if (m.Success) list.Add(m.Value + "|" + id);
                    }
                }
            }
            catch { }
            return list;
        }

        public static string AtPort()
        {
            List<string> ports = BaiwangComPorts();
            if (ports.Count == 0) return null;
            foreach (string p in ports)
                if (p.IndexOf("MI_02", StringComparison.OrdinalIgnoreCase) >= 0) return p.Split('|')[0];
            return ports[0].Split('|')[0];
        }

        public static NetworkInterface FindWwan()
        {
            NetworkInterface withIp = null;
            NetworkInterface any = null;
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!ni.Description.StartsWith("Baiwang Wireless Ethernet Adapter")) continue;
                if (any == null) any = ni;
                try
                {
                    foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        {
                            string s = u.Address.ToString();
                            if (!s.StartsWith("169.254")) { withIp = ni; break; }
                        }
                    }
                }
                catch { }
                if (withIp != null) break;
            }
            return withIp != null ? withIp : any;
        }
    }

    // =================================================================
    //  模块状态
    // =================================================================
    class ModemInfo
    {
        public bool Found;
        public string Name = "", State = "", DeviceId = "", Model = "", Firmware = "";
        public string Provider = "", SignalPct = "", Rssi = "", Ip = "", SimState = "", IccId = "";
        public int Dbm = -999;
    }

    static class ModemReader
    {
        public static ModemInfo Read()
        {
            var mi = new ModemInfo();
            Dictionary<string, string> h = Sys.ParseKv(Sys.Netsh("mbn", "show", "interfaces"));

            mi.Name = Sys.Pick(h, "Name", "名称");
            mi.State = Sys.Pick(h, "State", "状态");
            mi.DeviceId = Sys.Pick(h, "Device Id", "设备 ID", "设备ID");
            mi.Model = Sys.Pick(h, "Model", "型号");
            mi.Firmware = Sys.Pick(h, "Firmware Version", "固件版本");
            mi.Provider = Sys.Pick(h, "Provider Name", "提供商名称", "提供商");
            mi.SignalPct = Sys.Pick(h, "Signal", "信号");
            mi.Rssi = Sys.Pick(h, "RSSI / RSCP", "RSSI/RSCP");
            mi.Found = mi.Name.Length > 0 || Sys.Pick(h, "Description", "描述").Length > 0;

            Match m = Regex.Match(mi.Rssi, @"\(\s*(-?\d+)\s*dBm\s*\)");
            if (m.Success) mi.Dbm = int.Parse(m.Groups[1].Value);

            if (mi.Name.Length > 0)
            {
                Dictionary<string, string> hr = Sys.ParseKv(
                    Sys.Netsh("mbn", "show", "readyinfo", "interface=\"" + mi.Name + "\""));
                mi.SimState = Sys.Pick(hr, "State", "状态");
                mi.IccId = Sys.Pick(hr, "SIM ICC Id", "SIM ICC ID", "SIM卡 ICC ID");
                mi.Ip = FindIp();
            }
            return mi;
        }

        static string FindIp()
        {
            try
            {
                NetworkInterface ni = Sys.FindWwan();
                if (ni == null) return "";
                foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                    if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        string s = u.Address.ToString();
                        if (!s.StartsWith("169.254")) return s;
                    }
            }
            catch { }
            return "";
        }
    }

    // =================================================================
    //  本机号码 / 运营商识别
    // =================================================================
    static class NumberInfo
    {
        public static string CarrierFromImsi(string imsi)
        {
            if (imsi == null || imsi.Length < 5) return "";
            string m = imsi.Substring(0, 5);
            switch (m)
            {
                case "46000": case "46002": case "46004": case "46007": case "46008":
                    return "中国移动";
                case "46001": case "46006": case "46009":
                    return "中国联通";
                case "46003": case "46005": case "46011":
                    return "中国电信";
                case "46015":
                    return "中国广电";
            }
            return "未知运营商";
        }

        public static string Format(string digits)
        {
            if (string.IsNullOrEmpty(digits)) return "";
            string d = digits.Replace(" ", "").Replace("-", "");
            if (d.StartsWith("+86") && d.Length > 3) d = d.Substring(3);
            if (d.Length == 11 && d.StartsWith("1"))
                return d.Substring(0, 3) + " " + d.Substring(3, 4) + " " + d.Substring(7, 4);
            return digits;
        }

        public static string Mask(string digits)
        {
            string d = digits.Replace(" ", "");
            if (d.Length == 11 && d.StartsWith("1"))
                return d.Substring(0, 3) + "****" + d.Substring(7);
            return digits;
        }
    }

    static class NumberFinder
    {
        // 1) AT+CNUM  2) EF_MSISDN (0x6F40) 逐条读取
        public static string Detect(Modem modem)
        {
            try
            {
                string r = modem.Cmd("AT+CNUM", 1500);
                Match m = Regex.Match(r, "\\+CNUM:\\s*[^,\"]*,\"([+\"]?[0-9]{5,20})\"");
                if (m.Success)
                {
                    string v = m.Groups[1].Value.Replace("+", "");
                    if (v.Length >= 6) return v;
                }
            }
            catch { }

            string imsi = modem.Cmd("AT+CIMI", 1200);
            Match mi = Regex.Match(imsi, @"(\d{15})");

            for (int rec = 1; rec <= 4; rec++)
            {
                try
                {
                    string resp = modem.Cmd("AT+CRSM=178,28480," + rec + ",4,0", 1500);
                    Match hm = Regex.Match(resp, "\"([0-9A-Fa-f]+)\"");
                    if (!hm.Success) continue;
                    byte[] bytes = HexToBytes(hm.Groups[1].Value);
                    string num = ParseBcd(bytes);
                    if (!string.IsNullOrEmpty(num)) return num;
                }
                catch { }
            }
            return "";
        }

        static byte[] HexToBytes(string hex)
        {
            if (hex.Length % 2 != 0) hex = "0" + hex;
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        static string ParseBcd(byte[] rec)
        {
            if (rec == null || rec.Length < 3) return "";
            int len = rec[0];
            if (len <= 0 || len == 0xFF || len > 10) return "";
            int ton = rec[1];
            var sb = new StringBuilder();
            for (int i = 0; i < len && 2 + i < rec.Length; i++)
            {
                int lo = rec[2 + i] & 0x0F;
                int hi = (rec[2 + i] >> 4) & 0x0F;
                if (lo != 0x0F) sb.Append(lo);
                if (hi != 0x0F) sb.Append(hi);
            }
            string digits = sb.ToString();
            if (digits.Length < 6) return "";
            bool intl = ((ton >> 4) & 0x07) == 1;
            return intl ? "+" + digits : digits;
        }
    }

    // =================================================================
    //  本地设置（手动号码）
    // =================================================================
    static class Settings
    {
        static string FilePath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"DJI4G\settings.ini");
            }
        }

        public static string Get(string key, string def)
        {
            try
            {
                if (!File.Exists(FilePath)) return def;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0 && line.Substring(0, i).Trim() == key) return line.Substring(i + 1).Trim();
                }
            }
            catch { }
            return def;
        }

        public static void Set(string key, string value)
        {
            try
            {
                var map = new Dictionary<string, string>();
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) map[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
                map[key] = value;
                string dir = Path.GetDirectoryName(FilePath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in map) sb.AppendLine(kv.Key + "=" + kv.Value);
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch { }
        }
    }

    // =================================================================
    //  流量
    // =================================================================
    class Traffic
    {
        public long DayRx, DayTx, MonRx, MonTx;
        public long LastRx = -1, LastTx = -1;
        public long SessionRx, SessionTx;
        string Day, Month;
        readonly string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"DJI4G\stats.ini");

        public Traffic() { Load(); }

        void Load()
        {
            Day = DateTime.Now.ToString("yyyy-MM-dd");
            Month = DateTime.Now.ToString("yyyy-MM");
            try
            {
                if (!File.Exists(path)) return;
                foreach (string line in File.ReadAllLines(path))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    long n; long.TryParse(v, out n);
                    if (k == "day") Day = v;
                    else if (k == "month") Month = v;
                    else if (k == "dayrx") DayRx = n;
                    else if (k == "daytx") DayTx = n;
                    else if (k == "monrx") MonRx = n;
                    else if (k == "montx") MonTx = n;
                    else if (k == "lastrx") LastRx = n;
                    else if (k == "lasttx") LastTx = n;
                }
            }
            catch { }
            string today = DateTime.Now.ToString("yyyy-MM-dd"), mon = DateTime.Now.ToString("yyyy-MM");
            if (Day != today) { Day = today; DayRx = 0; DayTx = 0; }
            if (Month != mon) { Month = mon; MonRx = 0; MonTx = 0; }
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("day=" + Day);
                sb.AppendLine("month=" + Month);
                sb.AppendLine("dayrx=" + DayRx);
                sb.AppendLine("daytx=" + DayTx);
                sb.AppendLine("monrx=" + MonRx);
                sb.AppendLine("montx=" + MonTx);
                sb.AppendLine("lastrx=" + LastRx);
                sb.AppendLine("lasttx=" + LastTx);
                File.WriteAllText(path, sb.ToString());
            }
            catch { }
        }

        public void Update()
        {
            NetworkInterface ni = Sys.FindWwan();
            if (ni == null) return;
            long rx, tx;
            try
            {
                IPv4InterfaceStatistics st = ni.GetIPv4Statistics();
                rx = st.BytesReceived; tx = st.BytesSent;
            }
            catch { return; }

            if (LastRx < 0) { LastRx = rx; LastTx = tx; return; }
            long drx = rx - LastRx; if (drx < 0) drx = 0;
            long dtx = tx - LastTx; if (dtx < 0) dtx = 0;
            if (drx > 0 || dtx > 0)
            {
                SessionRx += drx; SessionTx += dtx;
                DayRx += drx; DayTx += dtx;
                MonRx += drx; MonTx += dtx;
                LastRx = rx; LastTx = tx;
            }
        }

        public static string Fmt(long b)
        {
            if (b >= 1073741824L) return ((double)b / 1073741824.0).ToString("N2") + " GB";
            if (b >= 1048576L) return ((double)b / 1048576.0).ToString("N2") + " MB";
            if (b >= 1024L) return ((double)b / 1024.0).ToString("N1") + " KB";
            return b.ToString() + " B";
        }
    }

    // =================================================================
    //  AT 通道
    // =================================================================
    class SmsItem
    {
        public int Index;
        public string Stat = "", Number = "", Date = "", Body = "";
        public List<int> Indices = new List<int>();
        public int Parts = 1;
    }

    class Modem : IDisposable
    {
        SerialPort sp;
        readonly StringBuilder rx = new StringBuilder();
        readonly object sync = new object();
        string tail = "";
        bool raised;

        public string PortName { get; private set; }
        public bool IsOpen { get { return sp != null && sp.IsOpen; } }
        public event EventHandler NewSms;

        public bool Open(string port)
        {
            if (IsOpen && PortName == port) return true;
            Close();
            try
            {
                sp = new SerialPort(port, 115200, Parity.None, 8, StopBits.One);
                sp.ReadTimeout = 500;
                sp.WriteTimeout = 2000;
                sp.DtrEnable = true;
                sp.RtsEnable = true;
                sp.Open();
                PortName = port;
                tail = "";
                raised = false;
                sp.DataReceived += OnData;
                Cmd("ATE0", 600);
                Cmd("AT+CMGF=1", 800);
                Cmd("AT+CSCS=\"UCS2\"", 800);
                Cmd("AT+CNMI=2,1,0,0,0", 800);
                return true;
            }
            catch
            {
                try { if (sp != null) sp.Dispose(); } catch { }
                sp = null;
                PortName = null;
                return false;
            }
        }

        public void Close()
        {
            try
            {
                if (sp != null)
                {
                    sp.DataReceived -= OnData;
                    if (sp.IsOpen) sp.Close();
                    sp.Dispose();
                }
            }
            catch { }
            sp = null;
            PortName = null;
            lock (sync) { rx.Length = 0; tail = ""; }
        }

        public void Dispose() { Close(); }

        void OnData(object sender, SerialDataReceivedEventArgs e)
        {
            string chunk;
            try
            {
                lock (sync)
                {
                    int n = sp.BytesToRead;
                    if (n <= 0) return;
                    byte[] b = new byte[n];
                    int k = sp.Read(b, 0, n);
                    chunk = Encoding.ASCII.GetString(b, 0, k);
                    rx.Append(chunk);
                }
            }
            catch { return; }

            string scan = tail + chunk;
            if (scan.IndexOf("+CMTI", StringComparison.Ordinal) >= 0)
            {
                if (!raised)
                {
                    raised = true;
                    EventHandler h = NewSms;
                    if (h != null) { try { h(this, EventArgs.Empty); } catch { } }
                }
            }
            tail = scan.Length > 16 ? scan.Substring(scan.Length - 16) : scan;
        }

        public void ClearRaised() { raised = false; }

        string Snapshot()
        {
            lock (sync) { return rx.ToString(); }
        }

        public string Cmd(string cmd, int timeout)
        {
            if (sp == null || !sp.IsOpen) return "";
            lock (sync) { rx.Length = 0; }
            raised = false;
            try { sp.Write(cmd + "\r"); } catch { return ""; }

            var sw = Stopwatch.StartNew();
            string s = "";
            while (sw.ElapsedMilliseconds < timeout)
            {
                s = Snapshot();
                if (Regex.IsMatch(s, "(OK|ERROR|\\+CME ERROR|\\+CMS ERROR)\\s*$")) break;
                Thread.Sleep(25);
            }
            s = Snapshot();
            lock (sync) { rx.Length = 0; }
            raised = false;
            return s;
        }

        public List<SmsItem> ReadInbox()
        {
            var list = new List<SmsItem>();
            Cmd("AT+CMGF=1", 1000);
            Cmd("AT+CSCS=\"UCS2\"", 1000);
            Cmd("AT+CPMS=\"SM\",\"SM\",\"SM\"", 2000);
            string r = Cmd("AT+CMGL=\"ALL\"", 15000);

            SmsItem cur = null;
            foreach (string raw in r.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("+CMGL:"))
                {
                    if (cur != null) list.Add(cur);
                    cur = new SmsItem();
                    Match m = Regex.Match(line.Substring(6).Trim(), @"^(\d+)\s*,(.*)$");
                    if (m.Success)
                    {
                        cur.Index = int.Parse(m.Groups[1].Value);
                        string tailPart = m.Groups[2].Value;
                        List<string> parts = SplitCsv(tailPart);
                        if (parts.Count > 0) cur.Stat = parts[0];
                        if (parts.Count > 1) cur.Number = DecodeMaybe(parts[1]);
                        Match dm = Regex.Match(tailPart, @"\d{2}/\d{2}/\d{2},\d{2}:\d{2}:\d{2}");
                        if (dm.Success) cur.Date = dm.Value;
                    }
                }
                else if (cur != null && line.Trim().Length > 0 &&
                         !line.StartsWith("OK") && !line.StartsWith("ERROR"))
                {
                    cur.Body = DecodeMaybe(line.Trim());
                    list.Add(cur);
                    cur = null;
                }
            }
            if (cur != null) list.Add(cur);

            // 长短信会被拆成多条分片（同号码、同时间），这里合并回一条
            var merged = new List<SmsItem>();
            foreach (SmsItem m in list)
            {
                m.Indices.Add(m.Index);
                SmsItem exist = null;
                foreach (SmsItem x in merged)
                {
                    if (x.Number == m.Number && x.Date == m.Date) { exist = x; break; }
                }
                if (exist == null) merged.Add(m);
                else
                {
                    exist.Body += m.Body;
                    exist.Indices.Add(m.Index);
                    exist.Parts++;
                }
            }
            return merged;
        }

        static List<string> SplitCsv(string s)
        {
            var res = new List<string>();
            var sb = new StringBuilder();
            bool q = false;
            foreach (char c in s)
            {
                if (c == '"') { q = !q; continue; }
                if (c == ',' && !q) { res.Add(sb.ToString()); sb.Length = 0; continue; }
                sb.Append(c);
            }
            res.Add(sb.ToString());
            return res;
        }

        public string Send(string number, string body)
        {
            Cmd("AT+CMGF=1", 1000);
            Cmd("AT+CSCS=\"UCS2\"", 1000);

            lock (sync) { rx.Length = 0; }
            raised = false;
            try { sp.Write("AT+CMGS=\"" + Ucs2Hex(number) + "\"\r"); }
            catch { return "写入失败"; }

            var sw = Stopwatch.StartNew();
            bool prompt = false;
            while (sw.ElapsedMilliseconds < 8000)
            {
                string s = Snapshot();
                if (s.IndexOf('>') >= 0) { prompt = true; break; }
                if (s.IndexOf("ERROR", StringComparison.Ordinal) >= 0) break;
                Thread.Sleep(30);
            }
            if (!prompt) return "进入发送状态失败";

            lock (sync) { rx.Length = 0; }
            try { sp.Write(Ucs2Hex(body) + "\u001A"); } catch { return "发送失败"; }

            sw.Restart();
            while (sw.ElapsedMilliseconds < 60000)
            {
                string s = Snapshot();
                if (s.IndexOf("+CMGS:", StringComparison.Ordinal) >= 0) return null;
                if (s.IndexOf("ERROR", StringComparison.Ordinal) >= 0)
                    return s.Replace("\r", " ").Trim();
                Thread.Sleep(50);
            }
            return "超时";
        }

        public bool Delete(int index)
        {
            return Cmd("AT+CMGD=" + index, 5000).IndexOf("OK", StringComparison.Ordinal) >= 0;
        }

        public static string Ucs2Hex(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(((int)c).ToString("X4"));
            return sb.ToString();
        }

        public static string DecodeMaybe(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length >= 4 && (s.Length % 4) == 0 && Regex.IsMatch(s, "^[0-9A-Fa-f]+$"))
            {
                var sb = new StringBuilder();
                for (int i = 0; i + 3 < s.Length; i += 4)
                    sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                string t = sb.ToString();
                foreach (char c in t)
                    if (c >= ' ' || c == '\r' || c == '\n' || c == '\t') return t;
            }
            return s;
        }
    }
    // =================================================================
    //  通用控件
    // =================================================================
    static class Dpi
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetDpiForSystem();

        public static float Scale
        {
            get
            {
                try
                {
                    float k = GetDpiForSystem() / 96f;
                    if (k < 1f) k = 1f;
                    if (k > 3f) k = 3f;
                    return k;
                }
                catch { return 1f; }
            }
        }
    }

    static class Pal
    {
        public static readonly Color Bg = Color.FromArgb(9, 11, 15);
        public static readonly Color Card = Color.FromArgb(19, 23, 31);
        public static readonly Color Card2 = Color.FromArgb(24, 29, 39);
        public static readonly Color Line = Color.FromArgb(38, 44, 58);
        public static readonly Color Fg = Color.FromArgb(233, 237, 244);
        public static readonly Color Dim = Color.FromArgb(132, 141, 160);
        public static readonly Color Acc = Color.FromArgb(64, 158, 255);
        public static readonly Color Acc2 = Color.FromArgb(84, 232, 200);
        public static readonly Color Ok = Color.FromArgb(52, 199, 123);
        public static readonly Color Warn = Color.FromArgb(245, 181, 68);
        public static readonly Color Err = Color.FromArgb(240, 96, 96);
    }

    class Card : Panel
    {
        public int Radius = 12;
        public Color Fill = Color.FromArgb(21, 25, 34);
        public Color Fill2 = Color.FromArgb(16, 19, 26);
        public Color Border = Pal.Line;

        public Card()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Pal.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Round(r, Radius))
            using (var b = new LinearGradientBrush(r, Fill, Fill2, 90f))
            {
                g.FillPath(b, p);
            }
            using (GraphicsPath p = Round(r, Radius))
            using (var pen = new Pen(Border))
            {
                g.DrawPath(pen, p);
            }
            using (var pen = new Pen(Color.FromArgb(22, 255, 255, 255)))
                g.DrawLine(pen, Radius, 1, Width - Radius - 1, 1);
            base.OnPaint(e);
        }

        public Color ColorAt(int y)
        {
            float t = Height <= 1 ? 0f : (float)y / (Height - 1);
            if (t < 0) t = 0; if (t > 1) t = 1;
            return Color.FromArgb(
                (int)(Fill.R + (Fill2.R - Fill.R) * t),
                (int)(Fill.G + (Fill2.G - Fill.G) * t),
                (int)(Fill.B + (Fill2.B - Fill.B) * t));
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    class SignalRing : Control
    {
        public int Percent;
        public string Center = "--";
        public string Sub = "";
        public Color RingColor = Pal.Acc;

        public SignalRing()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            int size = Math.Min(Width, Height) - 16;
            var rect = new Rectangle((Width - size) / 2, (Height - size) / 2, size, size);

            using (var pen = new Pen(Color.FromArgb(40, 46, 60), 9f))
                g.DrawArc(pen, rect, -90, 360);

            using (var pen = new Pen(RingColor, 9f))
                pen.StartCap = pen.EndCap = LineCap.Round;
            using (var pen = new Pen(RingColor, 9f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                int sweep = (int)(360.0 * Math.Max(0, Math.Min(100, Percent)) / 100.0);
                g.DrawArc(pen, rect, -90, sweep);
            }

            var f1 = new Font("Segoe UI Semibold", 15f, FontStyle.Bold);
            var f2 = new Font("Microsoft YaHei UI", 8.5f);
            SizeF s1 = g.MeasureString(Center, f1);
            SizeF s2 = g.MeasureString(Sub, f2);
            float total = s1.Height + s2.Height;
            float y = (Height - total) / 2f;
            using (var b = new SolidBrush(Pal.Fg))
                g.DrawString(Center, f1, b, (Width - s1.Width) / 2f, y);
            using (var b = new SolidBrush(Pal.Dim))
                g.DrawString(Sub, f2, b, (Width - s2.Width) / 2f, y + s1.Height - 2);
            f1.Dispose(); f2.Dispose();
        }
    }

    class NavButton : Control
    {
        public bool Selected;
        public int Kind; // 0 状态 1 短信 2 驱动
        bool hover;

        public NavButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            Height = 46;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            using (var bb = new SolidBrush(Parent != null ? Parent.BackColor : Pal.Bg))
                g.FillRectangle(bb, ClientRectangle);

            Rectangle r = new Rectangle(10, 2, Width - 20, Height - 4);
            if (Selected)
            {
                using (GraphicsPath p = Card.Round(r, 9))
                using (var b = new LinearGradientBrush(r,
                    Color.FromArgb(38, 84, 148), Color.FromArgb(28, 52, 92), 0f))
                    g.FillPath(b, p);
                using (var b = new SolidBrush(Pal.Acc))
                    g.FillRectangle(b, 0, 10, 3, Height - 20);
            }
            else if (hover)
            {
                using (GraphicsPath p = Card.Round(r, 9))
                using (var b = new SolidBrush(Color.FromArgb(26, 31, 41)))
                    g.FillPath(b, p);
            }

            Color c = Selected ? Color.White : Color.FromArgb(160, 170, 190);
            int ix = 26, cy = Height / 2;
            using (var pen = new Pen(c, 1.8f))
            using (var br = new SolidBrush(c))
            {
                if (Kind == 0)
                {
                    for (int i = 0; i < 4; i++)
                        g.FillRectangle(br, ix + i * 6, cy + 6 - i * 4, 3.5f, 2 + i * 4);
                }
                else if (Kind == 1)
                {
                    g.DrawRectangle(pen, ix, cy - 8, 20, 14);
                    g.DrawLine(pen, ix + 4, cy + 6, ix + 4, cy + 11);
                    g.DrawLine(pen, ix + 4, cy + 11, ix + 9, cy + 6);
                }
                else
                {
                    g.DrawEllipse(pen, ix + 3, cy - 7, 14, 14);
                    g.DrawEllipse(pen, ix + 8, cy - 2, 4, 4);
                }
            }

            var f = new Font("Microsoft YaHei UI", 10f, Selected ? FontStyle.Bold : FontStyle.Regular);
            using (var b = new SolidBrush(c))
                g.DrawString(Text, f, b, 62, (Height - f.Height) / 2f - 1);
            f.Dispose();
        }
    }

    class RButton : Button
    {
        public bool Primary;
        public int Radius = 9;
        public Color FillTop = Color.FromArgb(31, 37, 49);
        public Color FillBottom = Color.FromArgb(24, 29, 39);
        public Color BorderC = Pal.Line;
        public Color TextC = Pal.Fg;
        bool hover, down;

        public RButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.Opaque, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
        }

        protected override void OnPaintBackground(PaintEventArgs pevent) { }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        static Color Shade(Color c, int d)
        {
            return Color.FromArgb(c.A,
                Math.Max(0, Math.Min(255, c.R + d)),
                Math.Max(0, Math.Min(255, c.G + d)),
                Math.Max(0, Math.Min(255, c.B + d)));
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);

            Color bg;
            Card card = Parent as Card;
            if (card != null) bg = card.ColorAt(Top + Height / 2);
            else bg = Parent != null ? Parent.BackColor : Pal.Bg;
            using (var bb = new SolidBrush(bg)) g.FillRectangle(bb, ClientRectangle);

            Color top, bottom, border, tc;

            if (Primary)
            {
                top = Color.FromArgb(76, 170, 255);
                bottom = Color.FromArgb(36, 116, 219);
                border = Color.FromArgb(96, 184, 255);
                tc = Color.White;
            }
            else
            {
                top = FillTop; bottom = FillBottom; border = BorderC; tc = TextC;
            }

            if (hover) { top = Shade(top, 16); bottom = Shade(bottom, 16); }
            if (down) { top = Shade(top, -14); bottom = Shade(bottom, -14); }

            if (!Enabled)
            {
                top = Color.FromArgb(38, 43, 55);
                bottom = Color.FromArgb(31, 35, 45);
                border = Color.FromArgb(50, 56, 70);
                tc = Color.FromArgb(112, 120, 136);
            }

            using (GraphicsPath p = Card.Round(r, Radius))
            {
                using (var b = new LinearGradientBrush(r, top, bottom, 90f))
                    g.FillPath(b, p);
                using (var pen = new Pen(border))
                    g.DrawPath(pen, p);
            }
            using (var pen = new Pen(Color.FromArgb(36, 255, 255, 255)))
                g.DrawLine(pen, Radius, 1, Width - Radius - 1, 1);

            TextRenderer.DrawText(g, Text, Font, r, tc,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
    // =================================================================
    //  关闭确认对话框
    // =================================================================
    class CloseDialog : Form
    {
        public int Choice;   // 0 取消 1 托盘 2 退出
        CheckBox chk;

        RButton Mk(string text, int x, int y, int w, int h, bool primary)
        {
            var b = new RButton();
            b.Text = text;
            b.Primary = primary;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.Font = new Font("Microsoft YaHei UI", 9.5f);
            return b;
        }

        public bool Remember { get { return chk.Checked; } }

        public CloseDialog()
        {
            Text = "关闭 DJI 4G 助手";
            Size = new Size(460, 268);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Pal.Card;
            ForeColor = Pal.Fg;
            Font = new Font("Microsoft YaHei UI", 9.5f);

            var l1 = new Label();
            l1.Text = "要关闭窗口吗？";
            l1.Font = new Font("Microsoft YaHei UI", 12.5f, FontStyle.Bold);
            l1.Location = new Point(24, 20);
            l1.AutoSize = true;
            Controls.Add(l1);

            var l2 = new Label();
            l2.Text = "关闭窗口后程序会继续在后台运行（托盘），短信照常接收。\r\n如果要彻底停止并断开 4G，请选择「退出程序」。";
            l2.Location = new Point(24, 58);
            l2.Size = new Size(410, 46);
            l2.ForeColor = Pal.Dim;
            Controls.Add(l2);

            chk = new CheckBox();
            chk.Text = "以后关闭时直接最小化到托盘，不再询问";
            chk.Location = new Point(24, 112);
            chk.Size = new Size(410, 24);
            chk.ForeColor = Pal.Dim;
            Controls.Add(chk);

            var bTray = Mk("最小化到托盘", 24, 156, 130, 40, true);
            bTray.Click += delegate { Choice = 1; DialogResult = DialogResult.OK; };
            Controls.Add(bTray);

            var bExit = Mk("退出程序", 164, 156, 110, 40, false);
            bExit.Click += delegate { Choice = 2; DialogResult = DialogResult.OK; };
            Controls.Add(bExit);

            var bCancel = Mk("取消", 284, 156, 100, 40, false);
            bCancel.Click += delegate { Choice = 0; DialogResult = DialogResult.Cancel; };
            Controls.Add(bCancel);

            AcceptButton = bTray;
            CancelButton = bCancel;
        }
    }

    // =================================================================
    //  输入对话框
    // =================================================================
    class AskForm : Form
    {
        public string Value = "";
        TextBox tb;

        public AskForm(string title, string tip, string init)
        {
            Text = title;
            Size = new Size(420, 200);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            BackColor = Pal.Card;
            ForeColor = Pal.Fg;
            Font = new Font("Microsoft YaHei UI", 9.5f);

            var lbl = new Label();
            lbl.Text = tip;
            lbl.Location = new Point(20, 18);
            lbl.Size = new Size(370, 40);
            lbl.ForeColor = Pal.Dim;
            Controls.Add(lbl);

            tb = new TextBox();
            tb.Text = init;
            tb.Location = new Point(20, 64);
            tb.Size = new Size(370, 28);
            tb.BackColor = Color.FromArgb(12, 15, 20);
            tb.ForeColor = Pal.Fg;
            tb.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(tb);

            var ok = new Button();
            ok.Text = "保存";
            ok.Location = new Point(220, 112);
            ok.Size = new Size(80, 32);
            ok.FlatStyle = FlatStyle.Flat;
            ok.BackColor = Pal.Acc;
            ok.ForeColor = Color.White;
            ok.FlatAppearance.BorderSize = 0;
            ok.Click += delegate { Value = tb.Text.Trim(); DialogResult = DialogResult.OK; };
            Controls.Add(ok);

            var cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(310, 112);
            cancel.Size = new Size(80, 32);
            cancel.FlatStyle = FlatStyle.Flat;
            cancel.BackColor = Color.FromArgb(30, 36, 47);
            cancel.ForeColor = Pal.Fg;
            cancel.FlatAppearance.BorderColor = Pal.Line;
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    // =================================================================
    //  主窗口
    // =================================================================
    class MainForm : Form
    {
        int currentPage;
        int initialPage;

        Panel header, sidebar, pageHost;
        Label lblTitle, lblSub, lblPill, lblClock;
        NavButton nav0, nav1, nav2;

        Panel[] pages = new Panel[3];

        // 状态页
        SignalRing ring;
        Label lblSimState, lblSimSub, lblCarrier, lblNet;
        Label lblIp, lblImei, lblNetState;
        Button btnNet;
        Label lblNum, lblNumSrc, lblImsi, lblSpn;
        Label lblSesRx, lblSesTx, lblDayRx, lblDayTx, lblMonRx, lblMonTx;
        Button btnDetectNum, btnNetSettings, btnRefresh;

        // 短信页
        Label lblSmsState, lblSmsHint;
        ListView lv;
        TextBox txtDetail, tbTo, tbBody;
        Button btnSmsRead, btnSmsDel, btnSmsSend;

        // 驱动页
        Label lblDrvBig, lblDrvSub;
        Button btnDrvCheck, btnDrvInstall, btnDevMgr;
        TextBox txtDrvLog;

        Traffic traffic = new Traffic();
        Modem modem = new Modem();
        System.Windows.Forms.Timer statusTimer;
        int tick;
        volatile bool statBusy;
        volatile bool numberBusy;
        volatile bool smsBusy;
        volatile bool netBusy;
        bool netOn;
        bool startHidden;
        readonly object modemLock = new object();
        readonly ToolTip tip = new ToolTip();
        System.Windows.Forms.Timer smsDebounce;
        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem miShow, miNet, miAuto, miExit;
        bool reallyExit;
        bool smsFromUrc;
        bool trayTipShown;
        System.Windows.Forms.Timer smsPoll;
        string detectedNumber = "";
        string detectedImsi = "";
        string detectedSpn = "";
        bool numberTried;

        public MainForm(int startPage, bool startHidden)
        {
            initialPage = startPage;
            this.startHidden = startHidden;
            Text = "DJI 4G 助手";
            Font = new Font("Microsoft YaHei UI", 9.5f);
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(1000, 760);
            MinimumSize = new Size(900, 660);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Pal.Bg;
            ForeColor = Pal.Fg;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildShell();
            BuildStatusPage();
            BuildSmsPage();
            BuildDriverPage();
            SwitchPage(initialPage >= 0 && initialPage <= 2 ? initialPage : 0);

            float uiScale = Dpi.Scale;
            if (uiScale > 1.001f)
            {
                SuspendLayout();
                Scale(new SizeF(uiScale, uiScale));
                Size = new Size((int)(1000 * uiScale), (int)(760 * uiScale));
                MinimumSize = new Size((int)(900 * uiScale), (int)(660 * uiScale));
                ResumeLayout(true);
            }
            SetupTips();
            BuildTray();

            modem.NewSms += delegate { OnNewSms(); };

            var waiter = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        if (Program.ShowEvent == null) break;
                        if (!Program.ShowEvent.WaitOne(1000)) continue;
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate() { ShowFromTray(); });
                        }
                        catch { }
                    }
                    catch { break; }
                }
            });
            waiter.IsBackground = true;
            waiter.Start();
            smsDebounce = new System.Windows.Forms.Timer();
            smsDebounce.Interval = 800;
            smsDebounce.Tick += delegate
            {
                smsDebounce.Stop();
                RefreshInbox();
            };
            smsPoll = new System.Windows.Forms.Timer();
            smsPoll.Interval = 30000;
            smsPoll.Tick += delegate
            {
                if (currentPage == 1 && !smsBusy) RefreshInbox();
            };

            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized) { Hide(); ShowInTaskbar = false; }
            };

            statusTimer = new System.Windows.Forms.Timer();
            statusTimer.Interval = 3000;
            statusTimer.Tick += delegate { SafeUpdate(); };

            Shown += delegate
            {

                foreach (string line in EnvCheck.Run()) DrvLog(line);
                CheckDriver();
                UpdateStatus();
                StartWatchdog();
                StartSmsWatch();
                InitNetOff();
                statusTimer.Start();
                smsPoll.Start();
                if (startHidden) { Hide(); ShowInTaskbar = false; }
            };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {

                if (!reallyExit && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.ApplicationExitCall)
                {
                    int action;
                    if (Settings.Get("closeAction", "") == "tray")
                    {
                        action = 1;
                    }
                    else
                    {
                        using (var dlg = new CloseDialog())
                        {
                            dlg.ShowDialog(this);
                            action = dlg.Choice;
                            if (action == 1 && dlg.Remember) Settings.Set("closeAction", "tray");
                        }
                    }

                    if (action == 0) { e.Cancel = true; return; }

                    if (action == 1)
                    {
                        e.Cancel = true;
                        Hide();
                        ShowInTaskbar = false;
                        if (!trayTipShown && tray != null)
                        {
                            trayTipShown = true;
                            tray.ShowBalloonTip(5000, "DJI 4G 助手",
                                "程序仍在后台运行（图标可能在 ^ 折叠区）。\r\n点击本气泡、双击托盘图标，或再次运行程序都能唤出窗口。", ToolTipIcon.Info);
                        }
                        return;
                    }

                    reallyExit = true;
                }
                statusTimer.Stop();
                if (smsPoll != null) smsPoll.Stop();
                if (smsDebounce != null) smsDebounce.Stop();
                traffic.Save();
                modem.Close();
                try { NetSwitch.ForceOff(); } catch { }
                if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            };
        }

        // ---------------- 骨架 ----------------
        void BuildShell()
        {
            header = new Panel();
            header.Location = new Point(0, 0);
            header.Size = new Size(Width, 84);
            header.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            header.Paint += PaintHeader;
            Controls.Add(header);

            lblTitle = new Label();
            lblTitle.Text = "DJI 4G 助手";
            lblTitle.Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
            lblTitle.ForeColor = Color.White;
            lblTitle.AutoSize = true;
            lblTitle.BackColor = Color.Transparent;
            lblTitle.Location = new Point(78, 18);
            header.Controls.Add(lblTitle);

            lblSub = new Label();
            lblSub.Text = "正在初始化…";
            lblSub.Font = new Font("Microsoft YaHei UI", 9f);
            lblSub.ForeColor = Color.FromArgb(170, 185, 210);
            lblSub.AutoSize = true;
            lblSub.BackColor = Color.Transparent;
            lblSub.Location = new Point(80, 50);
            header.Controls.Add(lblSub);

            lblClock = new Label();
            lblClock.Font = new Font("Segoe UI", 9f);
            lblClock.ForeColor = Color.FromArgb(160, 175, 200);
            lblClock.AutoSize = true;
            lblClock.BackColor = Color.Transparent;
            lblClock.Text = DateTime.Now.ToString("HH:mm");
            lblClock.Location = new Point(Width - 70, 30);
            lblClock.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            header.Controls.Add(lblClock);

            lblPill = new Label();
            lblPill.Text = "● 检测中";
            lblPill.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblPill.ForeColor = Color.FromArgb(255, 220, 120);
            lblPill.AutoSize = true;
            lblPill.BackColor = Color.Transparent;
            lblPill.Location = new Point(Width - 210, 31);
            lblPill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            header.Controls.Add(lblPill);

            sidebar = new Panel();
            sidebar.Location = new Point(0, 84);
            sidebar.Size = new Size(196, Height - 84);
            sidebar.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            sidebar.BackColor = Pal.Bg;
            Controls.Add(sidebar);

            nav0 = new NavButton(); nav0.Text = "状态总览"; nav0.Kind = 0;
            nav0.Location = new Point(0, 16); nav0.Width = 196;
            nav0.Click += delegate { SwitchPage(0); };
            sidebar.Controls.Add(nav0);

            nav1 = new NavButton(); nav1.Text = "短信中心"; nav1.Kind = 1;
            nav1.Location = new Point(0, 66); nav1.Width = 196;
            nav1.Click += delegate { SwitchPage(1); };
            sidebar.Controls.Add(nav1);

            nav2 = new NavButton(); nav2.Text = "驱动管理"; nav2.Kind = 2;
            nav2.Location = new Point(0, 116); nav2.Width = 196;
            nav2.Click += delegate { SwitchPage(2); };
            sidebar.Controls.Add(nav2);

            pageHost = new Panel();
            pageHost.Location = new Point(196, 84);
            pageHost.Size = new Size(Width - 196, Height - 84);
            pageHost.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            pageHost.BackColor = Pal.Bg;
            Controls.Add(pageHost);
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, header.Width, header.Height);
            using (var b = new LinearGradientBrush(r,
                Color.FromArgb(22, 34, 56), Color.FromArgb(10, 13, 19), 15f))
                g.FillRectangle(b, r);
            using (var pen = new Pen(Color.FromArgb(30, 38, 52)))
                g.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);

            // logo
            var lr = new Rectangle(24, 22, 40, 40);
            using (GraphicsPath p = Card.Round(lr, 11))
            using (var b = new LinearGradientBrush(lr, Color.FromArgb(64, 158, 255), Color.FromArgb(84, 232, 200), 45f))
                g.FillPath(b, p);
            using (var f = new Font("Segoe UI", 13f, FontStyle.Bold))
            using (var b = new SolidBrush(Color.White))
                g.DrawString("4G", f, b, 30, 28);
        }

        void SwitchPage(int idx)
        {
            currentPage = idx;
            nav0.Selected = idx == 0; nav0.Invalidate();
            nav1.Selected = idx == 1; nav1.Invalidate();
            nav2.Selected = idx == 2; nav2.Invalidate();
            for (int i = 0; i < 3; i++)
            {
                if (pages[i] != null) pages[i].Visible = i == idx;
            }
            if (idx == 1) { try { RefreshInbox(); } catch { } }
        }

        Panel NewPage()
        {
            var p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = Pal.Bg;
            pageHost.Controls.Add(p);
            return p;
        }

        Label Lbl(string text, int x, int y, int w, int h, float size, Color c, bool bold)
        {
            var l = new Label();
            l.Text = text;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            l.ForeColor = c;
            l.BackColor = Color.Transparent;
            return l;
        }

        Button Btn(string text, int x, int y, int w, int h, bool primary)
        {
            var b = new RButton();
            b.Text = text;
            b.Primary = primary;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.Font = new Font("Microsoft YaHei UI", 9.5f);
            return b;
        }

        // ---------------- 状态页 ----------------
        void BuildStatusPage()
        {
            var page = NewPage();
            pages[0] = page;

            // 左：信号卡
            var c1 = new Card();
            c1.Location = new Point(24, 16);
            c1.Size = new Size(300, 240);
            page.Controls.Add(c1);

            c1.Controls.Add(Lbl("网络状态", 20, 16, 120, 22, 10f, Pal.Dim, false));

            ring = new SignalRing();
            ring.Location = new Point(70, 32);
            ring.Size = new Size(160, 160);
            c1.Controls.Add(ring);

            lblSimState = Lbl("—", 20, 200, 260, 26, 11f, Pal.Warn, true);
            lblSimState.TextAlign = ContentAlignment.MiddleCenter;
            c1.Controls.Add(lblSimState);

            // 右：本机信息卡
            var c2 = new Card();
            c2.Location = new Point(340, 16);
            c2.Size = new Size(420, 240);
            page.Controls.Add(c2);

            c2.Controls.Add(Lbl("本机信息", 20, 16, 120, 22, 10f, Pal.Dim, false));

            c2.Controls.Add(Lbl("手机号码", 20, 48, 70, 20, 9f, Pal.Dim, false));
            lblNum = Lbl("未识别", 96, 44, 220, 28, 12f, Pal.Fg, true);
            c2.Controls.Add(lblNum);
            btnDetectNum = Btn("识别", 320, 42, 76, 30, false);
            btnDetectNum.Click += delegate { DetectNumber(true); };
            c2.Controls.Add(btnDetectNum);

            lblNumSrc = Lbl("", 96, 72, 300, 18, 8f, Pal.Dim, false);
            c2.Controls.Add(lblNumSrc);

            c2.Controls.Add(Lbl("运营商", 20, 104, 70, 20, 9f, Pal.Dim, false));
            lblCarrier = Lbl("—", 96, 100, 300, 24, 10f, Pal.Fg, false);
            c2.Controls.Add(lblCarrier);

            c2.Controls.Add(Lbl("IMSI", 20, 136, 70, 20, 9f, Pal.Dim, false));
            lblImsi = Lbl("—", 96, 132, 300, 24, 10f, Pal.Fg, false);
            c2.Controls.Add(lblImsi);

            c2.Controls.Add(Lbl("ICCID", 20, 168, 70, 20, 9f, Pal.Dim, false));
            lblSpn = Lbl("—", 96, 164, 300, 24, 9f, Pal.Fg, false);
            c2.Controls.Add(lblSpn);

            c2.Controls.Add(Lbl("IMEI", 20, 200, 70, 20, 9f, Pal.Dim, false));
            lblImei = Lbl("—", 96, 196, 300, 24, 9f, Pal.Fg, false);
            c2.Controls.Add(lblImei);

            // 流量卡
            var c3 = new Card();
            c3.Location = new Point(24, 268);
            c3.Size = new Size(736, 120);
            page.Controls.Add(c3);
            c3.Controls.Add(Lbl("流量统计", 20, 14, 120, 22, 10f, Pal.Dim, false));

            string[] caps = { "本次使用", "今日", "本月" };
            for (int i = 0; i < 3; i++)
            {
                int x = 24 + i * 240;
                c3.Controls.Add(Lbl(caps[i], x, 38, 120, 20, 8.5f, Pal.Dim, false));
            }
            lblSesRx = Lbl("↓ 0 B", 24, 58, 150, 22, 10f, Pal.Acc, true);
            lblSesTx = Lbl("↑ 0 B", 24, 82, 150, 22, 10f, Pal.Acc2, true);
            c3.Controls.Add(lblSesRx); c3.Controls.Add(lblSesTx);

            lblDayRx = Lbl("↓ 0 B", 264, 58, 150, 22, 10f, Pal.Acc, true);
            lblDayTx = Lbl("↑ 0 B", 264, 82, 150, 22, 10f, Pal.Acc2, true);
            c3.Controls.Add(lblDayRx); c3.Controls.Add(lblDayTx);

            lblMonRx = Lbl("↓ 0 B", 504, 58, 150, 22, 10f, Pal.Acc, true);
            lblMonTx = Lbl("↑ 0 B", 504, 82, 150, 22, 10f, Pal.Acc2, true);
            c3.Controls.Add(lblMonRx); c3.Controls.Add(lblMonTx);

            // 连接信息卡
            var c4 = new Card();
            c4.Location = new Point(24, 396);
            c4.Size = new Size(736, 150);
            page.Controls.Add(c4);
            c4.Controls.Add(Lbl("连接", 20, 10, 60, 22, 10f, Pal.Dim, false));
            lblIp = Lbl("—", 80, 8, 300, 26, 11f, Pal.Fg, true);
            c4.Controls.Add(lblIp);
            lblNet = Lbl("—", 20, 48, 690, 40, 9f, Pal.Dim, false);
            c4.Controls.Add(lblNet);
            lblNetState = Lbl("4G 数据：等待中…", 20, 104, 520, 24, 10f, Pal.Warn, false);
            c4.Controls.Add(lblNetState);
            btnNet = Btn("重新连接", 600, 100, 110, 32, false);
            btnNet.Click += delegate { ToggleNet(); };
            c4.Controls.Add(btnNet);

            btnRefresh = Btn("立即刷新", 24, 562, 110, 34, true);
            btnRefresh.Click += delegate { UpdateStatus(); };
            page.Controls.Add(btnRefresh);

            btnNetSettings = Btn("适配器设置", 144, 562, 110, 34, false);
            btnNetSettings.Click += delegate { try { Process.Start("ncpa.cpl"); } catch { } };
            page.Controls.Add(btnNetSettings);
        }

        // ---------------- 短信页 ----------------
        void BuildSmsPage()
        {
            var page = NewPage();
            pages[1] = page;

            var c = new Card();
            c.Location = new Point(24, 16);
            c.Size = new Size(736, 300);
            page.Controls.Add(c);

            lblSmsState = Lbl("检测中…", 20, 12, 690, 22, 9f, Pal.Dim, false);
            c.Controls.Add(lblSmsState);
            c.Controls.Add(Lbl("时间", 22, 42, 100, 18, 8.5f, Pal.Dim, false));
            c.Controls.Add(Lbl("号码", 142, 42, 100, 18, 8.5f, Pal.Dim, false));
            c.Controls.Add(Lbl("内容", 262, 42, 100, 18, 8.5f, Pal.Dim, false));

            lv = new ListView();
            lv.Location = new Point(20, 64);
            lv.Size = new Size(696, 222);
            lv.View = View.Details;
            lv.HeaderStyle = ColumnHeaderStyle.None;
            lv.FullRowSelect = true;
            
            lv.BackColor = Color.FromArgb(14, 17, 23);
            lv.ForeColor = Pal.Fg;
            lv.BorderStyle = BorderStyle.None;
            lv.Font = new Font("Microsoft YaHei UI", 9f);
            lv.Columns.Add("时间", 120);
            lv.Columns.Add("号码", 120);
            lv.Columns.Add("内容", 440);
            lv.SelectedIndexChanged += delegate
            {
                if (lv.SelectedItems.Count == 0) return;
                SmsItem m = lv.SelectedItems[0].Tag as SmsItem;
                if (m != null) txtDetail.Text = "[" + m.Date + "]  " + m.Number + "\r\n" + m.Body;
            };
            c.Controls.Add(lv);

            var d = new Card();
            d.Location = new Point(24, 328);
            d.Size = new Size(736, 104);
            page.Controls.Add(d);
            txtDetail = new TextBox();
            txtDetail.Multiline = true;
            txtDetail.ScrollBars = ScrollBars.Vertical;
            txtDetail.Location = new Point(16, 10);
            txtDetail.Size = new Size(704, 84);
            txtDetail.BackColor = Color.FromArgb(14, 17, 23);
            txtDetail.ForeColor = Pal.Dim;
            txtDetail.BorderStyle = BorderStyle.None;
            txtDetail.Font = new Font("Consolas", 9.5f);
            txtDetail.ReadOnly = true;
            d.Controls.Add(txtDetail);

            var m2 = new Card();
            m2.Location = new Point(24, 444);
            m2.Size = new Size(736, 160);
            page.Controls.Add(m2);

            m2.Controls.Add(Lbl("号码", 20, 16, 50, 20, 9f, Pal.Dim, false));
            tbTo = new TextBox();
            tbTo.Location = new Point(74, 12);
            tbTo.Size = new Size(190, 27);
            tbTo.BackColor = Color.FromArgb(14, 17, 23);
            tbTo.ForeColor = Pal.Fg;
            tbTo.BorderStyle = BorderStyle.FixedSingle;
            m2.Controls.Add(tbTo);

            m2.Controls.Add(Lbl("内容", 20, 56, 50, 20, 9f, Pal.Dim, false));
            tbBody = new TextBox();
            tbBody.Location = new Point(74, 50);
            tbBody.Size = new Size(500, 56);
            tbBody.Multiline = true;
            tbBody.BackColor = Color.FromArgb(14, 17, 23);
            tbBody.ForeColor = Pal.Fg;
            tbBody.BorderStyle = BorderStyle.FixedSingle;
            m2.Controls.Add(tbBody);

            btnSmsSend = Btn("发送短信", 590, 50, 120, 36, true);
            btnSmsSend.Click += delegate { SendSms(); };
            m2.Controls.Add(btnSmsSend);

            btnSmsRead = Btn("刷新", 20, 122, 80, 28, false);
            btnSmsRead.Click += delegate { RefreshInbox(); };
            m2.Controls.Add(btnSmsRead);

            btnSmsDel = Btn("删除选中", 110, 122, 90, 28, false);
            btnSmsDel.Click += delegate { DeleteSelected(); };
            m2.Controls.Add(btnSmsDel);

            lblSmsHint = Lbl("", 220, 126, 490, 22, 9f, Pal.Dim, false);
            m2.Controls.Add(lblSmsHint);
        }

        // ---------------- 驱动页 ----------------
        void BuildDriverPage()
        {
            var page = NewPage();
            pages[2] = page;

            var c = new Card();
            c.Location = new Point(24, 16);
            c.Size = new Size(736, 150);
            page.Controls.Add(c);

            lblDrvBig = Lbl("检查中…", 24, 18, 400, 34, 15f, Pal.Warn, true);
            c.Controls.Add(lblDrvBig);
            lblDrvSub = Lbl("", 24, 56, 680, 22, 9f, Pal.Dim, false);
            c.Controls.Add(lblDrvSub);

            btnDrvCheck = Btn("重新检测", 24, 92, 110, 36, false);
            btnDrvCheck.Click += delegate { CheckDriver(); };
            c.Controls.Add(btnDrvCheck);

            btnDrvInstall = Btn("安装驱动", 144, 92, 130, 36, true);
            btnDrvInstall.Click += delegate { InstallDriver(); };
            c.Controls.Add(btnDrvInstall);

            btnDevMgr = Btn("设备管理器", 284, 92, 120, 36, false);
            btnDevMgr.Click += delegate { try { Process.Start("devmgmt.msc"); } catch { } };
            c.Controls.Add(btnDevMgr);

            var d = new Card();
            d.Location = new Point(24, 178);
            d.Size = new Size(736, 400);
            page.Controls.Add(d);
            d.Controls.Add(Lbl("运行日志", 20, 12, 100, 20, 9f, Pal.Dim, false));

            txtDrvLog = new TextBox();
            txtDrvLog.Multiline = true;
            txtDrvLog.ScrollBars = ScrollBars.Vertical;
            txtDrvLog.Location = new Point(20, 38);
            txtDrvLog.Size = new Size(696, 344);
            txtDrvLog.BackColor = Color.FromArgb(12, 15, 20);
            txtDrvLog.ForeColor = Pal.Dim;
            txtDrvLog.BorderStyle = BorderStyle.None;
            txtDrvLog.Font = new Font("Consolas", 9f);
            txtDrvLog.ReadOnly = true;
            d.Controls.Add(txtDrvLog);
        }

        // ---------------- 数据刷新 ----------------
        void SafeUpdate()
        {
            try { UpdateStatus(); } catch { }
            tick++;
            if (tick % 20 == 0) traffic.Save();
        }

        void UpdateStatus()
        {
            if (statBusy) return;
            statBusy = true;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                ModemInfo mi = null;
                string port = null;
                try
                {
                    mi = ModemReader.Read();
                    port = Sys.AtPort();
                }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        try { ApplyStatus(mi, port); }
                        finally { statBusy = false; }
                    });
                }
                catch { statBusy = false; }
            });
        }

        void ApplyStatus(ModemInfo mi, string port)
        {
            if (mi == null || !mi.Found)
            {
                lblTitle.Text = "DJI 4G 助手";
                lblSub.Text = "未检测到模块，请确认设备已插入";
                lblPill.Text = "● 离线";
                lblPill.ForeColor = Pal.Err;
                lblSimState.Text = "未检测到模块";
                lblSimState.ForeColor = Pal.Err;
                ring.Percent = 0;
                ring.Center = "--";
                ring.Sub = "无信号";
                ring.RingColor = Pal.Err;
                ring.Invalidate();
                UpdateSmsState(port);
                return;
            }

            lblSub.Text = mi.Model + "   ·   固件 " + mi.Firmware;
            bool online = mi.Ip.Length > 0;
            lblPill.Text = online ? "● 在线" : "● 已注册";
            lblPill.ForeColor = online ? Pal.Ok : Pal.Warn;

            string sim = mi.SimState;
            bool simOk = sim.IndexOf("not inserted", StringComparison.OrdinalIgnoreCase) < 0 &&
                         sim.IndexOf("未插入") < 0;

            int pct = 0;
            if (mi.Dbm > -999) pct = (mi.Dbm + 113) * 100 / 60;
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;

            ring.Percent = simOk ? pct : 0;
            ring.Center = mi.Dbm > -999 ? mi.Dbm + " dBm" : "--";
            ring.Sub = simOk ? (pct + "% 信号") : "SIM 未就绪";
            ring.RingColor = pct >= 60 ? Pal.Ok : (pct >= 30 ? Pal.Warn : Pal.Err);
            ring.Invalidate();

            lblSimState.Text = simOk ? "SIM 就绪 · 网络正常" : "SIM 卡未识别";
            lblSimState.ForeColor = simOk ? Pal.Ok : Pal.Err;

            string carCn = detectedImsi.Length > 0 ? NumberInfo.CarrierFromImsi(detectedImsi) : "";
            string carTxt = (mi.Provider.Length > 0 ? mi.Provider : "未注册");
            if (carCn.Length > 0 && carCn.IndexOf("未知") < 0) carTxt += "   ·   " + carCn;
            lblCarrier.Text = carTxt + (mi.Dbm > -999 ? "      " + mi.Rssi : "");
            lblIp.Text = online ? "已连接   " + mi.Ip : mi.State;
            lblIp.ForeColor = online ? Pal.Ok : Pal.Fg;
            lblNet.Text = "接口 " + mi.Name + "      信号 " + mi.SignalPct +
                          "      网络注册 " + (online ? "已连接" : (mi.State.Length > 0 ? mi.State : "—"));

            lblImei.Text = mi.DeviceId;
            lblSpn.Text = mi.IccId;

            traffic.Update();
            lblSesRx.Text = "↓ " + Traffic.Fmt(traffic.SessionRx);
            lblSesTx.Text = "↑ " + Traffic.Fmt(traffic.SessionTx);
            lblDayRx.Text = "↓ " + Traffic.Fmt(traffic.DayRx);
            lblDayTx.Text = "↑ " + Traffic.Fmt(traffic.DayTx);
            lblMonRx.Text = "↓ " + Traffic.Fmt(traffic.MonRx);
            lblMonTx.Text = "↑ " + Traffic.Fmt(traffic.MonTx);

            UpdateSmsState(port);
            if (!numberTried && simOk)
            {
                numberTried = true;
                DetectNumber(false);
            }
            else
            {
                UpdateNumberLabels();
            }
        }
        string CurrentNumber()
        {
            if (!string.IsNullOrEmpty(detectedNumber)) return detectedNumber;
            return Settings.Get("number", "");
        }

        void UpdateNumberLabels()
        {
            string n = CurrentNumber();
            if (string.IsNullOrEmpty(n))
            {
                lblNum.Text = "未识别";
                lblNum.ForeColor = Pal.Warn;
                lblNumSrc.Text = "SIM 卡未写入号码，可点右侧「识别」手动登记";
            }
            else
            {
                lblNum.Text = NumberInfo.Format(n);
                lblNum.ForeColor = Pal.Fg;
                bool manual = Settings.Get("number", "") == n;
                lblNumSrc.Text = manual ? "本地登记（SIM 卡未提供）" : "来源：SIM 卡";
            }
        }

        void DetectNumber(bool askWhenFail)
        {
            if (numberBusy) return;
            numberBusy = true;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string imsi = "", num = "", err = null;
                lock (modemLock)
                {
                    try
                    {
                        string port = Sys.AtPort();
                        if (port == null) err = "串口驱动未安装，无法读取 SIM 卡信息。";
                        else if (!modem.Open(port)) err = "打开 " + port + " 失败。";
                        else
                        {
                            Match m = Regex.Match(modem.Cmd("AT+CIMI", 1200), @"(\d{15})");
                            if (m.Success) imsi = m.Groups[1].Value;
                            num = NumberFinder.Detect(modem);
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        OnNumberDetected(imsi, num, err, askWhenFail);
                        numberBusy = false;
                    });
                }
                catch { numberBusy = false; }
            });
        }

        void OnNumberDetected(string imsi, string num, string err, bool askWhenFail)
        {
            if (imsi.Length > 0) { detectedImsi = imsi; lblImsi.Text = imsi; }
            if (!string.IsNullOrEmpty(num)) { detectedNumber = num; Settings.Set("number", num); }
            UpdateNumberLabels();

            if (!askWhenFail) return;
            if (err != null) { MessageBox.Show(err, "DJI 4G 助手"); return; }
            if (!string.IsNullOrEmpty(num)) { MessageBox.Show("已识别本机号码：" + NumberInfo.Format(num), "DJI 4G 助手"); return; }

            using (var dlg = new AskForm("登记本机号码",
                "这张 SIM 卡没有写入号码（国内运营商常见）。\n可以手动填一次，本程序会记住。", Settings.Get("number", "")))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string v = Regex.Replace(dlg.Value, @"\D", "");
                    if (v.Length >= 6) { detectedNumber = v; Settings.Set("number", v); UpdateNumberLabels(); }
                }
            }
        }
        // ---------------- 短信 ----------------
        void UpdateSmsState(string port)
        {
            if (port != null)
            {
                lblSmsState.Text = "AT 端口 " + port + "   ·   可收发短信";
                lblSmsState.ForeColor = Pal.Ok;
                btnSmsRead.Enabled = btnSmsDel.Enabled = btnSmsSend.Enabled = true;
            }
            else
            {
                lblSmsState.Text = "串口驱动未安装，短信功能不可用（请到「驱动管理」安装）";
                lblSmsState.ForeColor = Pal.Warn;
                btnSmsRead.Enabled = btnSmsDel.Enabled = btnSmsSend.Enabled = false;
            }
        }

        void EnsureOpen()
        {
            string port = Sys.AtPort();
            if (port == null) throw new Exception("没有可用的 AT 端口");
            if (!modem.IsOpen || modem.PortName != port)
                if (!modem.Open(port)) throw new Exception("打开 " + port + " 失败");
        }

        static string FmtDate(string d)
        {
            Match m = Regex.Match(d, @"(\d{2})/(\d{2})/(\d{2}),(\d{2}):(\d{2})");
            if (!m.Success) return d;
            return "20" + m.Groups[1].Value + "-" + m.Groups[2].Value + "-" + m.Groups[3].Value +
                   " " + m.Groups[4].Value + ":" + m.Groups[5].Value;
        }

        void RefreshInbox()
        {
            if (smsBusy) return;
            smsBusy = true;
            lblSmsHint.Text = "读取中…";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                List<SmsItem> list = null;
                string err = null;
                lock (modemLock)
                {
                    try { EnsureOpen(); list = modem.ReadInbox(); list.Reverse(); }
                    catch (Exception ex) { err = ex.Message; }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (err != null) lblSmsHint.Text = "读取失败: " + err;
                        else
                        {
                            lv.BeginUpdate();
                            lv.Items.Clear();
                            foreach (SmsItem m in list)
                            {
                                var it = new ListViewItem(FmtDate(m.Date));
                                it.SubItems.Add(m.Number);
                                string prev = m.Body.Replace("\r", " ").Replace("\n", " ");
                                if (prev.Length > 80) prev = prev.Substring(0, 80) + "…";
                                it.SubItems.Add(prev);
                                it.Tag = m;
                                lv.Items.Add(it);
                            }
                            lv.EndUpdate();
                            lblSmsHint.Text = "共 " + list.Count + " 条（点击查看全文）";
                            if (lv.Items.Count > 0)
                            {
                                lv.Items[0].Selected = true;
                                lv.Select();
                            }
                            if (smsFromUrc && list.Count > 0 && tray != null)
                            {
                                smsFromUrc = false;
                                if (!Visible)
                                {
                                    string bd = list[0].Body;
                                    if (bd.Length > 60) bd = bd.Substring(0, 60) + "…";
                                    tray.ShowBalloonTip(3000, list[0].Number, bd, ToolTipIcon.Info);
                                }
                            }
                        }
                        smsBusy = false;
                    });
                }
                catch { smsBusy = false; }
            });
        }
        void DeleteSelected()
        {
            if (lv.SelectedItems.Count == 0) { lblSmsHint.Text = "先选中一条"; return; }
            SmsItem m = lv.SelectedItems[0].Tag as SmsItem;
            if (m == null || smsBusy) return;
            smsBusy = true;
            lblSmsHint.Text = "删除中…";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                bool ok = false; string err = null;
                lock (modemLock)
                {
                    try
                    {
                        EnsureOpen();
                        ok = true;
                        foreach (int idx in m.Indices) if (!modem.Delete(idx)) ok = false;
                    }
                    catch (Exception ex) { err = ex.Message; }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        lblSmsHint.Text = err != null ? ("删除失败: " + err) : (ok ? "已删除" : "删除失败");
                        smsBusy = false;
                        RefreshInbox();
                    });
                }
                catch { smsBusy = false; }
            });
        }
        void SendSms()
        {
            string num = tbTo.Text.Trim();
            string body = tbBody.Text;
            if (num.Length == 0 || body.Length == 0) { lblSmsHint.Text = "请填写号码和内容"; return; }
            if (smsBusy) return;
            smsBusy = true;
            btnSmsSend.Enabled = false;
            lblSmsHint.Text = "发送中…";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string err = null;
                lock (modemLock)
                {
                    try { EnsureOpen(); err = modem.Send(num, body); }
                    catch (Exception ex) { err = ex.Message; }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        btnSmsSend.Enabled = true;
                        smsBusy = false;
                        if (err == null) { lblSmsHint.Text = "发送成功"; tbBody.Text = ""; }
                        else lblSmsHint.Text = "发送失败: " + err;
                    });
                }
                catch { smsBusy = false; }
            });
        }
        // ---------------- 驱动 ----------------
        void DrvLog(string s)
        {
            if (txtDrvLog.TextLength > 40000) txtDrvLog.Clear();
            txtDrvLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + "\r\n");
        }

        void BuildTray()
        {
            trayMenu = new ContextMenuStrip();
            miShow = new ToolStripMenuItem("显示主界面");
            miShow.Click += delegate { ShowFromTray(); };
            miNet = new ToolStripMenuItem("开启网络");
            miNet.Click += delegate { ToggleNet(); };
            miAuto = new ToolStripMenuItem("开机自动启动");
            miAuto.CheckOnClick = true;
            miAuto.Checked = IsAutoStart();
            miAuto.Click += delegate { SetAutoStart(miAuto.Checked); };
            miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { reallyExit = true; Close(); };

            trayMenu.Items.Add(miShow);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(miNet);
            trayMenu.Items.Add(miAuto);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(miExit);

            tray = new NotifyIcon();
            try { tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { tray.Icon = SystemIcons.Application; }
            tray.Text = "DJI 4G 助手";
            tray.Visible = true;
            tray.ContextMenuStrip = trayMenu;
            tray.DoubleClick += delegate { ShowFromTray(); };
            tray.BalloonTipClicked += delegate { ShowFromTray(); };
        }

        void ShowFromTray()
        {
            Show();
            ShowInTaskbar = true;
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        bool IsAutoStart()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("DJI4G") != null;
            }
            catch { return false; }
        }

        void SetAutoStart(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    if (on) k.SetValue("DJI4G", "\"" + Application.ExecutablePath + "\" --tray");
                    else k.DeleteValue("DJI4G", false);
                }
            }
            catch { }
        }

        void SetupTips()
        {
            tip.AutoPopDelay = 12000;
            tip.InitialDelay = 400;
            tip.ReshowDelay = 100;
            tip.ShowAlways = true;
            tip.SetToolTip(btnRefresh, "立即重新读取一次模块状态");
            tip.SetToolTip(btnNetSettings, "打开 Windows「网络连接」，可查看蜂窝适配器状态");
            tip.SetToolTip(btnNet, "开启后模块才能上网；点击关闭或退出软件会自动断网");
            tip.SetToolTip(btnDetectNum, "读取 SIM 卡里的本机号码，读不到可手动登记");
            tip.SetToolTip(btnSmsRead, "重新读取短信收件箱");
            tip.SetToolTip(btnSmsDel, "删除选中的那条短信");
            tip.SetToolTip(btnSmsSend, "发送短信，支持中文");
            tip.SetToolTip(btnDrvCheck, "重新检测串口驱动");
            tip.SetToolTip(btnDrvInstall, "安装内置的串口驱动，需要管理员权限");
            tip.SetToolTip(btnDevMgr, "打开 Windows 设备管理器");
        }

        void OnNewSms()
        {
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    smsFromUrc = true;
                    if (lblSmsHint != null) lblSmsHint.Text = "收到新短信，正在刷新…";
                    smsDebounce.Stop();
                    smsDebounce.Start();
                });
            }
            catch { }
        }

        void StartSmsWatch()
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                lock (modemLock)
                {
                    try
                    {
                        EnsureOpen();
                        modem.ClearRaised();
                    }
                    catch { }
                }
            });
        }

        void StartWatchdog()
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath,
                    "--watchdog " + Process.GetCurrentProcess().Id);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                Process.Start(psi);
            }
            catch { }
        }

        void ToggleNet()
        {
            if (netBusy) return;
            if (netOn) StartNetOff(); else StartNetOn();
        }

        void SetNetUiOff()
        {
            netOn = false;
            btnNet.Text = "开启网络";
            if (miNet != null) miNet.Text = "开启网络";
            lblNetState.Text = "4G 数据：未开启（点击「开启网络」连网）";
            lblNetState.ForeColor = Pal.Dim;
        }

        void InitNetOff()
        {
            lblNetState.Text = "4G 数据：未开启（点击「开启网络」连网）";
            lblNetState.ForeColor = Pal.Dim;
            btnNet.Text = "开启网络";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try { NetSwitch.ForceOff(); } catch { }
            });
        }

        void StartNetOn()
        {
            if (netBusy) return;
            netBusy = true;
            btnNet.Enabled = false;
            lblNetState.Text = "4G 数据：正在开启…";
            lblNetState.ForeColor = Pal.Warn;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                string msg = "";
                bool ok = false;
                try { ok = NetSwitch.Connect(out msg, 30000); }
                catch (Exception ex) { msg = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        netBusy = false;
                        btnNet.Enabled = true;
                        if (ok)
                        {
                            netOn = true;
                            btnNet.Text = "关闭网络";
                            if (miNet != null) miNet.Text = "关闭网络";
                            lblNetState.Text = "4G 数据：已开启（关闭软件会自动断网）";
                            lblNetState.ForeColor = Pal.Ok;
                            UpdateStatus();
                        }
                        else
                        {
                            netOn = false;
                            btnNet.Text = "开启网络";
                            lblNetState.Text = "4G 数据：开启失败 - " + msg;
                            lblNetState.ForeColor = Pal.Err;
                        }
                    });
                }
                catch { netBusy = false; }
            });
        }

        void StartNetOff()
        {
            if (netBusy) return;
            netBusy = true;
            btnNet.Enabled = false;
            lblNetState.Text = "4G 数据：正在关闭…";
            lblNetState.ForeColor = Pal.Warn;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try { NetSwitch.ForceOff(); } catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        netBusy = false;
                        btnNet.Enabled = true;
                        SetNetUiOff();
                        UpdateStatus();
                    });
                }
                catch { netBusy = false; }
            });
        }
        void CheckDriver()
        {
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                List<string> ports = Sys.BaiwangComPorts();
                bool hasDev = false;
                try
                {
                    var q = new ManagementObjectSearcher(
                        "SELECT PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_2CA3%'").Get();
                    foreach (ManagementObject mo in q) { hasDev = true; break; }
                }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate { ApplyDriver(ports, hasDev); });
                }
                catch { }
            });
        }

        void ApplyDriver(List<string> ports, bool hasDev)
        {
            if (ports.Count > 0)
            {
                lblDrvBig.Text = "驱动已就绪";
                lblDrvBig.ForeColor = Pal.Ok;
                var names = new List<string>();
                foreach (string p in ports) names.Add(p.Split('|')[0]);
                lblDrvSub.Text = "可用端口：" + string.Join("   ", names.ToArray());
                btnDrvInstall.Visible = true;
                btnDrvInstall.Text = "重新安装驱动";
                btnDrvInstall.Enabled = EnvCheck.CanInstall();
                DrvLog("已检测到串口: " + string.Join(", ", names.ToArray()));
            }
            else if (!hasDev)
            {
                lblDrvBig.Text = "模块未连接";
                lblDrvBig.ForeColor = Pal.Err;
                lblDrvSub.Text = "请插入模块后再检测";
                btnDrvInstall.Visible = true;
                btnDrvInstall.Text = "安装驱动";
                btnDrvInstall.Enabled = EnvCheck.CanInstall();
            }
            else
            {
                lblDrvBig.Text = "串口驱动未安装";
                lblDrvBig.ForeColor = Pal.Warn;
                lblDrvSub.Text = "安装后即可收发短信（上网不需要驱动）";
                btnDrvInstall.Visible = true;
                btnDrvInstall.Text = "安装驱动";
                btnDrvInstall.Enabled = EnvCheck.CanInstall();
            }
        }
        void InstallDriver()
        {
            DrvLog("开始安装驱动（会弹出 UAC，请点“是”）…");
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--install-driver");
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    DrvLog("安装进程退出码: " + p.ExitCode);
                }
            }
            catch (Exception ex)
            {
                DrvLog("安装被取消或没有权限: " + ex.Message);
                return;
            }
            Thread.Sleep(1500);
            try
            {
                if (File.Exists(Installer.LogPath))
                {
                    DrvLog("---- 安装输出 ----");
                    DrvLog(File.ReadAllText(Installer.LogPath, Encoding.UTF8).Trim());
                }
            }
            catch { }

            CheckDriver();
            if (Sys.BaiwangComPorts().Count == 0)
            {
                DrvLog("");
                DrvLog("【未成功】请确认设备已插入，重插模块后再试。");
                lblDrvSub.Text = "安装未生效，请重插模块后重试";
            }
            else
            {
                lblDrvSub.Text = "驱动安装成功，短信功能已可用";
                numberTried = false;
            }
            UpdateStatus();
        }
    }
}
