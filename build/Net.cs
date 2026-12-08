using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Dji4G
{
    // =================================================================
    //  网络开关（L1：连接/断开，无需管理员权限）
    // =================================================================
    static class NetSwitch
    {
        public static string InterfaceName()
        {
            string raw = Sys.Netsh("mbn", "show", "interfaces");
            Dictionary<string, string> h = Sys.ParseKv(raw);
            string n = Sys.Pick(h, "Name", "名称");
            return n.Length > 0 ? n : null;
        }

        public static string FirstProfile()
        {
            string raw = Sys.Netsh("mbn", "show", "profiles");
            foreach (string line in raw.Split('\n'))
            {
                Match m = Regex.Match(line.Trim(),
                    "^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$");
                if (m.Success) return m.Value;
            }
            return null;
        }

        public static bool HasIp()
        {
            NetworkInterface ni = Sys.FindWwan();
            if (ni == null) return false;
            try
            {
                foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                {
                    if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        string s = u.Address.ToString();
                        if (!s.StartsWith("169.254")) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static bool Connect(out string msg, int waitMs)
        {
            msg = "";
            string name = InterfaceName();
            if (name == null) { msg = "未检测到移动宽带接口"; return false; }

            Sys.Netsh("mbn", "set", "acstate", "interface=\"" + name + "\"", "state=autooff");
            Sys.Netsh("mbn", "set", "dataenablement", "interface=\"" + name + "\"", "profileset=internet", "mode=yes");

            if (HasIp()) { msg = "已连接"; return true; }

            string prof = FirstProfile();
            if (prof == null) { msg = "找不到 APN 配置"; return false; }

            Thread.Sleep(900);
            if (HasIp()) { msg = "已连接"; return true; }

            var sw = Stopwatch.StartNew();
            string last = "";
            while (sw.ElapsedMilliseconds < waitMs)
            {
                last = Sys.Netsh("mbn", "connect", "interface=\"" + name + "\"", "connmode=name", "name=" + prof);
                for (int i = 0; i < 10; i++)
                {
                    Thread.Sleep(500);
                    if (HasIp()) { msg = "已连接"; return true; }
                }
            }
            msg = last.Replace("\r", " ").Trim();
            if (msg.Length == 0) msg = "连接超时";
            return false;
        }

        public static void ForceOff()
        {
            string name = InterfaceName();
            if (name == null) return;
            Sys.Netsh("mbn", "disconnect", "interface=\"" + name + "\"");
            Sys.Netsh("mbn", "set", "dataenablement", "interface=\"" + name + "\"", "profileset=internet", "mode=no");
            Sys.Netsh("mbn", "set", "acstate", "interface=\"" + name + "\"", "state=autooff");
        }

        public static void RunWatchdog(int pid)
        {
            while (true)
            {
                try { Process.GetProcessById(pid); }
                catch { break; }
                Thread.Sleep(2000);
            }
            ForceOff();
        }
    }

    // =================================================================
    //  环境检查
    // =================================================================
    static class EnvCheck
    {
        public static bool Win10 = true;
        public static bool Is64 = true;
        public static bool SMode = false;
        public static bool HasPS = true;
        public static bool Admin = false;

        public static List<string> Run()
        {
            var lines = new List<string>();

            string prod = "Windows", build = "";
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        prod = Convert.ToString(k.GetValue("ProductName"));
                        build = Convert.ToString(k.GetValue("CurrentBuildNumber"));
                    }
                }
            }
            catch { }
            int bn = 0;
            int.TryParse(build, out bn);
            Win10 = bn >= 10240;
            lines.Add((Win10 ? "[OK] " : "[X]  ") + "系统版本：" + prod + "  Build " + build +
                      (Win10 ? "（满足 Win10 及以上）" : "（需要 Windows 10 及以上）"));

            Is64 = Environment.Is64BitOperatingSystem;
            lines.Add("[OK] 系统架构：" + (Is64 ? "64 位（amd64）" : "32 位（i386）") +
                      "，驱动包已包含 " + (Is64 ? "amd64" : "i386") + " 版本");

            SMode = false;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Policy"))
                {
                    if (k != null)
                    {
                        object o = k.GetValue("SkuPolicyRequired");
                        if (o != null && Convert.ToInt32(o) == 1) SMode = true;
                    }
                }
            }
            catch { }
            lines.Add((SMode ? "[X]  " : "[OK] ") + (SMode
                ? "系统处于 S 模式，无法安装非商店应用"
                : "非 S 模式，允许安装驱动程序"));

            Admin = false;
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                var p = new System.Security.Principal.WindowsPrincipal(id);
                Admin = p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { }
            lines.Add("[i]  当前权限：" + (Admin ? "管理员" : "普通用户（安装驱动时会自动提权）"));

            HasPS = File.Exists(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe"));
            lines.Add((HasPS ? "[OK] " : "[X]  ") + "PowerShell：" + (HasPS ? "可用" : "缺失，安装脚本无法运行"));

            return lines;
        }

        public static bool CanInstall()
        {
            return Win10 && HasPS && !SMode;
        }
    }
}
