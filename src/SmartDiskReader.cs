using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    public sealed class SmartDiskMetric
    {
        public string Name, Value;
        public SmartDiskMetric(string name, string value) { Name = name; Value = value; }
    }

    public sealed class SmartDiskAttribute
    {
        public int Id;
        public string Name, Current, Worst, Threshold, Raw, Status;
    }

    public sealed class SmartDiskDevice
    {
        public string Name, Type, Model, Serial, Protocol, Status, RawJson, SelfTestStatus;
        public double? CapacityBytes, TemperatureC;
        internal double? EnduranceUsed;
        internal decimal? WrittenBytes, UnsafeShutdowns, MediaErrors, Reallocated, Pending, OfflineUncorrectable;
        public bool? Passed;
        public bool Warning, ReadSucceeded, SelfTestSupported, SelfTestRunning, SelfTestStateKnown, CanAbortSelfTest;
        public int? SelfTestRemainingPercent, ShortTestMinutes, ExtendedTestMinutes;
        internal int? RunningTestType;
        internal string CompletedTestHistory;
        internal object TestToken;
        public List<SmartDiskMetric> Metrics = new List<SmartDiskMetric>();
        public List<SmartDiskAttribute> Attributes = new List<SmartDiskAttribute>();
        public List<string> Messages = new List<string>();
        public bool CanStartSelfTest
        {
            get { return ReadSucceeded && SelfTestSupported && SelfTestStateKnown && !SelfTestRunning && !String.IsNullOrWhiteSpace(Serial) && !String.IsNullOrWhiteSpace(Model); }
        }
    }

    public sealed class SmartDiskReport
    {
        public DateTime CapturedAt = DateTime.Now;
        public string Status;
        public List<SmartDiskDevice> Devices = new List<SmartDiskDevice>();
    }

    public sealed class SmartDiskOperation
    {
        public bool Success;
        public string Message;
        public SmartDiskDevice Device;
    }

    /// <summary>
    /// On-demand smartctl integration. Never installs, elevates, starts a service,
    /// enables SMART, or starts a self-test while reading. Each command is bounded.
    /// </summary>
    public sealed class SmartDiskReader : IDisposable
    {
        const int CommandTimeoutMs = 20000, MaximumOutputChars = 2 * 1024 * 1024;
        internal const string ExpectedExecutableSha256 = "b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d";
        readonly object operationGate = new object(), processGate = new object();
        readonly HashSet<string> knownDevices = new HashSet<string>(StringComparer.Ordinal);
        sealed class StartedTest
        {
            public string Identity, CompletedHistory;
            public int Type;
            public int? EstimatedMinutes, LastRemaining;
            public long StartTick;
        }
        readonly Dictionary<string, StartedTest> ownedTests = new Dictionary<string, StartedTest>(StringComparer.Ordinal);
        readonly string executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "smartmontools", "smartctl.exe");
        readonly Func<string, string, string, CommandResult> commandOverride;
        readonly Func<long> clock = Stopwatch.GetTimestamp;
        Process activeProcess;
        volatile bool disposed;
        bool verifiedExecutable;

        public SmartDiskReader() { }
        // Test-only seam: synthetic command results exercise identity and
        // ownership guards without ever running a disk command.
        internal SmartDiskReader(Func<string, string, string, CommandResult> runner, Func<long> ticks = null)
        { commandOverride = runner; clock = ticks ?? Stopwatch.GetTimestamp; }

        public SmartDiskReport ReadAll()
        {
            lock (operationGate)
            {
                SmartDiskReport report;
                CommandResult scan = Run("scan", null, null);
                knownDevices.Clear();
                if (scan.Error != null) { ownedTests.Clear(); return new SmartDiskReport { Status = scan.Error }; }
                report = ParseScan(scan.Output, scan.ExitCode);
                foreach (SmartDiskDevice device in report.Devices) knownDevices.Add(Key(device));
                foreach (string missing in ownedTests.Keys.Where(key => !knownDevices.Contains(key)).ToArray()) ownedTests.Remove(missing);
                for (int i = 0; i < report.Devices.Count && !disposed; i++) report.Devices[i] = ReadCore(report.Devices[i]);
                report.CapturedAt = DateTime.Now;
                if (disposed) report.Status = "检查已关闭";
                else if (report.Devices.Count > 0)
                {
                    int readable = report.Devices.Count(x => x.ReadSucceeded);
                    report.Status = "发现 " + report.Devices.Count + " 块物理硬盘，读取 " + readable + " 块；" + (readable == report.Devices.Count ? "查看每块磁盘的健康与自检详情。" : "其余磁盘请查看具体原因，访问被拒绝时可手动以管理员身份运行青衡后重试。");
                }
                return report;
            }
        }

        public SmartDiskDevice ReadDevice(SmartDiskDevice device)
        {
            lock (operationGate)
            {
                if (!Known(device)) return Failed(device, "设备不在本次扫描列表中，请重新扫描硬盘。");
                return ReadCore(device);
            }
        }

        SmartDiskDevice ReadCore(SmartDiskDevice device)
        {
            CommandResult result = Run("read", device.Name, device.Type);
            SmartDiskDevice value = result.Error == null ? ParseDevice(result.Output, device.Name, device.Type, result.ExitCode) : Failed(device, result.Error);
            StartedTest started;
            string key = Key(value);
            if (ownedTests.TryGetValue(key, out started))
            {
                double elapsedMinutes = (clock() - started.StartTick) / (60.0 * Stopwatch.Frequency);
                bool withinEstimate = !started.EstimatedMinutes.HasValue || elapsedMinutes < started.EstimatedMinutes.Value;
                bool continuous = value.SelfTestRemainingPercent.HasValue &&
                    (!started.LastRemaining.HasValue || value.SelfTestRemainingPercent <= started.LastRemaining);
                if (value.ReadSucceeded && SameIdentity(value, started.Identity) && value.SelfTestStateKnown &&
                    value.SelfTestRunning && value.RunningTestType == started.Type &&
                    value.CompletedTestHistory == started.CompletedHistory && continuous && withinEstimate)
                {
                    value.TestToken = started;
                    value.CanAbortSelfTest = true;
                    started.LastRemaining = value.SelfTestRemainingPercent;
                }
                else ownedTests.Remove(key);
            }
            return value;
        }

        public SmartDiskOperation StartSelfTest(SmartDiskDevice device, bool extended)
        {
            lock (operationGate)
            {
                if (!Known(device)) return Refusal(device, "设备不在当前扫描列表中，请重新扫描。");
                if (!IdentityAvailable(device)) return Refusal(device, "未读取到可靠的设备型号和序列号，无法安全启动自检。");
                SmartDiskDevice fresh = ReadCore(device);
                if (!fresh.ReadSucceeded || !SameIdentity(fresh, Identity(device))) return Refusal(fresh, "设备身份发生变化或无法读取，请重新扫描后再操作。");
                if (fresh.SelfTestRunning) return Refusal(fresh, "设备已有自检正在运行，不会覆盖现有测试。");
                if (!fresh.CanStartSelfTest) return Refusal(fresh, "设备未明确公开自检支持，或当前无法取得完整身份信息。");
                long startTick = clock();
                CommandResult result = Run(extended ? "long" : "short", fresh.Name, fresh.Type);
                if (result.Error != null) return Refusal(fresh, result.Error);
                Dictionary<string, object> json = Json(result.Output);
                if (json == null || (result.ExitCode & 7) != 0 || HasErrorMessages(json))
                    return Refusal(fresh, "未能启动自检：" + CommandMessages(json, result.ExitCode));
                if (fresh.CompletedTestHistory != null)
                {
                    var started = new StartedTest { Identity = Identity(fresh), CompletedHistory = fresh.CompletedTestHistory,
                        Type = extended ? 2 : 1, EstimatedMinutes = extended ? fresh.ExtendedTestMinutes : fresh.ShortTestMinutes, StartTick = startTick };
                    ownedTests[Key(fresh)] = started;
                    fresh.TestToken = started;
                }
                fresh.SelfTestRunning = true; fresh.CanAbortSelfTest = false;
                fresh.SelfTestStatus = (extended ? "长自检" : "短自检") + "命令已被设备接受，请刷新查看进度和最终日志。";
                return new SmartDiskOperation { Success = true, Device = fresh, Message = fresh.SelfTestStatus };
            }
        }

        public SmartDiskOperation AbortSelfTest(SmartDiskDevice device)
        {
            lock (operationGate)
            {
                StartedTest started;
                if (!Known(device) || !ownedTests.TryGetValue(Key(device), out started) ||
                    !Object.ReferenceEquals(device.TestToken, started) || !SameIdentity(device, started.Identity))
                    return Refusal(device, "无法确认这次自检的启动记录，请刷新硬盘状态。");
                SmartDiskDevice fresh = ReadCore(device);
                if (!fresh.CanAbortSelfTest) return Refusal(fresh, "当前设备、运行类型、进度或完成日志无法与本次启动记录相符，请查看最新结果。");
                // A lost acknowledgement is ambiguous. Never retry an abort using the previous ownership evidence.
                ownedTests.Remove(Key(fresh)); fresh.CanAbortSelfTest = false; fresh.TestToken = null;
                CommandResult result = Run("abort", fresh.Name, fresh.Type);
                if (result.Error != null) return Refusal(fresh, result.Error);
                Dictionary<string, object> json = Json(result.Output);
                if (json == null || (result.ExitCode & 7) != 0 || HasErrorMessages(json)) return Refusal(fresh, "未能中止自检：" + CommandMessages(json, result.ExitCode));
                return new SmartDiskOperation { Success = true, Device = fresh, Message = "中止命令已被设备接受，请刷新确认当前状态。" };
            }
        }

        bool Known(SmartDiskDevice device) { return !disposed && device != null && ValidDevice(device.Name, device.Type) && knownDevices.Contains(Key(device)); }
        static string Key(SmartDiskDevice d) { return (d.Name ?? "") + "\n" + (d.Type ?? ""); }
        static bool IdentityAvailable(SmartDiskDevice d) { return d != null && !String.IsNullOrWhiteSpace(d.Serial) && !String.IsNullOrWhiteSpace(d.Model); }
        static string Identity(SmartDiskDevice d) { return (d.Model ?? "").Trim() + "\n" + (d.Serial ?? "").Trim(); }
        static bool SameIdentity(SmartDiskDevice d, string identity) { return IdentityAvailable(d) && String.Equals(Identity(d), identity, StringComparison.Ordinal); }
        static SmartDiskOperation Refusal(SmartDiskDevice device, string message) { return new SmartDiskOperation { Device = device, Message = message }; }
        static SmartDiskDevice Failed(SmartDiskDevice device, string message)
        {
            var value = new SmartDiskDevice { Name = device == null ? "" : device.Name, Type = device == null ? "" : device.Type, Model = device == null ? "" : device.Model, Protocol = device == null ? "" : device.Protocol, Status = message, SelfTestStatus = "未取得自检状态" };
            value.Messages.Add(message); return value;
        }

        internal static bool ValidDevice(string name, string type)
        {
            return name != null && type != null && name.Length <= 128 && type.Length <= 96 && !name.Contains("..") &&
                Regex.IsMatch(name, @"\A/dev/[a-zA-Z0-9_,.+:/-]+\z", RegexOptions.CultureInvariant) &&
                Regex.IsMatch(type, @"\A[a-zA-Z][a-zA-Z0-9_,+.-]*\z", RegexOptions.CultureInvariant);
        }

        internal static string BuildArguments(string operation, string name, string type)
        {
            if (operation == "scan") return "--scan --json=v";
            if (!ValidDevice(name, type)) throw new ArgumentException("非法的物理设备标识。");
            string command;
            if (operation == "read") command = "-x -n standby,3";
            else if (operation == "short") command = "-t short";
            else if (operation == "long") command = "-t long";
            else if (operation == "abort") command = "-X";
            else throw new ArgumentException("未允许的硬盘操作。");
            return command + " --json=v -d " + type + " " + name;
        }

        internal sealed class CommandResult { public string Output = "", Error; public int ExitCode; }
        CommandResult Run(string operation, string name, string type)
        {
            if (disposed) return new CommandResult { Error = "检查已关闭。" };
            string arguments = BuildArguments(operation, name, type);
            if (commandOverride != null) return commandOverride(operation, name, type);
            if (!File.Exists(executable)) return new CommandResult { Error = "未找到内置 smartctl，请使用最新完整包并保留 tools/smartmontools 文件夹。" };
            if (!verifiedExecutable)
            {
                try
                {
                    using (FileStream file = File.OpenRead(executable))
                    using (SHA256 hash = SHA256.Create())
                        if (!String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-", ""), ExpectedExecutableSha256, StringComparison.OrdinalIgnoreCase))
                            return new CommandResult { Error = "内置 smartctl 文件校验失败，请重新解压完整包；未运行此工具。" };
                    verifiedExecutable = true;
                }
                catch (Exception ex) { return new CommandResult { Error = "无法校验内置 smartctl：" + ex.Message }; }
            }
            Process process = new Process();
            try
            {
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = executable, Arguments = arguments, WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                };
                lock (processGate)
                {
                    if (disposed) return new CommandResult { Error = "检查已关闭。" };
                    process.Start(); activeProcess = process;
                }
                int oversized = 0;
                Task<string> output = Task.Run(delegate { return Drain(process.StandardOutput, delegate { Interlocked.Exchange(ref oversized, 1); }); });
                Task<string> error = Task.Run(delegate { return Drain(process.StandardError, delegate { Interlocked.Exchange(ref oversized, 1); }); });
                Stopwatch elapsed = Stopwatch.StartNew();
                string failure = null;
                while (!process.WaitForExit(50))
                {
                    if (disposed) { failure = "检查已关闭。"; break; }
                    if (Interlocked.CompareExchange(ref oversized, 0, 0) != 0) { failure = "smartctl 输出超出限制，已停止此次读取。"; break; }
                    if (elapsed.ElapsedMilliseconds >= CommandTimeoutMs) { failure = "设备响应超过 20 秒，已停止此次读取；可重试或检查连接。"; break; }
                }
                if (failure != null) TryKill(process);
                if (!Task.WaitAll(new Task[] { output, error }, 1500)) { TryKill(process); return new CommandResult { Error = failure ?? "工具输出未能及时结束。" }; }
                if (Interlocked.CompareExchange(ref oversized, 0, 0) != 0) failure = "smartctl 输出超出限制，已停止此次读取。";
                if (failure != null) return new CommandResult { Error = failure };
                if (disposed) return new CommandResult { Error = "检查已关闭。" };
                string stderr = error.Result.Trim();
                if (String.IsNullOrWhiteSpace(output.Result)) return new CommandResult { Error = "smartctl 未返回 JSON 数据" + (stderr.Length == 0 ? "。" : "：" + stderr) };
                return new CommandResult { Output = output.Result, ExitCode = process.ExitCode };
            }
            catch (Exception ex) { return new CommandResult { Error = "硬盘检查无法完成：" + ex.GetBaseException().Message }; }
            finally
            {
                lock (processGate) { if (activeProcess == process) activeProcess = null; }
                TryKill(process); process.Dispose();
            }
        }

        static string Drain(StreamReader stream, Action oversized)
        {
            StringBuilder text = new StringBuilder(); char[] buffer = new char[4096]; int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                int remaining = MaximumOutputChars - text.Length;
                if (count > remaining) { if (remaining > 0) text.Append(buffer, 0, remaining); oversized(); return text.ToString(); }
                text.Append(buffer, 0, count);
            }
            return text.ToString();
        }
        static void TryKill(Process process) { try { if (!process.HasExited) process.Kill(); } catch { } }
        public void Dispose()
        {
            lock (processGate) { disposed = true; if (activeProcess != null) TryKill(activeProcess); }
        }

        internal static SmartDiskReport ParseScan(string text, int exitCode)
        {
            var report = new SmartDiskReport(); var json = Json(text);
            if (json == null) { report.Status = "smartctl 扫描数据格式无效。"; return report; }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (object item in Items(Get(json, "devices")))
            {
                var device = new SmartDiskDevice { Name = Text(Get(item, "name")), Type = Text(Get(item, "type")), Protocol = Text(Get(item, "protocol")), Status = "等待读取", SelfTestStatus = "未读取" };
                if (ValidDevice(device.Name, device.Type) && keys.Add(Key(device))) report.Devices.Add(device);
                if (report.Devices.Count >= 128) break;
            }
            report.Status = report.Devices.Count > 0 ? "发现 " + report.Devices.Count + " 块物理硬盘。" : "未发现可检测的物理硬盘。请检查连接、控制器兼容性或手动以管理员身份运行青衡后重试。";
            if ((exitCode & 7) != 0) report.Status += " " + CommandMessages(json, exitCode);
            return report;
        }

        internal static SmartDiskDevice ParseDevice(string text, string name, string type, int exitCode)
        {
            var d = new SmartDiskDevice { Name = name, Type = type, RawJson = text, Status = "未取得健康结论", SelfTestStatus = "设备未提供自检信息" };
            Dictionary<string, object> json = Json(text);
            if (json == null) { d.Messages.Add("smartctl 返回的 JSON 无效或不完整。"); return d; }
            d.Model = First(Text(Get(json, "model_name")), Text(Get(json, "scsi_model_name")), Text(Get(json, "product")));
            d.Serial = Text(Get(json, "serial_number")); d.Protocol = Text(Get(json, "device", "protocol"));
            d.CapacityBytes = Number(Get(json, "user_capacity", "bytes"));
            d.TemperatureC = Number(Get(json, "temperature", "current"));
            if (d.TemperatureC.HasValue && (d.TemperatureC < -60 || d.TemperatureC > 200)) d.TemperatureC = null;
            d.Passed = Boolean(Get(json, "smart_status", "passed"));
            if ((exitCode & 8) != 0) d.Passed = false;
            d.ReadSucceeded = d.Passed.HasValue || d.TemperatureC.HasValue || Get(json, "ata_smart_attributes") != null || Get(json, "nvme_smart_health_information_log") != null;
            foreach (object message in Items(Get(json, "smartctl", "messages")))
            {
                string value = Text(Get(message, "string")); if (!String.IsNullOrWhiteSpace(value)) d.Messages.Add(value);
            }
            string power = First(Text(Get(json, "power_mode", "name")), Text(Get(json, "power_mode", "string")));
            if (!d.ReadSucceeded && (power.IndexOf("standby", StringComparison.OrdinalIgnoreCase) >= 0 || power.IndexOf("sleep", StringComparison.OrdinalIgnoreCase) >= 0))
            { d.Status = "休眠中，已跳过读取"; d.Messages.Add("未主动唤醒此磁盘，请在磁盘恢复活动后再刷新。"); return d; }
            Add(d, "型号", d.Model); Add(d, "序列号", d.Serial); Add(d, "固件", Text(Get(json, "firmware_version"))); Add(d, "协议", d.Protocol);
            if (d.CapacityBytes.HasValue) Add(d, "容量", Theme.Bytes(d.CapacityBytes.Value));
            Add(d, "SMART 健康结论", d.Passed.HasValue ? (d.Passed.Value ? "设备未报告健康阈值故障" : "设备报告故障风险") : "未提供");
            Add(d, "温度", d.TemperatureC.HasValue ? d.TemperatureC.Value.ToString("0.#", CultureInfo.InvariantCulture) + " °C" : "未提供");
            AddNumber(d, "累计通电", json, "power_on_time", "hours", " 小时");
            AddCount(d, "通电次数", json, "power_cycle_count");
            double? endurance = Number(Get(json, "endurance_used", "current_percent")) ?? Number(Get(json, "nvme_smart_health_information_log", "percentage_used"));
            if (endurance >= 0) d.EnduranceUsed = endurance;
            if (endurance.HasValue)
            {
                Add(d, "额定耐久度已用", endurance.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%（厂商估算，可超过 100%）");
                if (endurance >= 100) { d.Warning = true; d.Messages.Add("设备报告额定耐久度已用达到或超过 100%；该值不是剩余寿命倒计时。"); }
            }
            double? spare = Number(Get(json, "spare_available", "current_percent")) ?? Number(Get(json, "nvme_smart_health_information_log", "available_spare"));
            double? threshold = Number(Get(json, "spare_available", "threshold_percent")) ?? Number(Get(json, "nvme_smart_health_information_log", "available_spare_threshold"));
            if (spare.HasValue) Add(d, "可用备用空间", spare.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%" + (threshold.HasValue ? " / 阈值 " + threshold.Value.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "（阈值未提供）"));
            if (spare.HasValue && threshold.HasValue && spare < threshold) { d.Warning = true; d.Messages.Add("可用备用空间低于设备阈值。"); }
            ParseNvme(json, d); ParseAta(json, d); ParseSelfTests(json, d);
            if (Get(json, "scsi_grown_defect_list") != null) { AddCount(d, "SCSI 增长缺陷数", json, "scsi_grown_defect_list"); if (Number(Get(json, "scsi_grown_defect_list")) > 0) d.Warning = true; }
            if ((exitCode & 8) != 0 || d.Passed == false) { d.Passed = false; d.Warning = true; d.Status = "设备报告故障风险"; }
            else if (d.Warning || (exitCode & 0xf0) != 0) { d.Warning = true; d.Status = "存在需核查的健康或历史记录"; }
            else if (d.Passed == true) d.Status = "未报告健康阈值故障";
            else if (!d.ReadSucceeded) d.Status = "无法读取 SMART / NVMe 健康";
            if ((exitCode & 1) != 0) d.Messages.Add("smartctl 参数或内部处理失败（退出位 0）。");
            if ((exitCode & 2) != 0) d.Messages.Add("无法打开设备或获取身份；可能需要管理员权限，也可能是控制器不支持此通道。");
            if ((exitCode & 4) != 0) d.Messages.Add("部分可选命令未完成；已保留能够读取的健康数据，不能将缺失项目视为正常。");
            if ((exitCode & 16) != 0) d.Messages.Add("存在当前已达到厂商阈值的 SMART 属性。");
            if ((exitCode & 32) != 0) d.Messages.Add("存在历史上达到过厂商阈值的 SMART 属性。");
            if ((exitCode & 64) != 0) d.Messages.Add("设备错误日志存在记录；日志可能包含非介质故障，请结合具体记录判断。");
            if ((exitCode & 128) != 0) d.Messages.Add("设备自检日志存在错误记录，请查看自检详情。");
            if (d.ReadSucceeded && (exitCode & 7) != 0) d.Status += "（部分项目不可用）";
            if (!d.ReadSucceeded && d.Messages.Count == 0) d.Messages.Add("此控制器或磁盘未公开可读取的健康信息。");
            d.Messages.Add("SMART 未报告故障不代表不会损坏；本检查不包含文件系统校验或逐扇区读写测试。");
            return d;
        }

        static void ParseNvme(Dictionary<string, object> json, SmartDiskDevice d)
        {
            object log = Get(json, "nvme_smart_health_information_log"); if (log == null) return;
            double? warning = Number(Get(log, "critical_warning"));
            if (warning.HasValue)
            {
                Add(d, "NVMe 严重警告位", "0x" + ((int)warning.Value).ToString("X2", CultureInfo.InvariantCulture));
                if (warning > 0) { d.Warning = true; d.Messages.Add("NVMe 控制器报告严重警告位，请结合备用空间、温度、可靠性和只读状态核查。"); }
            }
            AddNvmeUnits(d, "累计读取", log, "data_units_read"); AddNvmeUnits(d, "累计写入", log, "data_units_written");
            d.WrittenBytes = ExactCount(MultiplyCounter(Counter(log, "data_units_written"), 512000));
            d.UnsafeShutdowns = ExactCount(Counter(log, "unsafe_shutdowns"));
            d.MediaErrors = ExactCount(Counter(log, "media_errors"));
            AddCount(d, "介质与数据完整性错误", log, "media_errors");
            if (Positive(Counter(log, "media_errors"))) { d.Warning = true; d.Messages.Add("NVMe 介质与数据完整性错误非零。"); }
            AddCount(d, "NVMe 错误日志条目", log, "num_err_log_entries"); AddCount(d, "非正常断电次数", log, "unsafe_shutdowns");
            if (Get(json, "power_on_time", "hours") == null) AddCount(d, "累计通电（小时）", log, "power_on_hours");
            if (Get(json, "power_cycle_count") == null) AddCount(d, "通电次数", log, "power_cycles");
            AddCount(d, "高温警告累计分钟", log, "warning_temp_time"); AddCount(d, "临界高温累计分钟", log, "critical_comp_time");
            int index = 0;
            foreach (object entry in Items(Get(json, "nvme_error_information_log", "table")))
            {
                string errorCount = Counter(entry, "error_count"); if (!Positive(errorCount)) continue;
                Add(d, "NVMe 错误日志 " + (++index), "计数 " + errorCount + " / " + First(Text(Get(entry, "status_field", "string")), Text(Get(entry, "status_field", "value")), "状态未提供"));
                if (index >= 8) break;
            }
        }

        static void ParseAta(Dictionary<string, object> json, SmartDiskDevice d)
        {
            // ACS Device Statistics, General Statistics page, offset 0x18.
            // Vendor attribute 241 has no universal byte unit.
            int? sectorSize = Integer(Get(json, "logical_block_size"));
            if (d.WrittenBytes == null && sectorSize >= 512 && sectorSize <= 65536)
            {
                foreach (object page in Items(Get(json, "ata_device_statistics", "pages")))
                {
                    if (Integer(Get(page, "number")) != 1) continue;
                    foreach (object stat in Items(Get(page, "table")))
                    {
                        if (Integer(Get(stat, "offset")) != 24 || Boolean(Get(stat, "flags", "valid")) != true ||
                            Boolean(Get(stat, "flags", "normalized")) != false) continue;
                        d.WrittenBytes = ExactCount(MultiplyCounter(Counter(stat, "value"), sectorSize.Value));
                        if (d.WrittenBytes.HasValue) Add(d, "累计主机写入", Theme.Bytes((double)d.WrittenBytes.Value));
                    }
                }
            }
            foreach (object entry in Items(Get(json, "ata_smart_attributes", "table")))
            {
                double? number = Number(Get(entry, "id")); if (!number.HasValue) continue; int id = (int)number.Value;
                string raw = First(Text(Get(entry, "raw", "string")), Counter(Get(entry, "raw"), "value"));
                string when = Text(Get(entry, "when_failed")); bool thresholdFailed = !String.IsNullOrEmpty(when) && when != "-";
                bool observed = (id == 5 || id == 187 || id == 197 || id == 198 || id == 199) && Positive(Counter(Get(entry, "raw"), "value"));
                var attribute = new SmartDiskAttribute { Id = id, Name = Text(Get(entry, "name")), Current = Text(Get(entry, "value")), Worst = Text(Get(entry, "worst")), Threshold = Text(Get(entry, "thresh")), Raw = raw, Status = thresholdFailed ? "达到过厂商阈值：" + when : observed ? "非零，请结合变化趋势核查" : "未报告阈值失败" };
                d.Attributes.Add(attribute);
                decimal? exact = ExactCount(Counter(Get(entry, "raw"), "value"));
                if (id == 5) d.Reallocated = exact;
                if (id == 197) d.Pending = exact;
                if (id == 198) d.OfflineUncorrectable = exact;
                if ((id == 174 || id == 192) && Regex.IsMatch(attribute.Name, @"^(?:Unexpect(?:ed)?_Power_Loss(?:_Ct)?|Unsafe_Shutdown_Count)$", RegexOptions.IgnoreCase))
                    d.UnsafeShutdowns = exact;
                if (thresholdFailed || observed) d.Warning = true;
                if (id == 5) Add(d, "重映射扇区（05）", First(raw, "未提供"));
                if (id == 187) Add(d, "报告的不可恢复错误（BB）", First(raw, "未提供"));
                if (id == 188) Add(d, "命令超时原始值（BC）", First(raw, "未提供") + "（厂商编码，不能直接等同次数）");
                if (id == 197) Add(d, "当前待定扇区（C5）", First(raw, "未提供"));
                if (id == 198) Add(d, "离线不可恢复扇区（C6）", First(raw, "未提供"));
                if (id == 199) Add(d, "接口 CRC 错误（C7）", First(raw, "未提供") + "（也可能与线缆或接口有关）");
            }
            object log = Get(json, "ata_smart_error_log", "extended") ?? Get(json, "ata_smart_error_log", "summary");
            if (log != null)
            {
                AddCount(d, "ATA 错误日志计数", log, "count");
                if (Positive(Counter(log, "count"))) { d.Warning = true; d.Messages.Add("ATA 错误日志存在历史记录，请结合记录发生时间和错误类型核查。"); }
                int index = 0;
                foreach (object entry in Items(Get(log, "table")).Take(8))
                    Add(d, "ATA 错误日志 " + (++index), "通电小时 " + First(Counter(entry, "lifetime_hours"), "未提供") + " / " + First(Text(Get(entry, "error_description")), Text(Get(entry, "device_state", "string")), "具体命令见原始 JSON"));
            }
        }

        static void ParseSelfTests(Dictionary<string, object> json, SmartDiskDevice d)
        {
            d.SelfTestSupported = Boolean(Get(json, "ata_smart_data", "capabilities", "self_tests_supported")) == true || Boolean(Get(json, "nvme_optional_admin_commands", "self_test")) == true;
            d.ShortTestMinutes = Integer(Get(json, "ata_smart_data", "self_test", "polling_minutes", "short"));
            d.ExtendedTestMinutes = Integer(Get(json, "ata_smart_data", "self_test", "polling_minutes", "extended"));
            var summaries = new List<string>();
            object ata = Get(json, "ata_smart_data", "self_test", "status");
            if (ata != null)
            {
                int? status = Integer(Get(ata, "value")); d.SelfTestStateKnown = status.HasValue; d.SelfTestRunning = status.HasValue && (status.Value & 0xf0) == 0xf0;
                d.SelfTestRemainingPercent = PercentInteger(Get(ata, "remaining_percent"));
                summaries.Add("ATA 当前状态：" + First(Text(Get(ata, "string")), "未提供"));
            }
            object nvme = Get(json, "nvme_self_test_log");
            if (nvme != null)
            {
                int? operation = Integer(Get(nvme, "current_self_test_operation", "value"));
                if (operation.HasValue) { d.SelfTestStateKnown = true; d.SelfTestRunning = operation.Value != 0; d.RunningTestType = operation; }
                int? completion = PercentInteger(Get(nvme, "current_self_test_completion_percent"));
                if (completion.HasValue && d.SelfTestRunning) d.SelfTestRemainingPercent = 100 - completion.Value;
                summaries.Add("NVMe 当前状态：" + First(Text(Get(nvme, "current_self_test_operation", "string")), "未提供"));
                int entryNumber = 0;
                foreach (object entry in Items(Get(nvme, "table")).Take(8))
                {
                    entryNumber++;
                    if (entry != null) summaries.Add("NVMe 日志 #" + entryNumber + "：" + First(Text(Get(entry, "self_test_code", "string")), "自检") + " / " + First(Text(Get(entry, "self_test_result", "string")), "结果未提供") + " / 通电小时 " + First(Counter(entry, "power_on_hours"), "未提供"));
                }
            }
            object extendedLog = Get(json, "ata_smart_self_test_log", "extended");
            object standardLog = Get(json, "ata_smart_self_test_log", "standard");
            object ataLog = extendedLog ?? standardLog;
            object displayedAtaTable = Get(extendedLog, "table") ?? Get(standardLog, "table");
            int ataNumber = 0;
            foreach (object entry in Items(displayedAtaTable).Take(8))
                summaries.Add("ATA 日志 #" + (++ataNumber) + "：" + First(Text(Get(entry, "type", "string")), "自检") + " / " + First(Text(Get(entry, "status", "string")), "结果未提供") + " / 通电小时 " + First(Counter(entry, "lifetime_hours"), "未提供"));
            if (d.SelfTestStateKnown && (nvme != null || ataLog != null))
                d.CompletedTestHistory = CompletedHistory(nvme ?? ataLog, nvme != null, extendedLog != null, d);
            // smartctl 7.5 emits up to twenty numbered objects for SCSI, newest first.
            for (int index = 0; index < 20; index++)
            {
                object entry = Get(json, "scsi_self_test_" + index.ToString(CultureInfo.InvariantCulture));
                if (entry == null) continue;
                if (Get(entry, "result", "string") != null) d.ReadSucceeded = true;
                summaries.Add("SCSI 日志 #" + (index + 1) + "：" + First(Text(Get(entry, "code", "string")), "自检")
                    + " / " + First(Text(Get(entry, "result", "string")), "结果未提供")
                    + " / 通电小时 " + First(Counter(Get(entry, "power_on_time"), "hours"), "未提供"));
            }
            if (d.SelfTestRemainingPercent.HasValue && d.SelfTestRunning) summaries.Insert(0, "自检进行中，剩余约 " + d.SelfTestRemainingPercent.Value + "%");
            if (summaries.Count > 0) d.SelfTestStatus = String.Join("\r\n", summaries);
            Add(d, "自检支持", d.SelfTestSupported ? "设备已明确支持" : "未明确提供支持，本工具不发送自检命令");
        }

        static string CompletedHistory(object log, bool nvme, bool extendedAta, SmartDiskDevice device)
        {
            object rawTable = Get(log, "table");
            var table = rawTable as object[];
            if (rawTable != null && table == null) return null;
            int count = table == null ? 0 : table.Length;
            // ATA reports count even for an empty log. NVMe omits an empty table.
            if (!nvme && Integer(Get(log, "count")) != count) return null;
            // Full or truncated circular logs may rotate without a detectable change.
            // smartctl -x prints at most 25 extended ATA entries, with 19 per sector.
            int capacity = nvme ? 20 : 21;
            if (extendedAta) capacity = Integer(Get(log, "sectors")) > 1 ? 25 : 19;
            if (count >= capacity) return null;
            var signature = new StringBuilder(nvme ? "NVMe" : extendedAta ? "ATA-extended" : "ATA-standard");
            for (int index = 0; index < count; index++)
            {
                object entry = table[index];
                int? type = Integer(Get(entry, nvme ? "self_test_code" : "type", "value"));
                int? status = Integer(Get(entry, nvme ? "self_test_result" : "status", "value"));
                string hours = Counter(entry, nvme ? "power_on_hours" : "lifetime_hours");
                if (!type.HasValue || !status.HasValue || hours == "") return null;
                if (!nvme && (status.Value & 0xf0) == 0xf0)
                {
                    if (index != 0 || !device.SelfTestRunning) return null;
                    device.RunningTestType = type;
                    continue;
                }
                signature.Append('|').Append(type.Value).Append('/').Append(status.Value).Append('/').Append(hours);
            }
            return signature.ToString();
        }

        static void Add(SmartDiskDevice d, string name, string value) { if (!String.IsNullOrWhiteSpace(value)) d.Metrics.Add(new SmartDiskMetric(name, value)); }
        static void AddNumber(SmartDiskDevice d, string name, object source, string key, string child, string suffix) { string value = Counter(Get(source, key), child); if (value != "") Add(d, name, value + suffix); }
        static void AddCount(SmartDiskDevice d, string name, object source, string key) { string value = Counter(source, key); if (value != "") Add(d, name, value); }
        static void AddNvmeUnits(SmartDiskDevice d, string name, object log, string key)
        {
            string units = Counter(log, key); if (units == "") return;
            string bytes = MultiplyCounter(units, 512000); double number;
            string display = Double.TryParse(bytes, NumberStyles.None, CultureInfo.InvariantCulture, out number) ? Theme.Bytes(number) + "；" : "";
            Add(d, name, display + bytes + " 字节（" + units + " 数据单位 × 512,000 字节）");
        }
        internal static string MultiplyCounter(string value, int factor)
        {
            if (!Regex.IsMatch(value ?? "", @"\A[0-9]{1,128}\z") || factor < 0 || factor > 1000000) return "";
            var result = new StringBuilder(); long carry = 0;
            for (int index = value.Length - 1; index >= 0; index--) { carry += (value[index] - '0') * (long)factor; result.Insert(0, (char)('0' + carry % 10)); carry /= 10; }
            while (carry > 0) { result.Insert(0, (char)('0' + carry % 10)); carry /= 10; }
            return result.ToString().TrimStart('0').Length == 0 ? "0" : result.ToString().TrimStart('0');
        }
        static string Counter(object source, string key)
        {
            string exact = Text(Get(source, key + "_s")); if (Regex.IsMatch(exact, @"\A[0-9]{1,128}\z")) return exact;
            string value = Text(Get(source, key)); return Regex.IsMatch(value, @"\A[0-9]{1,128}\z") ? value : "";
        }
        static decimal? ExactCount(string value)
        {
            decimal count;
            return Decimal.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count) ? count : (decimal?)null;
        }
        static bool Positive(string value) { return value != null && value.Any(c => c >= '1' && c <= '9'); }
        static string First(params string[] values) { return values.FirstOrDefault(x => !String.IsNullOrWhiteSpace(x)) ?? ""; }
        static int? PercentInteger(object value) { int? result = Integer(value); return result.HasValue && result >= 0 && result <= 100 ? result : null; }
        static int? Integer(object value) { double? result = Number(value); return result.HasValue && result >= Int32.MinValue && result <= Int32.MaxValue ? (int?)result.Value : null; }
        static double? Number(object value) { double number; return value != null && Double.TryParse(Text(value), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && !Double.IsNaN(number) && !Double.IsInfinity(number) ? (double?)number : null; }
        static bool? Boolean(object value) { return value is bool ? (bool?)value : null; }
        static string Text(object value) { return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture); }
        static object Get(object node, params string[] path)
        {
            foreach (string key in path) { var map = node as IDictionary<string, object>; if (map == null || !map.TryGetValue(key, out node)) return null; }
            return node;
        }
        static IEnumerable<object> Items(object node) { var items = node as IEnumerable; if (items == null || node is string || node is IDictionary) yield break; foreach (object value in items) yield return value; }
        static Dictionary<string, object> Json(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || text.Length > MaximumOutputChars) return null;
            try { return new JavaScriptSerializer { MaxJsonLength = MaximumOutputChars, RecursionLimit = 64 }.DeserializeObject(text) as Dictionary<string, object>; } catch { return null; }
        }
        static bool HasErrorMessages(Dictionary<string, object> json) { return Items(Get(json, "smartctl", "messages")).Any(x => String.Equals(Text(Get(x, "severity")), "error", StringComparison.OrdinalIgnoreCase)); }
        static string CommandMessages(Dictionary<string, object> json, int exitCode)
        {
            string text = String.Join("；", Items(Get(json, "smartctl", "messages")).Select(x => Text(Get(x, "string"))).Where(x => x != "").Take(6));
            return text.Length > 0 ? text : "工具退出状态 " + exitCode + "，设备可能不支持该命令或需要管理员权限。";
        }
    }
}
