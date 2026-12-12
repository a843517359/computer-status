using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace QingMonitor
{
    // Synthetic IO only. This test must not enumerate drives or run smartctl.
    internal static class DiskHealthChecks
    {
        const string Nvme = @"{""model_name"":""Fixture NVMe 2TB"",""serial_number"":""TESTONLY-987654321"",
            ""temperature"":{""current"":38},""smart_status"":{""passed"":true},
            ""nvme_smart_health_information_log"":{""percentage_used"":15,""data_units_written"":1,
            ""data_units_written_s"":""80000000"",""unsafe_shutdowns"":2,""media_errors"":0}}";
        const string Ata = @"{""model_name"":""Fixture SATA"",""serial_number"":""TESTONLY-ATA"",
            ""logical_block_size"":4096,""temperature"":{""current"":33},""smart_status"":{""passed"":true},
            ""ata_device_statistics"":{""pages"":[{""number"":1,""table"":[
              {""offset"":24,""flags"":{""valid"":true,""normalized"":false},""value"":12000000}]}]},
            ""ata_smart_attributes"":{""table"":[{""id"":5,""raw"":{""value"":10}},
            {""id"":197,""raw"":{""value"":2}},{""id"":198,""raw"":{""value"":0}},
            {""id"":174,""name"":""Unexpected_Power_Loss"",""raw"":{""value"":1}},
            {""id"":241,""name"":""Vendor_Specific"",""raw"":{""value"":2999999}}]}}";

        internal static void Run()
        {
            var nvme = SmartDiskReader.ParseDevice(Nvme, "/dev/nvme0", "nvme", 0);
            var ata = SmartDiskReader.ParseDevice(Ata, "/dev/sda", "ata", 0);
            Check(nvme.WrittenBytes == 80000000m * 512000 && nvme.EnduranceUsed == 15 && nvme.UnsafeShutdowns == 2 && nvme.MediaErrors == 0, "NVMe counters lost.");
            Check(ata.WrittenBytes == 12000000m * 4096 && ata.UnsafeShutdowns == 1 && ata.Pending == 2 && ata.Reallocated == 10 && ata.OfflineUncorrectable == 0,
                "ATA logical units or sector counters lost.");
            Check(!SmartDiskReader.ParseDevice(Ata.Replace("\"valid\":true", "\"valid\":false"), "/dev/sda", "ata", 0).WrittenBytes.HasValue, "Vendor attribute 241 or invalid sector count was trusted.");
            var map = Mapping();
            Check(DiskHealthMap.DeviceId(@"\\host\root\cimv2:Win32_DiskPartition.DeviceID=""Disk #2, Partition #1""") == "Disk #2, Partition #1", "Lost partition identity.");
            Check(map.Resolve(nvme).Index == 2 && map.Resolve(ata).Index == 0, "NVMe ordinal was confused with physical index.");
            map.Disks.Add(new DiskHealthMap.Physical { Index = 3, Serial = nvme.Serial });
            Check(map.Resolve(nvme) == null, "Ambiguous mapping.");
            var duplicate = Mapping().Capture(new SmartDiskReport { Devices = { nvme, nvme } }, DateTime.UtcNow);
            Check(duplicate.Drives.All(d => d.Key == null), "An ambiguous serial was used to join drives.");
            var log = new DiskHealthLog();
            DateTime end = new DateTime(2026, 11, 26, 16, 0, 0, DateTimeKind.Local).ToUniversalTime();
            var earlier = Capture(end.AddDays(-8));
            earlier.Volumes[0].Free += 20000000000;
            earlier.Drives[0].WrittenBytes -= 3000000000;
            log.Append(earlier);
            var baseline = Capture(end.AddDays(-3));
            baseline.Drives[0].WrittenBytes -= 2000000000;
            log.Append(baseline);
            var morning = Capture(end.AddHours(-4));
            morning.Drives[0].WrittenBytes -= 1000000000;
            morning.Drives[0].UnsafeShutdowns = null;
            log.Append(morning);
            var latest = Capture(end);
            latest.Drives[0].UnsafeShutdowns = 3;
            latest.Drives[1].Pending = 4;
            log.Append(latest);
            Check(latest.Drives[0].Change.Contains("异常断电") && latest.Drives[1].Change.Contains("C5"), "Change detection skipped a valid older reading.");
            var points = log.Series(latest.Drives[0], end);
            Check(DiskHealthLog.Writes(points, true).StartsWith(Theme.Bytes(1000000000)) &&
                DiskHealthLog.Writes(points, false).StartsWith(Theme.Bytes(2000000000)), "Incorrect comparison windows.");
            Check(log.Forecast(latest.Volumes[0], end).Contains("40 天"), "Same-volume forecast failed.");
            latest.Volumes[0].Key = "replacement";
            Check(log.Forecast(latest.Volumes[0], end).Contains("24"), "Forecast joined different volumes.");
            latest.Drives[0].WrittenBytes = 0;
            Check(DiskHealthLog.Writes(points, false).Contains("再次"), "Counter rollback subtracted unrelated data.");
            string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "synthetic-health", Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "test-health.json");
            int reads = 0;
            Func<SmartDiskReader> reader = () => new SmartDiskReader(delegate(string op, string name, string type)
            {
                if (op == "scan") return new SmartDiskReader.CommandResult { Output = @"{""devices"":[{""name"":""/dev/nvme0"",""type"":""nvme""}]}" };
                Check(op == "read", "Unexpected test command.");
                return new SmartDiskReader.CommandResult { Output = ++reads == 1 ? Nvme : Nvme.Replace("\"unsafe_shutdowns\":2", "\"unsafe_shutdowns\":4") };
            });
            using (var service = new DiskHealthService(path, reader, Mapping))
            {
                service.Tick();
                Check(reads == 0 && !service.Due(DateTime.UtcNow), "Daily checks should be opt-in.");
                Wait(service.SetDailyAsync(true));
                Check(service.Due(DateTime.UtcNow), "First daily check was not scheduled.");
                string alert = null;
                service.Alert += message => alert = message;
                Wait(service.RefreshAsync());
                Check(reads == 1 && !service.Due(DateTime.UtcNow.AddHours(23)) && service.Due(DateTime.UtcNow.AddHours(25)) && alert == null, "Daily check cadence or baseline alert failed.");
                Wait(service.RefreshAsync());
                Check(alert != null && alert.Contains("异常断电") && !File.ReadAllText(path).Contains("TESTONLY"), "Missing alert or leaked serial.");
            }
            using (var service = new DiskHealthService(path, reader, Mapping))
            {
                Check(service.Log.Daily && !service.Due(DateTime.UtcNow) && service.Log.Records.Count == 2 && service.Log.Records[0].Drives[0].WrittenBytes == nvme.WrittenBytes,
                    "History or last attempt was lost on reopening.");
                DateTime endUtc = DateTime.UtcNow;
                service.Log.Records[0].Utc = endUtc.AddDays(-6);
                service.Log.Records[1].Utc = endUtc.AddDays(-5);
                service.Log.Records[0].Volumes[0].Free += 16000000000L;
                service.Log.Records[1].Volumes[0].Free += 13000000000L;
                for (int i = 4; i >= 0; i--)
                {
                    var sample = Capture(i == 1 ? endUtc.AddMinutes(-30) : endUtc.AddDays(-i));
                    sample.Drives[0].Temperature += i;
                    sample.Drives[0].EnduranceUsed += 4 - i;
                    sample.Drives[0].WrittenBytes += 1000000000m * (5 - i);
                    sample.Drives[0].UnsafeShutdowns = 8 - i;
                    sample.Volumes[0].Free += i * 2000000000L;
                    service.Log.Append(sample);
                }
                using (var dialog = new DiskHealthDialog(service))
                {
                    dialog.Show();
                    dialog.Size = new Size(1100, 760);
                    Application.DoEvents();
                    var history = (DataGridView)dialog.Controls.Find("healthChanges", true).Single();
                    Check(history.Rows.Count == 7, "Trend grid is missing historical records.");
                    var tabs = (TabControl)history.Parent.Parent.Parent;
                    foreach (TabPage tab in tabs.TabPages)
                    {
                        tabs.SelectedTab = tab;
                        Application.DoEvents();
                        Save(dialog, folder, tabs.SelectedIndex.ToString());
                    }
                    dialog.Size = dialog.MinimumSize;
                    tabs.SelectedIndex = 1;
                    Application.DoEvents();
                    Save(dialog, folder, "narrow");
                    var dates = (ComboBox)dialog.Controls.Find("diskHealthDates", true).Single();
                    dates.SelectedIndex = dates.Items.Count - 1;
                    Check(history.Rows.Count == 1, "Viewing an older check included later data.");
                    dialog.Close();
                    Check(reads == 2, "Opening the trend viewer triggered a drive scan.");
                }
            }
        }

        static DiskHealthMap Mapping()
        {
            var map = new DiskHealthMap();
            map.Disks.Add(new DiskHealthMap.Physical { Index = 0, Model = "Fixture SATA", Serial = "TESTONLY-ATA" });
            map.Disks.Add(new DiskHealthMap.Physical { Index = 2, Model = "Fixture NVMe 2TB", Serial = "TESTONLY-987654321" });
            map.Volumes.Add(new HealthVolume { Key = "fixtureC", Letter = "C:", Disks = { 2 }, Free = 100000000000, Total = 1200000000000 });
            map.Volumes.Add(new HealthVolume { Key = "fixtureE", Letter = "E:", Disks = { 2 }, Free = 390000000000, Total = 800000000000 });
            map.Volumes.Add(new HealthVolume { Key = "fixtureF", Letter = "F:", Disks = { 0 }, Free = 400000000000, Total = 1000000000000 });
            return map;
        }

        static DiskHealthRecord Capture(DateTime utc)
        {
            return Mapping().Capture(new SmartDiskReport { Devices = {
                SmartDiskReader.ParseDevice(Nvme, "/dev/nvme0", "nvme", 0), SmartDiskReader.ParseDevice(Ata, "/dev/sda", "ata", 0)
            } }, utc);
        }

        static void Wait(Task task)
        {
            var time = Stopwatch.StartNew();
            while (!task.IsCompleted && time.ElapsedMilliseconds < 6000) { Application.DoEvents(); Thread.Sleep(5); }
            Check(task.IsCompleted, "Synthetic check timed out.");
            task.GetAwaiter().GetResult();
        }

        static void Save(Form dialog, string folder, string suffix)
        {
            using (var image = new Bitmap(dialog.Width, dialog.Height))
            {
                dialog.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(Path.Combine(folder, "health-" + suffix + ".png"), ImageFormat.Png);
            }
        }

        static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
    }
}
