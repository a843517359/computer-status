// All device identities and health values below are synthetic. No test starts
// a disk query, self-test, installer or elevated process. Fixture screenshots
// are stored under synthetic-smart/ rather than real local telemetry output.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class SmartDiskChecks
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string AtaJson = @"{
  ""smartctl"":{""exit_status"":4,""messages"":[{""string"":""Fixture unsupported optional log"",""severity"":""error""}]},
  ""device"":{""name"":""/dev/sda"",""type"":""ata"",""protocol"":""ATA""},
  ""model_name"":""Fixture SATA Disk"",""serial_number"":""FIXTURE-ONLY-ATA-001"",
  ""user_capacity"":{""bytes"":2000000000000},""smart_status"":{""passed"":true},
  ""temperature"":{""current"":34},""power_on_time"":{""hours"":12345},""power_cycle_count"":48,
  ""ata_smart_data"":{""capabilities"":{""self_tests_supported"":true},
    ""self_test"":{""status"":{""value"":0,""string"":""completed without error"",""passed"":true},""polling_minutes"":{""short"":2,""extended"":240}}},
  ""ata_smart_self_test_log"":{""standard"":{""count"":0}},
  ""ata_smart_attributes"":{""table"":[
    {""id"":5,""name"":""Reallocated_Sector_Ct"",""value"":100,""worst"":100,""thresh"":10,""when_failed"":"""",""raw"":{""value"":0,""string"":""0""}},
    {""id"":197,""name"":""Current_Pending_Sector"",""value"":100,""worst"":100,""thresh"":0,""when_failed"":"""",""raw"":{""value"":0,""string"":""0""}},
    {""id"":198,""name"":""Offline_Uncorrectable"",""value"":100,""worst"":100,""thresh"":0,""when_failed"":"""",""raw"":{""value"":0,""string"":""0""}},
    {""id"":241,""name"":""Vendor_Specific_Unknown"",""value"":99,""worst"":99,""thresh"":0,""when_failed"":"""",""raw"":{""value"":12345678,""string"":""12345678""}}
  ]}}
";
        private const string NvmeJson = @"{
  ""smartctl"":{""exit_status"":0},""device"":{""name"":""/dev/sdb"",""type"":""nvme"",""protocol"":""NVMe""},
  ""model_name"":""Fixture NVMe SSD"",""serial_number"":""FIXTURE-ONLY-NVME-002"",
  ""user_capacity"":{""bytes"":1000000000000},""smart_status"":{""passed"":true},""temperature"":{""current"":42},
  ""nvme_optional_admin_commands"":{""self_test"":true},
  ""endurance_used"":{""current_percent"":12},""spare_available"":{""current_percent"":100,""threshold_percent"":10},
  ""nvme_smart_health_information_log"":{""critical_warning"":0,""temperature"":42,""available_spare"":100,""available_spare_threshold"":10,""percentage_used"":12,
    ""data_units_read"":1953125,""data_units_written"":3906250,""power_on_hours"":2345,""power_cycles"":52,""unsafe_shutdowns"":3,""media_errors"":0,""num_err_log_entries"":0},
  ""nvme_self_test_log"":{""current_self_test_operation"":{""value"":0,""string"":""No self-test in progress""},""table"":[
    {""self_test_code"":{""value"":1,""string"":""Short""},""self_test_result"":{""value"":0,""string"":""Completed without error""},""power_on_hours"":2300}
  ]}}
