// Build with the application's src/*.cs and /main:QingMonitor.SmokeTests.
// Main UI screenshots use actual local telemetry. Synthetic hover fixture shots
// are explicitly identified and saved under synthetic-hover/.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace QingMonitor
{
    public static class SmokeTests
    {
        static int passed;
        static int failed;
        static readonly List<string> failures = new List<string>();
        static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string root = FindRoot();
            string output = Path.Combine(root, "dist", "qa");
            if (args.Length == 2 && args[0] == "--out") output = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(output);

            Run("Settings.Validate clamps threshold boundaries", TestSettingsBoundaries);
            Run("Settings.Validate preserves supported sampling intervals", TestIntervals);
            Run("Overlay settings preserve legacy JSON defaults and round-trip", TestOverlaySettingsSerialization);
            Run("Overlay settings clamp values and filter invalid metric keys", TestOverlaySettingsValidation);
            Run("Overlay size preferences preserve automatic sizing, saved dimensions and dialog cancellation", OverlayResizeChecks.SettingsChecks);
            Run("Compact overlay layout, edge resizing, scrolling, locking and restored size", delegate { OverlayResizeChecks.InteractionChecks(Path.Combine(output, "synthetic-overlay-resize")); });
            Run("Heavy process ranking handles ordering, missing values and limits", ProcessRankingChecks.Run);
            Run("Overlay positioning supports negative coordinates and removed monitors", TestOverlayPositioning);
            Run("Overlay metrics preserve missing readings, rates and temperature groups", TestOverlayMetrics);
            Run("Cancelling overlay settings leaves the original settings unchanged", TestOverlayDialogCancel);
            Run("Confirming overlay settings applies only overlay preferences", delegate { TestOverlayDialogConfirm(output); });
            Run("HealthEngine CPU triggers at 10 seconds", TestCpuSustain);
            Run("HealthEngine suppresses duplicate alerts for 5 minutes", TestCooldown);
            Run("HealthEngine recovery restarts sustained-load timing", TestRecovery);
            Run("HealthEngine.ResetPending restarts sustained-load timing", TestResetPending);
            Run("HealthEngine resets after sleep and rejects missing CPU values", TestSamplingGap);
            Run("Temperature alerts require fresh contiguous readings and monotonic cooldown", ReviewStateChecks.Alerts);
            Run("History preserves unavailable values and cadence across midnight and clock rollback", delegate { ReviewStateChecks.History(output); });
            Run("Login launch resolves the project release and preserves standalone paths", delegate { ReviewStateChecks.AutoStartPaths(output); });
            Run("Fast collection, independent slow sources and availability across baselines", CollectorReviewChecks.Run);
            Run("Missing readings stay unknown in windows and reports", ReviewUiChecks.Readings);
            Run("Process grid updates preserve identity and reuse unchanged rows", ReviewUiChecks.ProcessGrid);
            Run("Active alarm, missing sensor, recovery and notification cooldown", MonitorChecks.Health);
            Run("Minute peaks, event history, day rollover and local history window", delegate { MonitorChecks.History(output); });
            Run("Volume and sensor refresh retain identity, focus and scroll", MonitorChecks.Tables);
            Run("Disk activity maps events, direction, privilege and visible rows", DiskActivityChecks.Run);
            Run("Disk health mapping, history and alerts", DiskHealthChecks.Run);
            Run("Network quality, link state and daily counters", NetworkQualityChecks.Run);
            Run("Replay captures the correct sample, triggers and retention", delegate { FeatureChecks.Replay(output); });
            Run("Grouped application totals, drilldown and safe identities", delegate { FeatureChecks.Apps(output); });
            Run("Resume and extended sampling gaps rebaseline CPU and process ranks", MonitorChecks.Resume);
            Run("GPU selection keeps load, temperature and details on one device", GpuChecks.Run);
            Run("Temperature status, live diagnostics and actions", TemperatureChecks.Run);
            Run("First real launch catches up a prepared release exactly once", delegate { UpgradeChecks.Run(output); });
            Run("Hardware sensor parsing supports localized and raw JSON values", TestSensorParsing);
            Run("Embedded hardware library, driver package and temperature selection", EmbeddedSensorChecks.Run);
            Run("Native process identity matches Windows current process", TestNativeProcesses);
            Run("ProcessActions.Refusal protects self, system and unknown identity", TestProcessProtection);
            Run("HistoryStore.CsvRow uses invariant numeric formatting", TestCsvInvariant);
            Run("Typography checks reject the original Chinese heading clipping defect", TypographyChecks.CheckRegressionFixture);
            Run("Hover defaults preserve explicit locking and legacy preferences", HoverDetailsChecks.SettingsCompatibility);
            Run("ETW process network schemas, loopback filtering and lifecycle", ProcessNetworkReaderChecks.Run);
            Run("Hover details use independent real-metric rankings and unavailable states", HoverDetailsChecks.DataChecks);
            Run("Per-volume counters, individual warm-up, partial readings and reports", HoverDetailsChecks.VolumeCounters);
            Run("Per-volume hover sorting, live updates and scrolling", delegate { HoverDetailsChecks.VolumeHover(Path.Combine(output, "synthetic-hover")); });
            Run("Hover timing and screen placement preserve safe reading transitions", HoverDetailsChecks.GeometryAndStateChecks);
            Run("Floating metric hover interaction, scrolling, locking and no-activation", delegate { HoverDetailsChecks.InteractionChecks(Path.Combine(output, "synthetic-hover")); });
            Run("SMART / NVMe parsing, device identity and self-test command guards", SmartDiskChecks.DataChecks);
            Run("Pinned smartmontools x64 runtime, source and lazy lifecycle", SmartDiskChecks.PackageChecks);
            Run("Disk check dialog details and actions at two window sizes", delegate { SmartDiskChecks.DialogChecks(Path.Combine(output, "synthetic-disk-check")); });
            Run("Real telemetry and all six UI pages at two window widths", delegate { TestUi(output); });

            Console.WriteLine();
            Console.WriteLine("RESULT: " + passed + " PASS, " + failed + " FAIL");
            Console.WriteLine("QA screenshots: " + output);
            foreach (string message in failures) Console.WriteLine("FAILURE: " + message);
            return failed == 0 ? 0 : 1;
        }

        static string FindRoot()
        {
            string[] starts = { Environment.CurrentDirectory, AppDomain.CurrentDomain.BaseDirectory };
            foreach (string start in starts)
            {
                DirectoryInfo current = new DirectoryInfo(start);
                while (current != null)
                {
                    if (File.Exists(Path.Combine(current.FullName, "src", "MainForm.cs"))) return current.FullName;
                    current = current.Parent;
                }
            }
            return Environment.CurrentDirectory;
        }

        static void Run(string name, Action test)
        {
            try { test(); Pass(name); }
            catch (Exception ex)
            {
                while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                failed++;
                string message = name + ": " + ex.Message;
                failures.Add(message);
                Console.WriteLine("FAIL " + message);
                Console.WriteLine(ex.StackTrace);
            }
        }

        static void Pass(string name) { passed++; Console.WriteLine("PASS " + name); }
        static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        static void TestSettingsBoundaries()
        {
            Settings settings = new Settings { IntervalSeconds = -1, CpuThreshold = int.MinValue, MemoryThreshold = int.MaxValue, DiskThreshold = 49 };
            settings.Validate();
            Check(settings.IntervalSeconds == 2, "Invalid sampling interval must fall back to 2 seconds.");
            Check(settings.CpuThreshold == 50, "CPU threshold lower bound is 50.");
            Check(settings.MemoryThreshold == 100, "Memory threshold upper bound is 100.");
            Check(settings.DiskThreshold == 50, "Disk threshold lower bound is 50.");
            settings.CpuThreshold = 101; settings.MemoryThreshold = 49; settings.DiskThreshold = int.MaxValue;
            settings.Validate();
            Check(settings.CpuThreshold == 100 && settings.MemoryThreshold == 50 && settings.DiskThreshold == 100, "Threshold upper/lower clamps must be consistent.");
            settings.CpuThreshold = 50; settings.MemoryThreshold = 100; settings.DiskThreshold = 75;
            settings.Validate();
            Check(settings.CpuThreshold == 50 && settings.MemoryThreshold == 100 && settings.DiskThreshold == 75, "Valid boundary and interior values must be preserved.");
        }

        static void TestIntervals()
        {
            foreach (int interval in new[] { 2, 5, 10 })
            {
                Settings settings = new Settings { IntervalSeconds = interval };
                settings.Validate(); Check(settings.IntervalSeconds == interval, "Supported interval changed: " + interval);
            }
            foreach (int interval in new[] { int.MinValue, 0, 1, 3, 60, int.MaxValue })
            {
                Settings settings = new Settings { IntervalSeconds = interval };
                settings.Validate(); Check(settings.IntervalSeconds == 2, "Unsupported interval accepted: " + interval);
            }
        }

        static void TestOverlaySettingsSerialization()
        {
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            // Deserialize old settings in memory. No settings file is read or written here.
            Settings legacy = serializer.Deserialize<Settings>("{\"IntervalSeconds\":5,\"CpuThreshold\":77,\"CloseToTray\":false}");
            legacy.Validate();
            Check(legacy.IntervalSeconds == 5 && legacy.CpuThreshold == 77 && !legacy.CloseToTray, "Legacy settings were not preserved.");
            Check(legacy.OverlayEnabled && legacy.OverlayTopMost && !legacy.OverlayLocked, "Legacy JSON must retain the new overlay boolean defaults.");
            Check(legacy.OverlayOpacity == 82 && legacy.OverlayFontSize == 10, "Legacy JSON must retain default overlay opacity and font size.");
            Check(legacy.OverlayX == int.MinValue && legacy.OverlayY == int.MinValue, "Legacy JSON must leave the default-position sentinel intact.");
            Check(legacy.OverlayItems.SequenceEqual(new[] { "cpu", "memory", "download", "upload", "diskRead", "diskWrite", "gpu" }), "Legacy JSON lost the default metric selection or ordering.");
            Check(legacy.OverlayShowTopProcesses && legacy.OverlayProcessCount == 3 && legacy.OverlayProcessSort == "cpu", "Legacy preferences did not enable the default CPU ranking.");

            Settings custom = new Settings
            {
                IntervalSeconds = 10, CpuThreshold = 74, CloseToTray = false,
                OverlayEnabled = false, OverlayTopMost = false, OverlayLocked = true,
                OverlayOpacity = 57, OverlayFontSize = 13,
                OverlayX = -1240, OverlayY = 87, OverlayDrive = "Z:\\",
                OverlayItems = new[] { "gpu", "cpuTemp", "freeDisk" }, OverlayShowTopProcesses = false, OverlayProcessCount = 5, OverlayProcessSort = "memory"
            };
            custom.Validate();
            string json = serializer.Serialize(custom);
            Settings copy = serializer.Deserialize<Settings>(json); copy.Validate();
            Check(copy.OverlayEnabled == custom.OverlayEnabled && copy.OverlayTopMost == custom.OverlayTopMost && copy.OverlayLocked == custom.OverlayLocked, "Overlay boolean preferences did not round-trip.");
            Check(copy.OverlayOpacity == 57 && copy.OverlayFontSize == 13 && copy.OverlayX == -1240 && copy.OverlayY == 87, "Overlay appearance or negative screen coordinates did not round-trip.");
            Check(copy.OverlayDrive == "Z:\\" && copy.OverlayItems.SequenceEqual(custom.OverlayItems), "Overlay drive or metric order did not round-trip.");
            Check(copy.IntervalSeconds == 10 && copy.CpuThreshold == 74 && !copy.CloseToTray, "Round-tripping overlay preferences changed unrelated settings.");
            Check(!copy.OverlayShowTopProcesses && copy.OverlayProcessCount == 5 && copy.OverlayProcessSort == "memory", "Process ranking preferences did not round-trip.");
            copy.OverlayItems[0] = "memory";
            Check(custom.OverlayItems[0] == "gpu", "Round-tripped metric arrays must be independent.");
        }

        static void TestOverlaySettingsValidation()
        {
            Settings settings = new Settings
            {
                OverlayOpacity = int.MinValue, OverlayFontSize = int.MaxValue,
                OverlayItems = new[] { null, "cpu", "unknown-key", "cpu", "download", "diskRead", "diskRead" }
            };
            settings.Validate();
            Check(settings.OverlayOpacity == 40 && settings.OverlayFontSize == 14, "Overlay appearance lower/upper limits were not enforced.");
            Check(settings.OverlayItems.SequenceEqual(new[] { "cpu", "download", "diskRead" }), "Invalid or duplicate metric keys were not removed while preserving order.");
            settings.OverlayOpacity = int.MaxValue; settings.OverlayFontSize = int.MinValue;
            settings.OverlayItems = null; settings.Validate();
            Check(settings.OverlayOpacity == 100 && settings.OverlayFontSize == 9, "Overlay appearance upper/lower limits were not enforced.");
            Check(settings.OverlayItems.SequenceEqual(new[] { "cpu", "memory" }), "Null metric selection must fall back to CPU and memory.");
            foreach (string[] invalid in new[] { new string[0], new[] { "unknown-key", null } })
            {
                settings.OverlayShowTopProcesses = false;
                settings.OverlayItems = invalid; settings.Validate();
                Check(settings.OverlayItems.SequenceEqual(new[] { "cpu", "memory" }), "An empty validated metric selection must have a useful fallback.");
            }
            settings.OverlayItems = OverlayMetrics.Keys.ToArray(); settings.OverlayOpacity = 82; settings.OverlayFontSize = 10; settings.Validate();
            Check(settings.OverlayItems.SequenceEqual(OverlayMetrics.Keys), "All supported metric keys should survive validation.");
            Check(settings.OverlayOpacity == 82 && settings.OverlayFontSize == 10, "Valid overlay appearance values should not change.");
            settings.OverlayProcessCount = int.MaxValue; settings.OverlayProcessSort = "invalid"; settings.Validate();
            Check(settings.OverlayProcessCount == 5 && settings.OverlayProcessSort == "cpu", "Invalid process ranking preferences were not normalized.");
            settings.OverlayProcessCount = int.MinValue; settings.OverlayShowTopProcesses = true; settings.OverlayItems = new string[0]; settings.Validate();
            Check(settings.OverlayProcessCount == 1 && settings.OverlayItems.Length == 0, "A process-only floating window must be supported.");
        }

        static void TestOverlayPositioning()
        {
            Rectangle primary = new Rectangle(0, 0, 1920, 1040);
            Rectangle left = new Rectangle(-1600, -200, 1600, 900);
            Rectangle[] both = { primary, left };
            Size size = new Size(280, 240);
            Point existing = new Point(-1450, -120);
            Check(FloatingWindow.ConstrainLocation(existing, size, both) == existing, "A valid position on a monitor with negative coordinates must not be moved.");
            foreach (Point saved in new[] { new Point(-1700, -260), new Point(-80, 900), new Point(2400, 120), new Point(100, 2000) })
            {
                Point constrained = FloatingWindow.ConstrainLocation(saved, size, both);
                Check(both.Any(x => x.Contains(new Rectangle(constrained, size))), "Constrained overlay is not fully visible on any working area: " + saved + " -> " + constrained);
            }
            Point removed = FloatingWindow.ConstrainLocation(existing, size, new[] { primary });
            Check(primary.Contains(new Rectangle(removed, size)), "An overlay saved on a removed monitor must return to the remaining working area.");
            Point onlyNegative = FloatingWindow.ConstrainLocation(new Point(5000, 5000), size, new[] { left });
            Check(left.Contains(new Rectangle(onlyNegative, size)), "A remaining monitor may have an entirely negative X origin.");
        }

        static void TestOverlayMetrics()
        {
            Settings settings = new Settings { OverlayDrive = "Z:\\" };
            Check(OverlayMetrics.Keys.Length > 1 && OverlayMetrics.Keys.Distinct().Count() == OverlayMetrics.Keys.Length, "Overlay metric keys must be unique.");
            foreach (string key in OverlayMetrics.Keys)
            {
                Check(!string.IsNullOrWhiteSpace(OverlayMetrics.Label(key)), "Metric is missing its display label: " + key);
                Check(OverlayMetrics.Value(key, null, settings) == "—", "A null snapshot must not display a fabricated reading: " + key);
            }
            Snapshot missing = new Snapshot
            {
                CpuPercent = 97, DiskReadBytes = 1048576, DiskWriteBytes = 2097152,
                NetworkReceiveBytes = 3145728, NetworkSendBytes = 4194304
            };
            foreach (string key in new[] { "cpu", "memory", "memoryUsed", "gpu", "download", "upload", "diskRead", "diskWrite", "cpuTemp", "gpuTemp", "freeDisk" })
                Check(OverlayMetrics.Value(key, missing, settings) == "—", "Unavailable or warming-up data must remain unavailable: " + key);

            // This is a unit fixture only. The UI screenshots receive actual telemetry.
            Snapshot available = new Snapshot
            {
                CpuAvailable = true, CpuPercent = 37.5, MemoryTotal = 8L * 1024 * 1024 * 1024,
                MemoryUsed = 3L * 1024 * 1024 * 1024, MemoryPercent = 37.5,
                RatesWarmedUp = true, DiskReadAvailable = true, DiskWriteAvailable = true,
                NetworkReceiveBytes = 1048576, NetworkSendBytes = 2048,
                DiskReadBytes = 4194304, DiskWriteBytes = 8192, GpuPercent = 23.5
            };
            Check(OverlayMetrics.Value("cpu", available, settings).Contains(Theme.Percent(37.5)), "CPU display must preserve the sampled percentage.");
            Check(OverlayMetrics.Value("memory", available, settings).Contains(Theme.Percent(37.5)), "Memory display must preserve the sampled percentage.");
            Check(OverlayMetrics.Value("memoryUsed", available, settings).Contains(Theme.Bytes(available.MemoryUsed)), "Used memory must retain its byte unit.");
            Check(OverlayMetrics.Value("download", available, settings) == Theme.Rate(1048576), "Download metric must display bytes per second, not bits per second.");
            Check(OverlayMetrics.Value("upload", available, settings) == Theme.Rate(2048), "Upload metric must use the upload reading and its rate unit.");
            Check(OverlayMetrics.Value("diskRead", available, settings) == Theme.Rate(4194304), "Disk read metric has the wrong reading or unit.");
            Check(OverlayMetrics.Value("diskWrite", available, settings) == Theme.Rate(8192), "Disk write metric has the wrong reading or unit.");
            Check(OverlayMetrics.Value("gpu", available, settings).Contains(Theme.Percent(23.5)), "GPU display must preserve its percentage.");
            available.Disks.Add(new DiskSample { Name = "C:\\", Free = 99L * 1024 * 1024 * 1024, Total = 200L * 1024 * 1024 * 1024 });
            Check(OverlayMetrics.Value("freeDisk", available, settings) == "—", "A missing selected drive must not silently display a different drive's free space.");
            available.Disks.Add(new DiskSample { Name = "Z:\\", Free = 12L * 1024 * 1024 * 1024, Total = 100L * 1024 * 1024 * 1024 });
            Check(OverlayMetrics.Value("freeDisk", available, settings).Contains(Theme.Bytes(12L * 1024 * 1024 * 1024)), "Selected drive free space has the wrong value or byte unit.");

            available.Sensors.Add(new SensorSample { Name = "CPU Package", Hardware = "Intel CPU", Type = "Temperature", Unit = "°C", Value = 72 });
            available.Sensors.Add(new SensorSample { Name = "CPU Core", Hardware = "Intel CPU", Type = "Temperature", Unit = "°C", Value = 60 });
            available.Sensors.Add(new SensorSample { Name = "GPU Core", Hardware = "NVIDIA GPU", Type = "Temperature", Unit = "°C", Value = 58 });
            available.Sensors.Add(new SensorSample { Name = "SSD", Hardware = "NVMe SSD", Type = "Temperature", Unit = "°C", Value = 99 });
            available.Sensors.Add(new SensorSample { Name = "CPU Clock", Hardware = "Intel CPU", Type = "Clock", Unit = "MHz", Value = 5200 });
            available.Sensors.Add(new SensorSample { Name = "GPU Power", Hardware = "NVIDIA GPU", Type = "Power", Unit = "W", Value = 120 });
            available.Sensors.Add(new SensorSample { Name = "Invalid CPU", Hardware = "Intel CPU", Type = "Temperature", Unit = "°C", Value = double.NaN });
            available.Sensors.Add(new SensorSample { Name = "Invalid GPU", Hardware = "NVIDIA GPU", Type = "Temperature", Unit = "°C", Value = double.PositiveInfinity });
            string cpuTemperature = OverlayMetrics.Value("cpuTemp", available, settings);
            string gpuTemperature = OverlayMetrics.Value("gpuTemp", available, settings);
            Check(cpuTemperature.Contains("72") && cpuTemperature.Contains("°C"), "CPU temperature must be the hottest valid CPU temperature, excluding SSD, clock and missing readings.");
            Check(gpuTemperature.Contains("58") && gpuTemperature.Contains("°C"), "GPU temperature must remain distinct from CPU temperature and GPU power.");
            available.Sensors.Clear();
            available.Sensors.Add(new SensorSample { Name = "Core", Hardware = "TEST-PC / AMD Ryzen 5 7600 / Temperatures", Type = "Temperature", Unit = "°C", Value = 65 });
            available.Sensors.Add(new SensorSample { Name = "Hot Spot", Hardware = "TEST-PC / AMD Radeon RX 7600 / Temperatures", Type = "Temperature", Unit = "°C", Value = 79 });
            available.Sensors.Add(new SensorSample { Name = "Board", Hardware = "ASUS Motherboard", Type = "Temperature", Unit = "°C", Value = 99 });
            Check(OverlayMetrics.Value("cpuTemp", available, settings).Contains("65"), "LHM HTTP CPU model names were not recognized.");
            Check(OverlayMetrics.Value("gpuTemp", available, settings).Contains("79"), "LHM HTTP GPU model names were not recognized.");
            available.Sensors.Clear();
            available.Sensors.Add(new SensorSample { Name = "CPU invalid", Hardware = "Intel CPU", Type = "Temperature", Unit = "°C", Value = -1 });
            Check(OverlayMetrics.Value("cpuTemp", available, settings) == "—", "Negative sensor sentinel values must not be displayed as real temperatures.");
            foreach (double invalid in new[] { -1d, double.NaN, double.PositiveInfinity })
            {
                available.GpuPercent = invalid;
                Check(OverlayMetrics.Value("gpu", available, settings) == "—", "Invalid GPU reading must remain unavailable: " + invalid);
            }
        }

        static void TestOverlayDialogCancel()
        {
            Settings original = new Settings
            {
                CpuThreshold = 76, OverlayOpacity = 82, OverlayFontSize = 10,
                OverlayEnabled = true, OverlayTopMost = true, OverlayLocked = false,
                OverlayItems = new[] { "cpu", "memory", "download" }, OverlayX = -420, OverlayY = 160
            };
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            string before = serializer.Serialize(original);
            using (FloatingSettingsDialog dialog = new FloatingSettingsDialog(original))
            {
                dialog.Show(); Settle(dialog);
                CheckedListBox metrics = Descendants(dialog).OfType<CheckedListBox>().Single(x => x.Name == "metricList");
                Check(metrics.Items.Count == OverlayMetrics.Keys.Length, "Settings dialog must offer every supported metric.");
                if (metrics.Items.Count > 0) metrics.SetItemChecked(0, !metrics.GetItemChecked(0));
                NumericUpDown opacity = Descendants(dialog).OfType<NumericUpDown>().Single(x => x.Name == "opacityInput");
                NumericUpDown fontSize = Descendants(dialog).OfType<NumericUpDown>().Single(x => x.Name == "fontSizeInput");
                opacity.Value = 47; fontSize.Value = 14;
                CheckBox enabled = Descendants(dialog).OfType<CheckBox>().Single(x => x.Name == "enabledCheck");
                enabled.Checked = !enabled.Checked;
                Check(serializer.Serialize(original) == before, "Editing the dialog changed the caller's Settings before confirmation.");
                IButtonControl cancel = dialog.CancelButton;
                Check(cancel != null, "Overlay settings dialog must offer a Cancel button.");
                cancel.PerformClick(); Application.DoEvents();
                Check(dialog.DialogResult != DialogResult.OK, "Cancel must not be treated as confirmation.");
                Check(dialog.ResultSettings == null, "Cancel must not return an applyable settings result.");
                Check(serializer.Serialize(original) == before, "Cancelling the overlay settings dialog mutated the caller's Settings or its metric array.");
            }
        }

        static void TestOverlayDialogConfirm(string output)
        {
            var original = new Settings { CpuThreshold = 76, OverlayOpacity = 82, OverlayItems = new[] { "cpu", "memory" } };
            using (var dialog = new FloatingSettingsDialog(original))
            {
                dialog.Show(); Settle(dialog);
                ValidateTree(dialog, "FloatingSettingsDialog");
                SaveScreenshot(dialog, Path.Combine(output, "overlay-settings.png"));
                var opacity = Descendants(dialog).OfType<NumericUpDown>().Single(x => x.Name == "opacityInput");
                var font = Descendants(dialog).OfType<NumericUpDown>().Single(x => x.Name == "fontSizeInput");
                opacity.Value = 68; font.Value = 12;
                var count = Descendants(dialog).OfType<NumericUpDown>().Single(x => x.Name == "processCountInput");
                var sort = Descendants(dialog).OfType<ComboBox>().Single(x => x.Name == "processSortInput");
                var topProcesses = Descendants(dialog).OfType<CheckBox>().Single(x => x.Name == "topProcessesCheck");
                count.Value = 5; sort.SelectedIndex = 1; topProcesses.Checked = true;
                dialog.AcceptButton.PerformClick(); Application.DoEvents();
                Check(dialog.DialogResult == DialogResult.OK && dialog.ResultSettings != null, "Confirmation did not return preferences.");
                Check(original.OverlayOpacity == 82, "Dialog mutated original settings before application.");
                original.ApplyOverlay(dialog.ResultSettings);
                Check(original.OverlayOpacity == 68 && original.OverlayFontSize == 12 && original.CpuThreshold == 76, "Applying overlay preferences changed unrelated settings.");
                Check(original.OverlayShowTopProcesses && original.OverlayProcessCount == 5 && original.OverlayProcessSort == "memory", "Ranking preferences were not applied.");
            }
        }

        static Snapshot HealthSample(DateTime time, double cpu)
        {
            return new Snapshot { Time = time, CpuPercent = cpu, CpuAvailable = true, MemoryPercent = 20 };
        }

        static void TestCpuSustain()
        {
            HealthEngine engine = new HealthEngine();
            Settings settings = new Settings();
            DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            foreach (int second in new[] { 0, 2, 4, 6, 8 })
                Check(engine.Update(HealthSample(time.AddSeconds(second), 95), settings).Count == 0, "CPU alert fired before 10 seconds.");
            List<HealthEvent> events = engine.Update(HealthSample(time.AddSeconds(10), 95), settings);
            Check(events.Count == 1 && events[0].Message.Contains("CPU"), "Expected exactly one CPU event at the 10-second boundary.");
            Check(engine.Events.Count == 1, "New event must be stored in the event history.");
        }

        static void TestCooldown()
        {
            HealthEngine engine = new HealthEngine(); Settings settings = new Settings();
            DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            for (int second = 0; second < 10; second += 2) engine.Update(HealthSample(time.AddSeconds(second), 95), settings);
            Check(engine.Update(HealthSample(time.AddSeconds(10), 95), settings).Count == 1, "First high-load event is missing.");
            for (int second = 12; second < 310; second += 2)
                Check(engine.Update(HealthSample(time.AddSeconds(second), 95), settings).Count == 0, "Duplicate event fired before 5-minute cooldown at t=" + second);
            Check(engine.Update(HealthSample(time.AddSeconds(310), 95), settings).Count == 1, "A continuing abnormality should be eligible after 5 minutes.");
        }

        static void TestRecovery()
        {
            HealthEngine engine = new HealthEngine(); Settings settings = new Settings();
            DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            engine.Update(HealthSample(time, 95), settings);
            engine.Update(HealthSample(time.AddSeconds(8), 95), settings);
            Check(engine.Update(HealthSample(time.AddSeconds(9), 10), settings).Count == 0, "Recovery must not produce a high-load event.");
            foreach (int second in new[] { 10, 12, 14, 16, 18 })
                Check(engine.Update(HealthSample(time.AddSeconds(second), 95), settings).Count == 0, "Pre-recovery duration leaked into a new high-load interval.");
            Check(engine.Update(HealthSample(time.AddSeconds(20), 95), settings).Count == 1, "A new 10-second high-load interval should produce one event.");
        }

        static void TestResetPending()
        {
            HealthEngine engine = new HealthEngine(); Settings settings = new Settings();
            DateTime time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            engine.Update(HealthSample(time, 95), settings);
            engine.Update(HealthSample(time.AddSeconds(8), 95), settings);
            engine.ResetPending();
            foreach (int second in new[] { 10, 12, 14, 16, 18 })
                Check(engine.Update(HealthSample(time.AddSeconds(second), 95), settings).Count == 0, "ResetPending did not discard elapsed high-load time.");
            Check(engine.Update(HealthSample(time.AddSeconds(20), 95), settings).Count == 1, "Sustained-load timing did not recover after reset.");
        }

        static void TestProcessProtection()
        {
            Check(ProcessActions.Refusal(null) != null, "A missing selection must be refused.");
            using (Process own = Process.GetCurrentProcess())
                Check(ProcessActions.Refusal(new ProcessSample { Id = own.Id, Name = own.ProcessName, Started = own.StartTime }) != null, "The monitor must refuse to end itself.");
            Check(ProcessActions.Refusal(new ProcessSample { Id = 4, Name = "System", Started = DateTime.Now }) != null, "PID 4 must be protected.");
            foreach (string name in new[] { "csrss.exe", "LSASS", "svchost", "wininit", "services", "Registry", "Secure System" })
                Check(ProcessActions.Refusal(new ProcessSample { Id = int.MaxValue, Name = name, Started = DateTime.Now }) != null, "Critical process name accepted: " + name);
            Check(ProcessActions.Refusal(new ProcessSample { Id = int.MaxValue, Name = "unit-no-start-time", Started = null }) != null, "Unknown process start time must be refused.");
            // No process is opened or terminated by this test; only the validation API is called.
            Check(ProcessActions.Refusal(new ProcessSample { Id = int.MaxValue, Name = "unit-ordinary-application", Started = DateTime.Now }) == null, "Ordinary identified process was unexpectedly refused.");
        }

        static void TestSamplingGap()
        {
            var engine = new HealthEngine(); var settings = new Settings(); DateTime t = DateTime.UtcNow;
            engine.Update(HealthSample(t, 95), settings); engine.Update(HealthSample(t.AddSeconds(8), 95), settings);
            Check(engine.Update(HealthSample(t.AddMinutes(3), 95), settings).Count == 0, "A sleep gap counted as continuous load.");
            var missing = HealthSample(t.AddMinutes(3).AddSeconds(10), 95); missing.CpuAvailable = false;
            Check(engine.Update(missing, settings).Count == 0, "An unavailable CPU reading produced an alert.");
        }

        static void TestSensorParsing()
        {
            MethodInfo parse = typeof(TelemetryCollector).GetMethod("ParseHttpSensor", BindingFlags.Static | BindingFlags.NonPublic);
            string[] inputs = { "51,5 °C", "1,234 RPM", "4.2 GHz", "85.5 W", "122 °F", "35.2 %" };
            double[] expected = { 51.5, 1234, 4200, 85.5, 50, 35.2 };
            string[] units = { "°C", "RPM", "MHz", "W", "°C", "%" };
            for (int i = 0; i < inputs.Length; i++)
            {
                var sensor = (SensorSample)parse.Invoke(null, new object[] { "Test sensor", inputs[i], "CPU" });
                Check(sensor != null && Math.Abs(sensor.Value - expected[i]) < 0.01 && sensor.Unit == units[i], "Unexpected parsed sensor: " + inputs[i]);
            }
            Check(parse.Invoke(null, new object[] { "Unknown", "N/A", "CPU" }) == null, "Unavailable text was parsed as a real reading.");
            var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            object tree = serializer.DeserializeObject("{\"Text\":\"CPU\",\"Children\":[{\"Text\":\"Package\",\"Type\":\"Temperature\",\"RawValue\":61.25,\"Value\":\"bad localized text\"}]}");
            var sensors = new List<SensorSample>();
            object[] args = { tree, "LHM", 0, 0, sensors };
            typeof(TelemetryCollector).GetMethod("WalkSensorTree", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
            Check(sensors.Count == 1 && sensors[0].Value == 61.25, "Raw sensor values did not take precedence over display text.");
        }

        static void TestNativeProcesses()
        {
            using (var reader = new NativeProcessReader())
            using (var process = Process.GetCurrentProcess())
            {
                List<NativeProcessInfo> entries;
                Check(reader.TryRead(out entries), "Native process snapshot failed on supported x64 Windows.");
                var item = entries.Single(x => x.Id == process.Id);
                Check(item.Name == process.ProcessName, "Current process name differs from Windows.");
                Check(item.Started.HasValue && item.Started.Value.ToUniversalTime() == process.StartTime.ToUniversalTime(), "Creation-time identity differs from Windows.");
                Check(item.Threads > 0 && item.CpuTicks >= 0 && item.MemoryBytes > 0, "Current process counters are invalid.");
                reader.Dispose();
                Check(!reader.TryRead(out entries), "Disposed native reader still returned data.");
            }
        }

        static void TestCsvInvariant()
        {
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            CultureInfo previousUi = Thread.CurrentThread.CurrentUICulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
                Snapshot sample = new Snapshot
                {
                    Time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                    CpuPercent = 12.34, CpuAvailable = true, DiskReadAvailable = true, DiskWriteAvailable = true, RatesWarmedUp = true, MemoryTotal = 1891085323L, MemoryPercent = 56.78, MemoryUsed = 1073741824L,
                    DiskReadBytes = 2048, DiskWriteBytes = 4096, NetworkReceiveBytes = 1024,
                    NetworkSendBytes = 512, GpuPercent = 42.12
                };
                string row = HistoryStore.CsvRow(sample);
                Check(row.EndsWith("\r\n", StringComparison.Ordinal), "CSV rows must end with CRLF.");
                string[] fields = row.TrimEnd('\r', '\n').Split(',');
                Check(fields.Length == 9, "Decimal-comma culture broke the nine-column CSV structure.");
                Check(fields[0] == "2026-01-02T03:04:05.0000000Z", "CSV timestamp must preserve round-trip precision.");
                Check(fields[1] == "12.34" && fields[2] == "56.78" && fields[8] == "42.12", "CSV floating-point fields must use decimal points.");
                Check(fields[3] == "1073741824" && fields[4] == "2048" && fields[7] == "512", "CSV numeric fields must not contain grouping separators.");
                sample.GpuPercent = null;
                Check(HistoryStore.CsvRow(sample).EndsWith(",\r\n", StringComparison.Ordinal), "Unavailable GPU data must leave an empty final field.");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previous;
                Thread.CurrentThread.CurrentUICulture = previousUi;
            }
        }

        static void TestUi(string output)
        {
            using (MainForm form = new MainForm(true))
            {
                // Change only this form's in-memory settings. Do not save settings,
                // show notifications, write history, or touch Windows startup registration.
                Settings settings = (Settings)GetField(form, "settings");
                settings.Notifications = false; settings.KeepHistory = false;
                form.Show(); form.WindowState = FormWindowState.Normal;
                Application.DoEvents();
                FloatingWindow integratedOverlay = (FloatingWindow)GetField(form, "overlay");
                Check(integratedOverlay != null && !integratedOverlay.Visible, "Preview mode must not automatically show the desktop overlay.");
                TelemetryCollector collector = (TelemetryCollector)GetField(form, "collector");
                Snapshot first = collector.Collect(false);
                Thread.Sleep(1250);
                Snapshot second = collector.Collect(false);
                CheckRealSample(second);
                Pass("TelemetryCollector returned real CPU, memory and process data");
                Invoke(form, "ApplySample", first);
                Invoke(form, "ApplySample", second);
                Run("Floating overlay real-data layout, opacity and TopMost preferences", delegate { TestOverlayUi(second, output); });

                string[] pages = { "overview", "processes", "storage", "network", "system", "settings" };
                foreach (int width in new[] { 1380, 1100 })
                {
                    form.ClientSize = new Size(width, width == 1380 ? 870 : 760);
                    foreach (string page in pages)
                    {
                        Invoke(form, "Navigate", page);
                        Settle(form);
                        string prefix = width + "-" + page;
                        SaveScreenshot(form, Path.Combine(output, prefix + ".png"));
                        Run("UI layout " + prefix, delegate { ValidateTree(form, "MainForm"); TypographyChecks.ValidateKeyLabels(form, page == "overview"); });
                        if (page == "system")
                        {
                            TabControl tabs = Descendants(form).OfType<TabControl>().FirstOrDefault(x => x.Visible);
                            Check(tabs != null && tabs.TabPages.Count >= 3, "System tabs were not found.");
                            for (int index = 1; index < tabs.TabPages.Count; index++)
                            {
                                tabs.SelectedIndex = index; Settle(form);
                                string tabName = prefix + "-tab" + (index + 1);
                                SaveScreenshot(form, Path.Combine(output, tabName + ".png"));
                                Run("UI layout " + tabName, delegate { ValidateTree(form, "MainForm"); });
                            }
                            tabs.SelectedIndex = 0;
                        }
                    }
                }
                Run("Custom-painted text layouts at 96, 120 and 144 DPI", delegate { TypographyChecks.ValidatePaintedControls(second, output); });
                Run("Overview typography at host baseline, Scale 1.25 and Scale 1.5", delegate { TypographyChecks.RenderScaledOverview(second, output); });
                form.CloseForReal();
            }
        }

        static void TestOverlayUi(Snapshot actual, string output)
        {
            Settings settings = new Settings
            {
                OverlayEnabled = true, OverlayTopMost = false, OverlayLocked = false,
                OverlayOpacity = 64, OverlayFontSize = 10, OverlayItems = new[] { "cpu" },
                Notifications = false, KeepHistory = false
            };
            using (FloatingWindow window = new FloatingWindow(settings))
            {
                window.ApplySettings(); window.UpdateSnapshot(actual, false);
                window.Show(); Settle(window);
                Check(!window.TopMost, "An overlay configured without TopMost must not remain always on top.");
                Check(Math.Abs(window.Opacity - .64) < .011, "Overlay opacity must apply the configured percentage.");
                Check(!window.ShowInTaskbar && window.FormBorderStyle == FormBorderStyle.None, "A floating overlay must not show a taskbar entry or native window border.");
                PropertyInfo activation = typeof(FloatingWindow).GetProperty("ShowWithoutActivation", PrivateInstance);
                Check(activation != null && (bool)activation.GetValue(window, null), "Showing the desktop overlay must not activate it.");
                Check(window.ClientSize.Width >= 120 && window.ClientSize.Height >= 20, "Single-metric overlay does not have a usable content area.");
                ValidateTree(window, "FloatingWindow(single)");
                int singleHeight = window.ClientSize.Height;
                SaveScreenshot(window, Path.Combine(output, "overlay-single.png"));

                settings.OverlayItems = OverlayMetrics.Keys.ToArray();
                settings.OverlayTopMost = true; settings.OverlayLocked = true;
                settings.OverlayOpacity = 100;
                window.ApplySettings(); window.UpdateSnapshot(actual, false); Settle(window);
                Check(window.TopMost, "Changing overlay TopMost to true must take effect.");
                Check(Math.Abs(window.Opacity - 1) < .011, "Full-opacity setting did not apply.");
                Check(window.ClientSize.Height > singleHeight, "Adding metric rows must increase overlay height.");
                ValidateTree(window, "FloatingWindow(all metrics)");
                int allHeight = window.ClientSize.Height;

                settings.OverlayFontSize = 14; window.ApplySettings(); Settle(window);
                Check(window.ClientSize.Height >= allHeight, "Larger text must not reduce the space allocated for metric rows.");
                using (Font textFont = Theme.Font(14))
                {
                    int measuredLine = TextRenderer.MeasureText("状态", textFont, Size.Empty, TextFormatFlags.NoPadding).Height;
                    Check(window.ClientSize.Height >= OverlayMetrics.Keys.Length * measuredLine, "Overlay is too short to fit every metric at the maximum font size.");
                }
                ValidateTree(window, "FloatingWindow(all metrics, font 14)");
                Rectangle bounds = new Rectangle(window.Location, window.Size);
                Check(Screen.AllScreens.Any(x => x.WorkingArea.Contains(bounds)), "Overlay must remain inside an available screen working area after resizing.");
                int contentHeight = (int)GetField(window, "contentHeight");
                typeof(FloatingWindow).GetField("viewportHeight", PrivateInstance).SetValue(window, 100);
                typeof(FloatingWindow).GetField("contentOffset", PrivateInstance).SetValue(window, 0);
                typeof(FloatingWindow).GetMethod("OnMouseWheel", PrivateInstance).Invoke(window, new object[] { new MouseEventArgs(MouseButtons.None, 0, 10, 100, -120) });
                int offset = (int)GetField(window, "contentOffset");
                Check(offset > 0 && offset <= contentHeight - 100, "Overflowing content must scroll within its bounds.");
                typeof(FloatingWindow).GetMethod("OnMouseWheel", PrivateInstance).Invoke(window, new object[] { new MouseEventArgs(MouseButtons.None, 0, 10, 100, 12000) });
                Check((int)GetField(window, "contentOffset") == 0, "Scrolling above the content must clamp to the first row.");

                // The screenshot deliberately keeps missing sensors/GPU readings missing.
                // It contains the same unmodified real snapshot as the main UI screenshots.
                settings.OverlayFontSize = 10; settings.OverlayOpacity = 82;
                window.ApplySettings(); window.UpdateSnapshot(actual, false); Settle(window);
                SaveScreenshot(window, Path.Combine(output, "overlay.png"));
                settings.OverlayItems = new string[0]; settings.OverlayProcessSort = "memory"; settings.OverlayProcessCount = 5; settings.OverlayShowTopProcesses = true;
                window.ApplySettings(); window.UpdateSnapshot(actual, false); Settle(window);
                Check(window.Width > 0 && window.Height > 0 && ((List<ProcessSample>)GetField(window, "topProcesses")).Count <= 5, "Process-only overlay did not apply the requested count.");
                SaveScreenshot(window, Path.Combine(output, "overlay-programs.png"));
                settings.OverlayShowTopProcesses = false; settings.OverlayItems = new[] { "cpu" }; window.ApplySettings(); window.UpdateSnapshot(actual, false); Settle(window);
                Check(((List<ProcessSample>)GetField(window, "topProcesses")).Count == 0, "Disabling the ranking must remove its displayed records.");
                window.UpdateSnapshot(actual, true); Settle(window);
                SaveScreenshot(window, Path.Combine(output, "overlay-paused.png"));
                int hides = 0; window.HideRequested += delegate { hides++; };
                window.Close();
                Check(!window.IsDisposed && !window.Visible && hides == 1, "Closing the overlay must hide it and preserve recovery.");
                window.Show(); Settle(window);
                Check(window.Visible, "A hidden overlay could not be shown again.");
            }
            using (var support = new SensorSupportDialog(actual, delegate { }))
            {
                support.Show(); Settle(support); ValidateTree(support, "SensorSupportDialog");
                SaveScreenshot(support, Path.Combine(output, "sensor-support.png")); support.Close();
            }
        }

        static object GetField(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, PrivateInstance);
            Check(field != null, "Missing test integration field: " + name);
            return field.GetValue(target);
        }

        static void Invoke(object target, string name, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(name, PrivateInstance);
            Check(method != null, "Missing test integration method: " + name);
            method.Invoke(target, args);
        }

        static void CheckRealSample(Snapshot sample)
        {
            Check(sample.Time != default(DateTime), "Real sample timestamp was not populated.");
            Check(!double.IsNaN(sample.CpuPercent) && !double.IsInfinity(sample.CpuPercent) && sample.CpuPercent >= 0 && sample.CpuPercent <= 100, "Real CPU reading must be a finite percentage.");
            Check(sample.MemoryTotal > 0 && sample.MemoryUsed >= 0 && sample.MemoryUsed <= sample.MemoryTotal, "Real physical memory readings are invalid.");
            Check(sample.MemoryPercent >= 0 && sample.MemoryPercent <= 100, "Real memory percentage is out of range.");
            Check(sample.ProcessCount > 0 && sample.Processes.Count > 0, "Real process enumeration returned no processes.");
            Check(sample.System != null && !string.IsNullOrEmpty(sample.System.MachineName), "Real machine details were not populated.");
            using (Process own = Process.GetCurrentProcess())
                Check(sample.Processes.Any(x => x.Id == own.Id), "The real process list does not include the QA runner.");
        }

        static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control nested in Descendants(child)) yield return nested;
            }
        }

        static void Settle(Form form)
        {
            form.PerformLayout();
            Application.DoEvents();
            form.Refresh();
            Application.DoEvents();
        }

        static void SaveScreenshot(Form form, string target)
        {
            using (Bitmap bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(target, ImageFormat.Png);
            }
            Check(new FileInfo(target).Length > 2048, "Screenshot is unexpectedly empty: " + target);
            Console.WriteLine("SHOT " + Path.GetFileName(target));
        }

        static void ValidateTree(Control parent, string path)
        {
            if (!parent.Visible) return;
            if (parent is DataGridView) return; // Grid scrollbars and editing hosts are framework internals.
            TableLayoutPanel table = parent as TableLayoutPanel;
            if (table != null) ValidateTable(table, path);
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible) continue;
                string childPath = path + "/" + child.GetType().Name + "[" + ShortText(child.Text) + "]";
                Check(child.Width > 0 && child.Height > 0, "Visible control has zero size: " + childPath);
                ScrollableControl scroll = parent as ScrollableControl;
                if (scroll == null || !scroll.AutoScroll)
                    Check(Within(child.Bounds, parent.ClientRectangle, 2), "Control extends outside parent: " + childPath + " bounds=" + child.Bounds + " parent=" + parent.ClientRectangle);
                if (child is MetricCard) Check(child.Width >= 140 && child.Height >= 110, "Metric card is too small to display its reading: " + childPath);
                if (child is TrendChart) Check(child.Width >= 180 && child.Height >= 170, "Trend chart is too small for axes and data: " + childPath);
                if (child is DataGridView) Check(child.Width >= 120 && child.Height >= 45, "Grid is too small to display a header and row: " + childPath);
                ValidateTree(child, childPath);
            }
        }

        static void ValidateTable(TableLayoutPanel table, string path)
        {
            int[] widths = table.GetColumnWidths();
            int[] heights = table.GetRowHeights();
            foreach (Control child in table.Controls)
            {
                if (!child.Visible) continue;
                TableLayoutPanelCellPosition position = table.GetPositionFromControl(child);
                if (position.Column < 0 || position.Row < 0) continue;
                int columnSpan = table.GetColumnSpan(child);
                int rowSpan = table.GetRowSpan(child);
                Check(position.Column + columnSpan <= widths.Length && position.Row + rowSpan <= heights.Length, "Table child is assigned outside the defined cells: " + path);
                int left = table.Padding.Left, top = table.Padding.Top;
                int width = 0, height = 0;
                for (int col = 0; col < position.Column; col++) left += widths[col];
                for (int row = 0; row < position.Row; row++) top += heights[row];
                for (int col = position.Column; col < position.Column + columnSpan; col++) width += widths[col];
                for (int row = position.Row; row < position.Row + rowSpan; row++) height += heights[row];
                Rectangle cell = new Rectangle(left, top, width, height);
                Check(Within(child.Bounds, cell, 2), "TableLayoutPanel child overflows its cell: " + path + "/" + child.GetType().Name + " bounds=" + child.Bounds + " cell=" + cell);
            }
        }

        static bool Within(Rectangle inner, Rectangle outer, int tolerance)
        {
            return inner.Left >= outer.Left - tolerance && inner.Top >= outer.Top - tolerance && inner.Right <= outer.Right + tolerance && inner.Bottom <= outer.Bottom + tolerance;
        }

        static string ShortText(string value)
        {
            value = (value ?? "").Replace('\r', ' ').Replace('\n', ' ');
            return value.Length > 24 ? value.Substring(0, 24) : value;
        }
    }
}
