using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    // Only the values needed for comparisons are saved. No SMART report, raw
    // command messages, clear-text serial, file names or volume labels.
    internal sealed class HealthDrive
    {
        public string Key, Device, Model, Status, Change;
        public bool Warning;
        public bool? Passed;
        public int? PhysicalIndex;
        public double? Temperature, EnduranceUsed;
        public decimal? WrittenBytes, Reallocated, Pending, OfflineUncorrectable, UnsafeShutdowns, MediaErrors;
        [ScriptIgnore] public string Detail;
    }

    internal sealed class HealthVolume
    {
        public string Key, Letter;
        public long Total, Free;
        public List<int> Disks = new List<int>();
    }

    internal sealed class DiskHealthRecord
    {
        public DateTime Utc;
        public string Note;
        public List<HealthDrive> Drives = new List<HealthDrive>();
        public List<HealthVolume> Volumes = new List<HealthVolume>();
        public override string ToString() { return Utc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss"); }
    }

    internal sealed class HealthDrivePoint
    {
        public DateTime Utc;
        public HealthDrive Drive;
    }

    internal sealed class DiskHealthLog
    {
        public bool Daily;
        public List<DiskHealthRecord> Records = new List<DiskHealthRecord>();

        // Do not derive an average or invent a midnight reading. Show the actual
        // interval between counters and restart after a counter reset.
        internal static string Writes(List<HealthDrivePoint> points, bool today)
        {
            var end = points.LastOrDefault();
            if (end == null || end.Drive.WrittenBytes == null) return "—";
            DateTime from = today ? end.Utc.ToLocalTime().Date.ToUniversalTime() : end.Utc.AddDays(-7);
            var start = end;
            for (int i = points.Count - 2; i >= 0; i--)
            {
                var older = points[i];
                if (older.Utc < from) break;
                if (older.Drive.WrittenBytes == null) continue;
                if (older.Drive.WrittenBytes > start.Drive.WrittenBytes) break;
                start = older;
            }
            if (start.Utc == end.Utc) return "需再次检查";
            string format = today ? "HH:mm" : "MM-dd HH:mm";
            return Theme.Bytes((double)(end.Drive.WrittenBytes.Value - start.Drive.WrittenBytes.Value)) +
                "  (" + start.Utc.ToLocalTime().ToString(format) + " – " + end.Utc.ToLocalTime().ToString(format) + ")";
        }

        internal string Forecast(HealthVolume volume, DateTime end)
        {
            if (String.IsNullOrEmpty(volume.Key)) return "卷身份未知";
            if (volume.Free == 0) return "已满";
            foreach (var record in Records.Where(r => r.Utc >= end.AddDays(-14) && r.Utc <= end.AddDays(-1)))
            {
                var previous = record.Volumes.Where(v => v.Key == volume.Key && v.Total == volume.Total).ToList();
                if (previous.Count != 1) continue;
                double days = (end - record.Utc).TotalDays;
                double daily = (previous[0].Free - volume.Free) / days;
                if (daily <= 0) return "剩余空间未净减少";
                double left = volume.Free / daily;
                return (left < 1 ? "不足 1 天" : left > 3650 ? "超过 10 年" : "约 " + Math.Ceiling(left) + " 天") +
                    "  ·  日均减少 " + Theme.Bytes(daily);
            }
            return "需间隔 24 小时以上的记录";
        }

        internal List<HealthDrivePoint> Series(HealthDrive drive, DateTime end)
        {
            if (drive == null || String.IsNullOrEmpty(drive.Key)) return new List<HealthDrivePoint>();
            return (from record in Records where record.Utc <= end
                    from disk in record.Drives where disk.Key == drive.Key
                    select new HealthDrivePoint { Utc = record.Utc, Drive = disk }).ToList();
        }

        internal void Append(DiskHealthRecord record)
        {
            foreach (var drive in record.Drives)
            {
                var history = Series(drive, record.Utc).Select(p => p.Drive).Reverse().ToList();
                var changes = new List<string>();
                Increased(changes, "重映射 05", drive.Reallocated, history.Select(d => d.Reallocated));
                Increased(changes, "待定 C5", drive.Pending, history.Select(d => d.Pending));
                Increased(changes, "不可恢复 C6", drive.OfflineUncorrectable, history.Select(d => d.OfflineUncorrectable));
                Increased(changes, "介质错误", drive.MediaErrors, history.Select(d => d.MediaErrors));
                Increased(changes, "异常断电", drive.UnsafeShutdowns, history.Select(d => d.UnsafeShutdowns));
                if (drive.Passed == false && history.Select(d => d.Passed).FirstOrDefault(x => x.HasValue) != false)
                    changes.Add("健康检查报告故障");
                else if (drive.Warning && (history.Count == 0 || !history[0].Warning))
                    changes.Add("健康或历史记录需核查");
                if (drive.EnduranceUsed >= 100 && !(history.Select(d => d.EnduranceUsed).FirstOrDefault(x => x.HasValue) >= 100))
                    changes.Add("额定耐久度已用尽");
                drive.Change = String.Join("，", changes);
            }
            Records.RemoveAll(r => r.Utc < record.Utc.AddDays(-90));
            Records.Add(record);
            Records.Sort((a, b) => a.Utc.CompareTo(b.Utc));
            int count = Records.Sum(r => Math.Max(1, r.Drives.Count));
            while (count > 4096 && Records.Count > 1)
            {
                count -= Math.Max(1, Records[0].Drives.Count);
                Records.RemoveAt(0);
            }
        }

        static void Increased(List<string> changes, string label, decimal? current, IEnumerable<decimal?> values)
        {
            decimal? previous = values.FirstOrDefault(n => n.HasValue);
            if (current > previous) changes.Add(label + " " + previous + " → " + current);
        }
    }

    internal sealed class DiskHealthMap
    {
        internal sealed class Physical
        {
            internal int Index;
            internal string Model, Serial;
        }
        internal readonly List<Physical> Disks = new List<Physical>();
        internal readonly List<HealthVolume> Volumes = new List<HealthVolume>();
        internal string Error;

        internal static DiskHealthMap Read()
        {
            var map = new DiskHealthMap();
            try
            {
                Query("SELECT Index, Model, SerialNumber FROM Win32_DiskDrive", delegate(ManagementObject item)
                {
                    if (item["Index"] == null) return;
                    map.Disks.Add(new Physical { Index = Convert.ToInt32(item["Index"]), Model = Convert.ToString(item["Model"]),
                        Serial = Convert.ToString(item["SerialNumber"]) });
                });
                var partitions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Query("SELECT DeviceID, DiskIndex FROM Win32_DiskPartition", delegate(ManagementObject item)
                {
                    if (item["DiskIndex"] != null) partitions[Convert.ToString(item["DeviceID"])] = Convert.ToInt32(item["DiskIndex"]);
                });
                Query("SELECT DeviceID, Size, FreeSpace, VolumeSerialNumber FROM Win32_LogicalDisk WHERE DriveType=3 OR DriveType=2", delegate(ManagementObject item)
                {
                    if (item["Size"] == null || item["FreeSpace"] == null) return;
                    string letter = Convert.ToString(item["DeviceID"]);
                    long size = Convert.ToInt64(item["Size"]), free = Convert.ToInt64(item["FreeSpace"]);
                    if (size <= 0 || free < 0 || free > size || !Regex.IsMatch(letter, @"^[A-Za-z]:$")) return;
                    string serial = CleanSerial(Convert.ToString(item["VolumeSerialNumber"]));
                    map.Volumes.Add(new HealthVolume { Letter = letter, Total = size, Free = free,
                        Key = serial == "" ? null : Hash("volume\n" + serial) });
                });
                Query("SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition", delegate(ManagementObject item)
                {
                    int index;
                    if (!partitions.TryGetValue(DeviceId(item["Antecedent"]), out index)) return;
                    string letter = DeviceId(item["Dependent"]);
                    foreach (var volume in map.Volumes.Where(v => v.Letter == letter && !v.Disks.Contains(index))) volume.Disks.Add(index);
                });
                foreach (var group in map.Volumes.Where(v => v.Key != null).GroupBy(v => v.Key).Where(g => g.Count() > 1))
                    foreach (var volume in group) volume.Key = null;
            }
            catch (Exception) { map.Error = "Windows 卷映射不可用或不完整。"; }
            return map;
        }

        static void Query(string query, Action<ManagementObject> action)
        {
            using (var search = new ManagementObjectSearcher("root\\cimv2", query))
            {
                search.Options.Timeout = TimeSpan.FromSeconds(5);
                using (var objects = search.Get())
                    foreach (ManagementObject item in objects)
                        using (item) action(item);
            }
        }

        internal static string DeviceId(object path)
        {
            return Regex.Match(Convert.ToString(path), @"\bDeviceID=""([^""]+)""", RegexOptions.IgnoreCase).Groups[1].Value;
        }

        static string CleanSerial(string serial)
        {
            string s = Regex.Replace(serial ?? "", @"\s+", "").ToUpperInvariant();
            return s.Length < 3 || Regex.IsMatch(s, @"^(0+|F+|UNKNOWN|N/A|NONE|DEFAULTSTRING|NOSERIALNUMBER|TOBEFILLEDBYO\.E\.M\.)$") ? "" : s;
        }

        static string Hash(string raw)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(raw))).Replace("-", "");
        }

        // smartmontools 7.5 os_win32.cpp maps sd[a-z]+ to PhysicalDriveN.
        // nvmeN is instead the nth NVMe device and must not be used as N.
        internal Physical Resolve(SmartDiskDevice disk)
        {
            string serial = CleanSerial(disk.Serial);
            var matches = serial == "" ? new List<Physical>() : Disks.Where(d => CleanSerial(d.Serial) == serial).ToList();
            var sd = Regex.Match(disk.Name ?? "", "^/dev/sd([a-z]{1,2})$");
            if (!sd.Success) return matches.Count == 1 ? matches[0] : null;
            int number = 0;
            foreach (char letter in sd.Groups[1].Value) number = number * 26 + letter - 'a' + 1;
            var byIndex = Disks.FirstOrDefault(d => d.Index == number - 1);
            if (byIndex == null || (matches.Count > 0 && !matches.Contains(byIndex))) return null;
            if (matches.Count == 0 && serial != "" && CleanSerial(byIndex.Serial) != "" &&
                !String.Equals((byIndex.Model ?? "").Trim(), (disk.Model ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return null;
            return byIndex;
        }

        internal DiskHealthRecord Capture(SmartDiskReport report, DateTime utc)
        {
            var record = new DiskHealthRecord { Utc = utc, Volumes = Volumes };
            foreach (var disk in report.Devices)
            {
                var physical = Resolve(disk);
                string serial = CleanSerial(disk.Serial);
                bool usable = disk.ReadSucceeded && !String.IsNullOrWhiteSpace(disk.Model) && serial != "";
                record.Drives.Add(new HealthDrive {
                    Key = usable ? Hash(disk.Model.Trim().ToUpperInvariant() + "\n" + serial) : null,
                    Device = disk.Name, Model = String.IsNullOrWhiteSpace(disk.Model) ? (physical == null ? "" : physical.Model) : disk.Model,
                    PhysicalIndex = physical == null ? (int?)null : physical.Index,
                    Temperature = disk.TemperatureC, EnduranceUsed = disk.EnduranceUsed, WrittenBytes = disk.WrittenBytes,
                    UnsafeShutdowns = disk.UnsafeShutdowns, MediaErrors = disk.MediaErrors, Reallocated = disk.Reallocated,
                    Pending = disk.Pending, OfflineUncorrectable = disk.OfflineUncorrectable, Passed = disk.Passed,
                    Warning = disk.Warning,
                    Status = disk.ReadSucceeded ? disk.Status : disk.Status == "休眠中，已跳过读取" ? disk.Status : "未取得健康数据",
                    Detail = disk.ReadSucceeded ? "" : String.Join(" ", disk.Messages.Take(2))
                });
            }
            foreach (var group in record.Drives.Where(d => d.Key != null).GroupBy(d => d.Key).Where(g => g.Count() > 1))
                foreach (var d in group) d.Key = null;
            record.Note = "发现 " + record.Drives.Count + " 块硬盘，读到 " + report.Devices.Count(d => d.ReadSucceeded) + " 块的健康数据。";
            if (!String.IsNullOrEmpty(Error)) record.Note += " " + Error;
            return record;
        }
    }
}
