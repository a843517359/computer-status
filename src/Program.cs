using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyVersion("1.9.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.9.0.0")]

namespace QingMonitor
{
    internal static class Program
    {
        public const string WindowTitle = "青衡 · 电脑状态监测";
        internal const string VersionLabel = "1.9.0";
        internal const int CloseForUpdateMessage = 0x8514;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        [STAThread]
        static void Main(string[] args)
        {
            AppPaths.Ensure();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Contains("--exit-for-update"))
            {
                IntPtr existing = FindWindow(null, WindowTitle);
                if (existing != IntPtr.Zero && !PostMessage(existing, CloseForUpdateMessage, IntPtr.Zero, IntPtr.Zero)) Environment.ExitCode = 1;
                return;
            }
            if (args.Length > 0 && args[0] == "--diagnose")
            {
                try
                {
                    using (var collector = new TelemetryCollector())
                    {
                        bool sensors = args.Contains("--sensors");
                        bool processNetwork = args.Contains("--process-network");
                        collector.Collect(sensors, processNetwork);
                        collector.WaitForSlowSources();
                        Thread.Sleep(1200);
                        Snapshot sample = collector.Collect(sensors, processNetwork);
                        string target = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(AppPaths.Data, "diagnostics.json");
                        File.WriteAllText(target, ReportJson.Serialize(sample), Encoding.UTF8);
                    }
                }
                catch (Exception ex) { AppPaths.Log(ex); Environment.ExitCode = 1; }
                return;
            }
            if (args.Length > 0 && args[0] == "--preview")
            {
                using (var form = new MainForm(true))
                {
                    form.Show();
                    form.WindowState = FormWindowState.Normal;
                    Application.DoEvents();
                    form.CapturePreview(args.Length > 1 ? args[1] : Path.Combine(AppPaths.Data, "preview.png"));
                    form.CloseForReal();
                }
                return;
            }
            int waitIndex = Array.IndexOf(args, "--wait-for-pid");
            int waitPid;
            if (waitIndex >= 0 && waitIndex + 1 < args.Length && int.TryParse(args[waitIndex + 1], out waitPid))
            {
                try { using (var previous = Process.GetProcessById(waitPid)) { if (!previous.WaitForExit(10000)) return; } }
                catch (ArgumentException) { }
            }
            bool created;
            using (var mutex = new Mutex(true, "Local\\QingMonitor.Desktop.v1", out created))
            {
                if (!created)
                {
                    IntPtr hwnd = FindWindow(null, WindowTitle);
                    if (hwnd != IntPtr.Zero) { ShowWindow(hwnd, 9); SetForegroundWindow(hwnd); }
                    return;
                }
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) { AppPaths.Log(e.Exception); MessageBox.Show(e.Exception.Message, "青衡", MessageBoxButtons.OK, MessageBoxIcon.Warning); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) { AppPaths.Log(e.ExceptionObject as Exception); };
                // Only the first real instance may finish a pending release handoff.
                try { UpgradeData.Complete(AppDomain.CurrentDomain.BaseDirectory); }
                catch (Exception ex) { AppPaths.Log(ex); }
                try { AutoStart.MigrateExisting(); } catch (Exception ex) { AppPaths.Log(ex); }
                Application.Run(new MainForm(false));
            }
        }
    }

    public static class AppPaths
    {
        public static readonly string Data = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
        public static void Ensure() { Directory.CreateDirectory(Data); }
        public static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Ensure();
                string file = Path.Combine(Data, "error.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("s") + " " + ex + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }

    public sealed class Settings
    {
        public int IntervalSeconds = 2;
        public int CpuThreshold = 90;
        public int MemoryThreshold = 85;
        public int DiskThreshold = 90;
        public bool EnableSensors = true;
        public bool Notifications = true;
        public bool KeepHistory = true;
        public bool SaveReplays;
        public bool GroupApplications;
        public bool OverlayGroupApplications;
        public bool CloseToTray = true;
        public bool OverlayEnabled = true;
        public bool OverlayTopMost = true;
        public bool OverlayLocked = false;
        public int OverlayOpacity = 82;
        public int OverlayFontSize = 10;
        public int OverlayX = int.MinValue;
        public int OverlayY = int.MinValue;
        // Size preferences use 96-DPI logical pixels; zero follows the content.
        public int OverlayWidth = 0;
        public int OverlayHeight = 0;
        public string[] OverlayItems = { "cpu", "memory", "download", "upload", "diskRead", "diskWrite", "gpu" };
        public string OverlayDrive = Path.GetPathRoot(Environment.SystemDirectory);
        public string OverlayGpu = "";
        public bool OverlayShowTopProcesses = true;
        public int OverlayProcessCount = 3;
        public string OverlayProcessSort = "cpu";
        public void Validate()
        {
            IntervalSeconds = new[] { 2, 5, 10 }.Contains(IntervalSeconds) ? IntervalSeconds : 2;
            CpuThreshold = Math.Max(50, Math.Min(100, CpuThreshold));
            MemoryThreshold = Math.Max(50, Math.Min(100, MemoryThreshold));
            DiskThreshold = Math.Max(50, Math.Min(100, DiskThreshold));
            OverlayOpacity = Math.Max(40, Math.Min(100, OverlayOpacity));
            OverlayFontSize = Math.Max(9, Math.Min(14, OverlayFontSize));
            OverlayWidth = OverlayWidth <= 0 ? 0 : Math.Max(200, Math.Min(900, OverlayWidth));
            OverlayHeight = OverlayHeight <= 0 ? 0 : Math.Max(80, Math.Min(1600, OverlayHeight));
            bool onlyProcesses = OverlayShowTopProcesses && OverlayItems != null && OverlayItems.Length == 0;
            OverlayItems = (OverlayItems ?? new string[0]).Where(x => OverlayMetrics.Keys.Contains(x)).Distinct().ToArray();
            if (OverlayItems.Length == 0 && !onlyProcesses) OverlayItems = new[] { "cpu", "memory" };
            if (string.IsNullOrEmpty(OverlayDrive) || OverlayDrive.Length != 3 || !char.IsLetter(OverlayDrive[0]) || OverlayDrive[1] != ':' || OverlayDrive[2] != '\\') OverlayDrive = Path.GetPathRoot(Environment.SystemDirectory);
            OverlayDrive = OverlayDrive.ToUpperInvariant();
            OverlayGpu = (OverlayGpu ?? "").Trim();
            OverlayProcessCount = Math.Max(1, Math.Min(5, OverlayProcessCount));
            if (OverlayProcessSort != "cpu" && OverlayProcessSort != "memory") OverlayProcessSort = "cpu";
        }
        public void ApplyOverlay(Settings source)
        {
            OverlayEnabled = source.OverlayEnabled; OverlayTopMost = source.OverlayTopMost; OverlayLocked = source.OverlayLocked;
            OverlayOpacity = source.OverlayOpacity; OverlayFontSize = source.OverlayFontSize;
            OverlayX = source.OverlayX; OverlayY = source.OverlayY; OverlayDrive = source.OverlayDrive;
            OverlayGpu = source.OverlayGpu;
            OverlayGroupApplications = source.OverlayGroupApplications;
            OverlayWidth = source.OverlayWidth; OverlayHeight = source.OverlayHeight;
            OverlayItems = source.OverlayItems == null ? null : source.OverlayItems.ToArray();
            OverlayShowTopProcesses = source.OverlayShowTopProcesses; OverlayProcessCount = source.OverlayProcessCount; OverlayProcessSort = source.OverlayProcessSort;
            Validate();
        }
        public static Settings Load()
        {
            try
            {
                string path = Path.Combine(AppPaths.Data, "settings.json");
                var value = File.Exists(path) ? new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path)) : new Settings();
                value = value ?? new Settings(); value.Validate(); return value;
            }
            catch (Exception ex) { AppPaths.Log(ex); return new Settings(); }
        }
        public void Save()
        {
            Validate(); AppPaths.Ensure();
            string file = Path.Combine(AppPaths.Data, "settings.json");
            string temp = file + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
        }
    }

    public static class ProcessActions
    {
        static readonly string[] Protected = { "system", "idle", "registry", "secure system", "csrss", "smss", "lsass", "services", "wininit", "winlogon", "svchost", "dwm", "fontdrvhost", "memory compression", "msmpeng" };
        public static string Refusal(ProcessSample sample)
        {
            if (sample == null) return "请先选择一个进程。";
            if (sample.Id <= 4 || sample.Id == Process.GetCurrentProcess().Id || Protected.Contains(Path.GetFileNameWithoutExtension(sample.Name).ToLowerInvariant())) return "该进程受保护，不能在青衡中结束。";
            if (!sample.Started.HasValue) return "无法核实进程身份，请使用 Windows 任务管理器。";
            return null;
        }
        public static void End(ProcessSample sample)
        {
            string refusal = Refusal(sample);
            if (refusal != null) throw new InvalidOperationException(refusal);
            using (var process = Process.GetProcessById(sample.Id))
            {
                if (process.StartTime.ToUniversalTime() != sample.Started.Value.ToUniversalTime()) throw new InvalidOperationException("进程已变化，请刷新列表后重试。");
                if (process.SessionId != Process.GetCurrentProcess().SessionId) throw new InvalidOperationException("只能管理当前桌面会话中的进程。");
                process.Kill();
            }
        }
    }

    public static class AutoStart
    {
        const string KeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        const string Name = "QingMonitor";
        static bool Same(string left, string right) { return String.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        static string ProjectFor(string executable)
        {
            if (!Path.IsPathRooted(executable) || !Same(Path.GetFileName(executable), "QingMonitor.exe")) return null;
            var folder = Directory.GetParent(Path.GetFullPath(executable));
            if (folder == null || folder.Parent == null) return null;
            var root = folder.Parent;
            if (!Same(folder.Name, "dist"))
            {
                if (!Same(root.Name, "最新完整包") && !Same(root.Name, "dist")) return null;
                if (!System.Text.RegularExpressions.Regex.IsMatch(folder.Name, @"^QingMonitor-\d+\.\d+\.\d+(?:\.\d+)?-win-x64(?:-[a-f0-9]{8}(?:-\d+)?)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return null;
                root = root.Parent;
            }
            return root != null && File.Exists(Path.Combine(root.FullName, "start-latest.ps1")) ? root.FullName : null;
        }
        internal static string CommandFor(string executable)
        {
            string root = ProjectFor(executable);
            if (root == null) return "\"" + executable + "\" --tray";
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            return "\"" + shell + "\" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(root, "start-latest.ps1") + "\" -Tray";
        }
        internal static bool IsOurRegistration(string command, string executable)
        {
            if (Same(command, CommandFor(executable))) return true;
            const string suffix = "\" --tray";
            if (String.IsNullOrEmpty(command) || !command.StartsWith("\"") || !command.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || command.Length <= suffix.Length + 1) return false;
            string old = command.Substring(1, command.Length - suffix.Length - 1);
            if (old.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            string root = ProjectFor(executable);
            return root != null && Same(root, ProjectFor(old));
        }
        internal static void MigrateExisting()
        {
            string executable = Application.ExecutablePath;
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, true))
            {
                if (key == null) return;
                string existing = key.GetValue(Name) as string;
                string target = CommandFor(executable);
                if (!Same(existing, target) && IsOurRegistration(existing, executable)) key.SetValue(Name, target);
            }
        }
        public static bool Enabled
        {
            get { using (var key = Registry.CurrentUser.OpenSubKey(KeyPath)) { return key != null && IsOurRegistration(key.GetValue(Name) as string, Application.ExecutablePath); } }
        }
        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                if (enabled) key.SetValue(Name, CommandFor(Application.ExecutablePath));
                else if (IsOurRegistration(key.GetValue(Name) as string, Application.ExecutablePath)) key.DeleteValue(Name, false);
            }
        }
    }
}