";

        public static void Run(string screenshotDir)
        {
            DataChecks(); PackageChecks(); DialogChecks(screenshotDir);
        }

        public static void DataChecks()
        {
            SmartDiskDevice ata = SmartDiskReader.ParseDevice(AtaJson, "/dev/sda", "ata", 4);
            Check(ata.ReadSucceeded && ata.Passed == true && ata.Model == "Fixture SATA Disk", "An optional SMART command failure (exit bit 2) must preserve readable identity and overall health.");
            Check(ata.TemperatureC == 34 && ata.CapacityBytes == 2000000000000d, "ATA temperature and capacity must retain their source units.");
            Check(ata.Attributes.Count == 4 && ata.Attributes.Any(x => x.Id == 197 && x.Raw.Contains("0")), "ATA raw attribute details were discarded.");
            Check(ata.SelfTestSupported && !ata.SelfTestRunning && ata.ShortTestMinutes == 2 && ata.ExtendedTestMinutes == 240, "ATA capability and self-test duration fields did not parse.");
            Check(!ata.Metrics.Any(x => x.Name.Contains("剩余寿命") || x.Name.Contains("健康度")), "Unknown ATA vendor attributes must not invent a remaining-life percentage.");

            SmartDiskDevice nvme = SmartDiskReader.ParseDevice(NvmeJson, "/dev/sdb", "nvme", 0);
            Check(nvme.ReadSucceeded && nvme.Passed == true && nvme.TemperatureC == 42 && nvme.SelfTestSupported, "NVMe health, temperature or self-test support was lost.");
            Check(HasMetricValue(nvme, Theme.Bytes(1000000000000d)) && HasMetricValue(nvme, Theme.Bytes(2000000000000d)), "NVMe data-unit counters must be multiplied by 512000 bytes, not 512 or 1024.");
            Check(nvme.Metrics.Any(x => x.Name.Contains("寿命") || x.Name.Contains("消耗") || x.Name.Contains("使用") || x.Name.Contains("耐久")), "NVMe reported endurance consumption should remain visible.");

            SmartDiskDevice missing = SmartDiskReader.ParseDevice("{\"device\":{\"protocol\":\"NVMe\"}}", "/dev/sdc", "nvme", 2);
            Check(missing.Passed == null && missing.TemperatureC == null && missing.CapacityBytes == null, "Missing health, temperature and capacity cannot become zero or healthy.");
            Check(!missing.SelfTestSupported && !missing.CanStartSelfTest, "A device with unknown capabilities cannot offer self-tests.");
            SmartDiskDevice malformed = SmartDiskReader.ParseDevice("{broken-json", "/dev/sdc", "nvme", 1);
            Check(!malformed.ReadSucceeded && !String.IsNullOrWhiteSpace(malformed.Status), "Malformed output must become an explained unavailable result.");

            foreach (string dangerousNvme in new[] {
                NvmeJson.Replace("\"critical_warning\":0", "\"critical_warning\":4"),
                NvmeJson.Replace("\"percentage_used\":12", "\"percentage_used\":104").Replace("\"current_percent\":12", "\"current_percent\":104"),
                NvmeJson.Replace("\"available_spare\":100", "\"available_spare\":5").Replace("\"current_percent\":100", "\"current_percent\":5"),
                NvmeJson.Replace("\"media_errors\":0", "\"media_errors\":1") })
            {
                SmartDiskDevice warning = SmartDiskReader.ParseDevice(dangerousNvme, "/dev/sdb", "nvme", 0);
                Check(warning.Warning && warning.ReadSucceeded, "Each NVMe critical warning, endurance exhaustion, low spare or media error needs attention independently of a global passed flag.");
            }
            foreach (int id in new[] { 5, 197, 198 })
            {
                string pendingAta = "{\"smart_status\":{\"passed\":true},\"ata_smart_attributes\":{\"table\":[{\"id\":" + id + ",\"name\":\"Fixture sector indicator\",\"raw\":{\"value\":1,\"string\":\"1\"}}]}}";
                Check(SmartDiskReader.ParseDevice(pendingAta, "/dev/sda", "ata", 0).Warning, "A nonzero SMART sector indicator cannot be hidden by the global passed flag: " + id);
            }
            Check(SmartDiskReader.ParseDevice(AtaJson.Replace("\"passed\":true", "\"passed\":false"), "/dev/sda", "ata", 8).Warning, "A failing overall SMART status must not appear healthy.");

            string hugeNvme = NvmeJson.Replace("\"data_units_read\":1953125", "\"data_units_read\":1,\"data_units_read_s\":\"18446744073709551615\"");
            SmartDiskDevice huge = SmartDiskReader.ParseDevice(hugeNvme, "/dev/sdb", "nvme", 0);
            Check(huge.ReadSucceeded && HasMetricValue(huge, Theme.Bytes((double)18446744073709551615m * 512000d)), "Large NVMe _s counters must override lossy numeric values and must not overflow during byte conversion.");
            Check(huge.Metrics.Any(x => x.Value.Contains("9444732965739290426880000 字节")), "The exact NVMe byte count must retain every digit beyond 64-bit multiplication.");
            Check(SmartDiskReader.MultiplyCounter("340282366920938463463374607431768211455", 512000) == "174224571863520493293247799005065324264960000", "The largest 128-bit NVMe counter must multiply without overflow or rounding.");

            string runningAta = AtaJson.Replace("\"value\":0,\"string\":\"completed without error\",\"passed\":true", "\"value\":249,\"string\":\"in progress\",\"remaining_percent\":90");
            SmartDiskDevice ataRunning = SmartDiskReader.ParseDevice(runningAta, "/dev/sda", "ata", 0);
            Check(ataRunning.SelfTestRunning && ataRunning.SelfTestRemainingPercent == 90 && !ataRunning.CanStartSelfTest, "An ongoing ATA self-test must keep its remaining percentage and block a new one.");
            string runningNvme = NvmeJson.Replace("\"value\":0,\"string\":\"No self-test in progress\"", "\"value\":1,\"string\":\"Short self-test in progress\"").Replace("\"table\":[", "\"current_self_test_completion_percent\":25,\"table\":[");
            SmartDiskDevice nvmeRunning = SmartDiskReader.ParseDevice(runningNvme, "/dev/sdb", "nvme", 0);
            Check(nvmeRunning.SelfTestRunning && nvmeRunning.SelfTestRemainingPercent == 75 && !nvmeRunning.CanStartSelfTest, "NVMe completed percentage must convert to remaining percentage without swapping the meaning.");
            Check(!nvmeRunning.CanAbortSelfTest, "Reading an existing self-test must not claim it was started by this application session.");
            string scsiJson = "{\"scsi_self_test_10\":{\"code\":{\"string\":\"Extended\"},\"result\":{\"string\":\"Completed\"},\"power_on_time\":{\"hours\":23}},"
                + "\"scsi_self_test_2\":{\"code\":{\"string\":\"Short\"},\"result\":{\"string\":\"Failed segment\"}}}";
            var scsi = SmartDiskReader.ParseDevice(scsiJson, "/dev/sda", "scsi", 0);
            Check(scsi.ReadSucceeded && !scsi.Passed.HasValue && !scsi.CanStartSelfTest &&
                scsi.SelfTestStatus.IndexOf("Failed segment", StringComparison.Ordinal) >= 0 &&
                scsi.SelfTestStatus.IndexOf("Failed segment", StringComparison.Ordinal) < scsi.SelfTestStatus.IndexOf("Completed", StringComparison.Ordinal) &&
                scsi.SelfTestStatus.Contains("23"), "Numbered SCSI result records must be shown in numeric order without implying device health or test support.");

            SmartDiskReport scan = SmartDiskReader.ParseScan("{\"devices\":[{\"name\":\"/dev/sda\",\"type\":\"ata\",\"protocol\":\"ATA\"},{\"name\":\"/dev/sdb\",\"type\":\"nvme\",\"protocol\":\"NVMe\"}]}", 0);
            Check(scan.Devices.Count == 2 && scan.Devices.All(x => SmartDiskReader.ValidDevice(x.Name, x.Type)), "Device discovery must preserve separate physical devices.");
            SmartDiskReport denied = SmartDiskReader.ParseScan("{\"smartctl\":{\"messages\":[{\"string\":\"Fixture permission denied\",\"severity\":\"error\"}]}}", 2);
            Check(denied.Devices.Count == 0 && !String.IsNullOrWhiteSpace(denied.Status), "A failed scan requires an unavailable explanation, not a healthy empty result.");
            SmartDiskReport unsafeScan = SmartDiskReader.ParseScan("{\"devices\":[{\"name\":\"/dev/sda & whoami\",\"type\":\"ata\"},{\"name\":\"/dev/sda\",\"type\":\"ata -s off\"}]}", 0);
            Check(unsafeScan.Devices.Count == 0, "Untrusted discovery output must not allow command arguments in device names or types.");
            foreach (string path in new[] { null, "", "../dev/sda", "/dev/sda & whoami", "/dev/sda\" -s off", "C:\\Windows\\cmd.exe", "/dev/sda\r\n" })
            {
                Check(!SmartDiskReader.ValidDevice(path, "ata"), "Unsafe device path accepted: " + path);
                ExpectRejected(delegate { SmartDiskReader.BuildArguments("read", path, "ata"); });
            }
            foreach (string type in new[] { null, "", "ata -s off", "nvme;erase", "-t long", "ata\r\n" })
            {
                Check(!SmartDiskReader.ValidDevice("/dev/sda", type), "Unsafe device type accepted: " + type);
                ExpectRejected(delegate { SmartDiskReader.BuildArguments("read", "/dev/sda", type); });
            }
            foreach (string operation in new[] { "erase", "repair", "format", "-s off", "read;whoami" })
                ExpectRejected(delegate { SmartDiskReader.BuildArguments(operation, "/dev/sda", "ata"); });
            foreach (string operation in new[] { "scan", "read", "short", "long", "abort" })
            {
                string arguments = SmartDiskReader.BuildArguments(operation, "/dev/sda", "ata");
                Check(!String.IsNullOrWhiteSpace(arguments) && !arguments.Contains("-C") && !arguments.Contains("force") && !arguments.Contains("-s on"), "An allowed operation must never enable SMART, force replacement or run a captive test.");
            }
            CommandFlowChecks();
        }

        // This entry point is only for compiling a targeted, pure-data check.
        // test.ps1 still explicitly selects SmokeTests as the normal entry point.
        public static int Main()
        {
            try { DataChecks(); PackageChecks(); Console.WriteLine("SMART data, command lifecycle and package checks PASS (no hardware commands)."); return 0; }
            catch (Exception error) { Console.WriteLine(error); return 1; }
        }

        public static void CommandFlowChecks()
        {
            foreach (string refusedFreshJson in new[] {
                AtaJson.Replace("FIXTURE-ONLY-ATA-001", "FIXTURE-ONLY-REPLACED-099"),
                AtaJson.Replace("\"status\":{\"value\":0,\"string\":\"completed without error\",\"passed\":true},", ""),
                RunningAta(),
                AtaJson.Replace("\"self_tests_supported\":true", "\"self_tests_supported\":false") })
            {
                ScriptedCommands script = new ScriptedCommands();
                using (SmartDiskReader reader = script.Reader())
                {
                    SmartDiskDevice original = reader.ReadAll().Devices.Single();
                    script.ReadJson = refusedFreshJson;
                    SmartDiskOperation result = reader.StartSelfTest(original, false);
                    Check(!result.Success && script.Count("short") == 0 && script.Count("long") == 0,
                        "Changed identity, unknown state, ongoing tests and unsupported capabilities must be refused after a fresh read without sending -t.");
                    Check(script.Count("read") == 2, "A start decision must refresh the device instead of trusting the report cached in the UI.");
                }
            }

            ScriptedCommands failedRead = new ScriptedCommands();
            using (SmartDiskReader reader = failedRead.Reader())
            {
                SmartDiskDevice original = reader.ReadAll().Devices.Single(); failedRead.ReadError = "Fixture access denied after scan";
                Check(!reader.StartSelfTest(original, false).Success && failedRead.Count("short") == 0, "Losing device access between scan and start must prevent a self-test command.");
            }

            foreach (bool extended in new[] { false, true })
            {
                ScriptedCommands script = new ScriptedCommands();
                using (SmartDiskReader reader = script.Reader())
                {
                    SmartDiskDevice original = reader.ReadAll().Devices.Single();
                    SmartDiskOperation started = reader.StartSelfTest(original, extended);
                    Check(started.Success && !started.Device.CanAbortSelfTest && script.Count(extended ? "long" : "short") == 1, "An accepted command must wait for observable running-test evidence before enabling abort.");
                    script.ReadJson = RunningAta(extended);
                    var observed = reader.ReadDevice(started.Device);
                    Check(observed.CanAbortSelfTest, "Matching type, history and progress should enable abort after refresh.");
                    SmartDiskOperation stopped = reader.AbortSelfTest(observed);
                    Check(stopped.Success && script.Count("abort") == 1 && !stopped.Device.CanAbortSelfTest, "An owned running test may be aborted only after revalidating the same physical device.");
                    reader.AbortSelfTest(started.Device);
                    Check(script.Count("abort") == 1, "A successful abort must release ownership so the command cannot be repeated from a stale UI object.");
                }
            }

            ScriptedCommands replacement = new ScriptedCommands();
            using (SmartDiskReader reader = replacement.Reader())
            {
                SmartDiskDevice original = reader.ReadAll().Devices.Single(); SmartDiskOperation started = reader.StartSelfTest(original, false);
                replacement.ReadJson = RunningAta().Replace("FIXTURE-ONLY-ATA-001", "FIXTURE-ONLY-REPLACED-099");
                Check(!reader.AbortSelfTest(started.Device).Success && replacement.Count("abort") == 0, "Reusing a device path for another serial must not abort its self-test.");
            }

            ScriptedCommands external = new ScriptedCommands { ReadJson = RunningAta() };
            using (SmartDiskReader reader = external.Reader())
            {
                SmartDiskDevice original = reader.ReadAll().Devices.Single();
                Check(!original.CanAbortSelfTest && !reader.AbortSelfTest(original).Success && external.Count("abort") == 0, "An externally started test must never acquire abort ownership simply by being observed.");
            }

            ScriptedCommands rejectedStart = new ScriptedCommands { StartExitCode = 4 };
            using (SmartDiskReader reader = rejectedStart.Reader())
            {
                SmartDiskDevice original = reader.ReadAll().Devices.Single();
                Check(!reader.StartSelfTest(original, false).Success, "A failed self-test command cannot be reported as accepted.");
                rejectedStart.ReadJson = RunningAta();
                Check(!reader.AbortSelfTest(original).Success && rejectedStart.Count("abort") == 0, "A failed start must not authorize aborting a later test.");
            }
            OwnershipChecks();
        }

        const string IdleLog = "\"standard\":{\"count\":0}";
        private static string RunningAta(bool extended = false)
        {
            string type = extended ? "2" : "1";
            string active = "{\"type\":{\"value\":" + type + "},\"status\":{\"value\":249},\"lifetime_hours\":12345}";
            return AtaJson.Replace("\"value\":0,\"string\":\"completed without error\",\"passed\":true", "\"value\":249,\"string\":\"in progress\",\"remaining_percent\":90")
                .Replace(IdleLog, "\"standard\":{\"count\":1,\"table\":[" + active + "]}");
        }

        private static void OwnershipChecks()
        {
            string changedHistory = RunningAta().Replace("\"count\":1,\"table\":[", "\"count\":2,\"table\":[")
                .Replace("\"lifetime_hours\":12345}]}", "\"lifetime_hours\":12345},{\"type\":{\"value\":1},\"status\":{\"value\":0},\"lifetime_hours\":12345}]}");
            foreach (string evidence in new[] { changedHistory, RunningAta(true), RunningAta().Replace("\"remaining_percent\":90", "\"remaining_percent\":100"),
                RunningAta().Replace("\"standard\":", "\"log_unavailable\":"), RunningAta().Replace("\"type\":{\"value\":1}", "\"type\":{}") })
            {
                var script = new ScriptedCommands();
                using (var reader = script.Reader())
                {
                    var started = reader.StartSelfTest(reader.ReadAll().Devices.Single(), false);
                    script.ReadJson = RunningAta();
                    var observed = reader.ReadDevice(started.Device);
                    Check(observed.CanAbortSelfTest, "Fixture must reach an observable running owned test.");
                    script.ReadJson = evidence;
                    Check(!reader.AbortSelfTest(observed).Success && script.Count("abort") == 0,
                        "Same drive with a newer result, changed type, reset progress or missing evidence must never receive an abort.");
                    script.ReadJson = RunningAta();
                    Check(!reader.ReadDevice(observed).CanAbortSelfTest, "Lost continuity must not silently return after a later similar reading.");
                }
            }
            var expired = new ScriptedCommands();
            long ticks = Stopwatch.Frequency;
            using (var reader = expired.Reader(delegate { return ticks; }))
            {
                var started = reader.StartSelfTest(reader.ReadAll().Devices.Single(), false);
                expired.ReadJson = RunningAta(); ticks += 2 * 60 * Stopwatch.Frequency;
                Check(!reader.AbortSelfTest(started.Device).Success && expired.Count("abort") == 0, "Reported expected finish time must bound abort ownership.");
            }
            var noBaseline = new ScriptedCommands { ReadJson = AtaJson.Replace(IdleLog, "\"unknown_log\":{}") };
            using (var reader = noBaseline.Reader())
            {
                var started = reader.StartSelfTest(reader.ReadAll().Devices.Single(), false);
                noBaseline.ReadJson = RunningAta();
                Check(started.Success && !reader.ReadDevice(started.Device).CanAbortSelfTest && !reader.AbortSelfTest(started.Device).Success &&
                    noBaseline.Count("abort") == 0, "A later valid log cannot retroactively establish a missing baseline.");
            }
            var nvme = new ScriptedCommands { Type = "nvme", ReadJson = NvmeJson };
            using (var reader = nvme.Reader())
            {
                var started = reader.StartSelfTest(reader.ReadAll().Devices.Single(), false);
                nvme.ReadJson = NvmeJson.Replace("\"value\":0,\"string\":\"No self-test in progress\"", "\"value\":1,\"string\":\"Short self-test in progress\"")
                    .Replace("\"table\":[", "\"current_self_test_completion_percent\":20,\"table\":[");
                var matching = reader.ReadDevice(started.Device);
                Check(matching.CanAbortSelfTest, "NVMe operation and unchanged result history must be recognized.");
                nvme.ReadJson = nvme.ReadJson.Replace("\"table\":[", "\"table\":[{\"self_test_code\":{\"value\":1},\"self_test_result\":{\"value\":0},\"power_on_hours\":2345},");
                Check(!reader.AbortSelfTest(matching).Success && nvme.Count("abort") == 0, "A newly logged completion invalidates NVMe abort even when the next test has the same type.");
            }
        }

        private sealed class ScriptedCommands
        {
            public string ReadJson = AtaJson, ReadError, Type = "ata";
            public int StartExitCode;
            readonly List<string> commands = new List<string>();
            public int Count(string operation) { return commands.Count(x => x == operation); }
            public SmartDiskReader Reader(Func<long> ticks = null)
            {
                return new SmartDiskReader(delegate(string operation, string name, string type)
                {
                    commands.Add(operation);
                    if (operation == "scan") return new SmartDiskReader.CommandResult { Output = "{\"devices\":[{\"name\":\"/dev/sda\",\"type\":\"" + Type + "\"}]}" };
                    Check(name == "/dev/sda" && type == Type, "A command changed its discovered physical device address.");
                    if (operation == "read") return new SmartDiskReader.CommandResult { Output = ReadJson, Error = ReadError, ExitCode = 4 };
                    return new SmartDiskReader.CommandResult { Output = "{\"smartctl\":{\"exit_status\":0}}", ExitCode = operation == "short" || operation == "long" ? StartExitCode : 0 };
                }, ticks ?? Stopwatch.GetTimestamp);
            }
        }

        public static void PackageChecks()
        {
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "smartmontools");
            string executable = Path.Combine(directory, "smartctl.exe");
            Check(Hash(executable) == "b5db94e5082c042be44994b7a4fa8f7b5c8e713b2ab1c9a560d8f7a7995ea27d", "The packaged CLI must be the pinned official smartctl 7.5 x64 binary.");
            Check(Hash(Path.Combine(directory, "drivedb.h")) == "dd39c6a520d38895da61923fe26fe7c9c5eb3f42325f2e4477a06ed7a61966d0", "The packaged drive database must match the pinned release.");
            Check(Hash(Path.Combine(directory, "source", "smartmontools-7.5.tar.gz")) == "690b83ca331378da9ea0d9d61008c4b22dde391387b9bbad7f29387f2595f76e", "The matching complete smartmontools source archive must accompany the binary.");
            Check(FileVersionInfo.GetVersionInfo(executable).FileVersion == "7.5.0.5714", "The actual executable version resource must be 7.5.0.5714.");
            using (BinaryReader binary = new BinaryReader(File.OpenRead(executable)))
            {
                Check(binary.ReadUInt16() == 0x5a4d, "smartctl is not a Windows executable.");
                binary.BaseStream.Position = 0x3c; int header = binary.ReadInt32(); binary.BaseStream.Position = header;
                Check(binary.ReadUInt32() == 0x00004550 && binary.ReadUInt16() == 0x8664, "The packaged CLI must be an AMD64 PE, not the x86 binary from the same installer.");
            }
            foreach (string file in new[] { "COPYING.txt", "AUTHORS.txt", "smartctl.8.html", "SOURCE-NOTICE.txt" })
                Check(File.Exists(Path.Combine(directory, file)), "Missing smartmontools source/license documentation: " + file);
            Check(!File.Exists(Path.Combine(directory, "smartd.exe")), "This integration must not add the resident smartd daemon.");
            Check(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "smartmontools-lock.json")), "The distributed package must retain its dependency lock manifest.");
            using (SmartDiskReader reader = new SmartDiskReader())
            {
                Check(GetField(reader, "activeProcess") == null, "Constructing the disk reader must not launch a hardware process.");
                SmartDiskDevice arbitrary = SmartDiskReader.ParseDevice(AtaJson, "/dev/sda", "ata", 0);
                Check(!reader.StartSelfTest(arbitrary, false).Success && !reader.AbortSelfTest(arbitrary).Success, "Unscanned device objects cannot start or abort physical tests.");
                Check(!reader.ReadDevice(arbitrary).ReadSucceeded && GetField(reader, "activeProcess") == null, "Refusing unscanned devices must not issue a disk command.");
            }
        }

        public static void DialogChecks(string screenshotDir)
        {
            string output = Path.Combine(screenshotDir, "synthetic-smart"); Directory.CreateDirectory(output);
            using (SmartDiskDialog dialog = new SmartDiskDialog(false))
            {
                dialog.Show(); Settle(dialog);
                Check(!dialog.WorkInProgress && (dialog.CurrentReport == null || dialog.CurrentReport.Devices.Count == 0), "Opening the synthetic preview must not automatically query real hardware.");
                Check(!Button(dialog, "shortButton").Enabled && !Button(dialog, "longButton").Enabled && !Button(dialog, "abortButton").Enabled, "Disk operations must be disabled before any device is selected.");
                SmartDiskReport report = new SmartDiskReport { CapturedAt = DateTime.Now, Status = "合成演示数据：不代表本机硬盘状态" };
                report.Devices.Add(SmartDiskReader.ParseDevice(AtaJson, "/dev/sda", "ata", 4));
                report.Devices[0].Model = "Fixture SATA Physical Disk With A Deliberately Long Model Name / 合成长型号用于验证完整换行显示";
                report.Devices.Add(SmartDiskReader.ParseDevice(NvmeJson, "/dev/sdb", "nvme", 0));
                report.Devices.Add(SmartDiskReader.ParseDevice("{\"smartctl\":{\"messages\":[{\"string\":\"Fixture access denied\",\"severity\":\"error\"}]}}", "/dev/sdc", "ata", 2));
                dialog.ApplyReport(report); Settle(dialog);
                Check(dialog.SelectedDevice != null && dialog.CurrentReport == report && !dialog.WorkInProgress, "Applying a saved report must bind its first device without launching a process.");
                Check(!Button(dialog, "abortButton").Enabled, "Abort must be disabled for a test that was never started by this session.");
                DataGridView devices = (DataGridView)GetField(dialog, "deviceGrid");
                Check(devices.Rows.Count == report.Devices.Count, "The physical disk list must retain failed devices as well as successful ones.");
                foreach (int width in new[] { 1180, 940 })
                {
                    dialog.ClientSize = new Size(width, width == 1180 ? 800 : 650); Settle(dialog);
                    devices.ClearSelection(); devices.CurrentCell = devices.Rows[1].Cells[0]; devices.Rows[1].Selected = true; Settle(dialog);
                    Check(dialog.SelectedDevice.Name == "/dev/sdb", "Selecting another disk must update details for that physical device.");
                    ValidateBounds(dialog);
                    TabControl tabs = (TabControl)GetField(dialog, "tabs");
                    foreach (TabPage page in tabs.TabPages)
                    {
                        tabs.SelectedTab = page;
                        int deviceIndex = tabs.SelectedIndex == 1 ? 0 : 1;
                        devices.CurrentCell = devices.Rows[deviceIndex].Cells[0]; devices.Rows[deviceIndex].Selected = true;
                        Settle(dialog); ValidateBounds(dialog);
                        if (tabs.SelectedIndex == 1)
                            Check(((DataGridView)GetField(dialog, "attributesGrid")).Rows.Count == 4, "The ATA attributes tab must display the selected disk's real parsed attribute rows.");
                        Save(dialog, Path.Combine(output, "fixture-smart-" + width + "-tab" + tabs.SelectedIndex + ".png"));
                    }
                }
                devices.CurrentCell = devices.Rows[2].Cells[0]; devices.Rows[2].Selected = true; Settle(dialog);
                Check(!Button(dialog, "shortButton").Enabled && !Button(dialog, "longButton").Enabled && !Button(dialog, "abortButton").Enabled, "Unavailable or unsupported devices must not offer self-test actions.");
                dialog.ApplyReport(new SmartDiskReport { Status = "合成：未发现硬盘" }); Settle(dialog);
                Check(dialog.SelectedDevice == null && !Button(dialog, "shortButton").Enabled && !Button(dialog, "longButton").Enabled && !Button(dialog, "abortButton").Enabled, "Clearing the device report must clear selection and disable operations.");
                dialog.Close();
            }
        }

        private static bool HasMetricValue(SmartDiskDevice device, string value) { return device.Metrics.Any(x => x.Value == value || x.Value.Contains(value)); }
        private static void ExpectRejected(Action action)
        {
            bool rejected = false; try { action(); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Unsafe command input must be rejected before a process can be launched.");
        }
        private static string Hash(string path)
        {
            Check(File.Exists(path), "Missing packaged file: " + path);
            using (SHA256 hash = SHA256.Create()) using (Stream input = File.OpenRead(path))
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
        private static object GetField(object value, string name)
        {
            FieldInfo field = value.GetType().GetField(name, PrivateInstance); Check(field != null, "Missing dialog check field: " + name); return field.GetValue(value);
        }
        private static Button Button(SmartDiskDialog dialog, string name) { return (Button)GetField(dialog, name); }
        private static void Settle(Form dialog) { dialog.PerformLayout(); Application.DoEvents(); dialog.Refresh(); Application.DoEvents(); }
        private static void Save(Form dialog, string path)
        {
            using (Bitmap bitmap = new Bitmap(dialog.Width, dialog.Height)) { dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, dialog.Size)); bitmap.Save(path, ImageFormat.Png); }
            Check(new FileInfo(path).Length > 2048, "The synthetic SMART preview screenshot is empty."); Console.WriteLine("SHOT SYNTHETIC " + Path.GetFileName(path));
        }
        private static void ValidateBounds(Control parent)
        {
            if (!parent.Visible || parent is DataGridView) return;
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible) continue;
                Check(child.Width > 0 && child.Height > 0, "SMART preview has an empty visible control: " + child.Name);
                ScrollableControl scroll = parent as ScrollableControl;
                if (scroll == null || !scroll.AutoScroll)
                    Check(child.Left >= -2 && child.Top >= -2 && child.Right <= parent.ClientSize.Width + 2 && child.Bottom <= parent.ClientSize.Height + 2, "SMART preview control clips outside its parent: " + child.Name + " " + child.Bounds + " / " + parent.ClientSize);
                Button button = child as Button;
                if (button != null)
                {
                    Size text = TextRenderer.MeasureText(button.Text, button.Font);
                    Check(button.ClientSize.Height >= text.Height && button.ClientSize.Width >= text.Width, "SMART action text is clipped: " + button.Text);
                }
                TextBox textBox = child as TextBox;
                if (textBox != null && textBox.Multiline && textBox.Text.Length > 0)
                    Check(textBox.ScrollBars != ScrollBars.None || textBox.GetPreferredSize(new Size(textBox.ClientSize.Width, 0)).Height <= textBox.ClientSize.Height, "Long SMART detail text must fit or provide scrolling.");
                Label label = child as Label;
                if (label != null && !String.IsNullOrWhiteSpace(label.Text))
                {
                    using (Graphics graphics = label.CreateGraphics())
                    {
                        Size measured = TextRenderer.MeasureText(graphics, label.Text, label.Font,
                            new Size(Math.Max(1, label.ClientSize.Width - label.Padding.Horizontal), Int32.MaxValue),
                            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                        Check(measured.Height <= label.ClientSize.Height - label.Padding.Vertical + 1, "SMART label text height is clipped: " + label.Name + " " + measured + " / " + label.ClientSize);
                    }
                }
                ValidateBounds(child);
            }
        }
        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
