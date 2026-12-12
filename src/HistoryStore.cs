using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace QingMonitor
{
    public sealed class HistoryStore
    {
        readonly string directory;
        readonly Func<long> clock;
        long? lastWritten;
        DateTime lastCleanup = DateTime.MinValue;
        MinuteSummary minute;
        const string MetricHeader = "from,to,cpu_samples,cpu_avg_percent,cpu_peak_percent,cpu_max_c,gpu_max_c";
        const string AlertHeader = "time,state,message";

        sealed class MinuteSummary
        {
            internal DateTime First, Last;
            internal int Count;
            internal double Total, Peak;
            internal double? CpuTemperature, GpuTemperature;

            internal bool Contains(DateTime time)
            {
                return First.Ticks / TimeSpan.TicksPerMinute == time.Ticks / TimeSpan.TicksPerMinute;
            }

            internal void AddTemperatures(Snapshot sample)
            {
                foreach (var sensor in sample.Sensors)
                {
                    if (sensor == null) continue;
                    DateTime reading = sensor.ObservedAt ?? sample.Time;
                    if (reading > sample.Time || !Contains(reading) || (sample.Time - reading).TotalSeconds > 25) continue;
                    if (SensorClassification.IsTemperature(sensor, false))
                        CpuTemperature = Math.Max(CpuTemperature.GetValueOrDefault(), sensor.Value);
                    else if (SensorClassification.IsTemperature(sensor, true))
                        GpuTemperature = Math.Max(GpuTemperature.GetValueOrDefault(), sensor.Value);
                }
            }

            static string Number(double? value)
            {
                return value.HasValue ? value.Value.ToString("F2", CultureInfo.InvariantCulture) : "";
            }

            internal string Row()
            {
                return String.Join(",", First.ToString("o"), Last.ToString("o"), Count.ToString(CultureInfo.InvariantCulture),
                    Count > 0 ? Number(Total / Count) : "", Count > 0 ? Number(Peak) : "",
                    Number(CpuTemperature), Number(GpuTemperature));
            }
        }

        public HistoryStore() : this(AppPaths.Data, Stopwatch.GetTimestamp) { }
        internal HistoryStore(string directory, Func<long> clock) { this.directory = directory; this.clock = clock; }

        internal void Record(Snapshot s, IEnumerable<HealthEvent> changes)
        {
            if (minute != null && (!minute.Contains(s.Time) || s.Time < minute.Last))
            {
                // A sensor read just before the minute boundary may arrive on the next UI tick.
                if (!minute.Contains(s.Time)) minute.AddTemperatures(s);
                Flush();
            }
            if (minute == null) minute = new MinuteSummary { First = s.Time };
            minute.Last = s.Time;
            if (s.CpuAvailable && PaintUtil.IsFinite(s.CpuPercent))
            {
                minute.Total += s.CpuPercent;
                minute.Peak = Math.Max(minute.Peak, s.CpuPercent);
                minute.Count++;
            }
            minute.AddTemperatures(s);
            foreach (HealthEvent change in changes)
            {
                string message = change.Message.Replace("\r", " ").Replace("\n", " ").Replace("\"", "\"\"");
                Append("alerts", change.Time, AlertHeader, change.Time.ToString("o") + "," + change.Level + ",\"" + message + "\"");
            }
            Write(s);
        }

        internal void Flush()
        {
            if (minute == null) return;
            Append("metrics", minute.First, MetricHeader, minute.Row());
            minute = null;
        }

        void Append(string category, DateTime time, string header, string row)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, category + "-" + time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");
            using (var output = new StreamWriter(path, true, new UTF8Encoding(true)))
            {
                if (output.BaseStream.Length == 0) output.WriteLine(header);
                output.WriteLine(row);
            }
        }

        public void Write(Snapshot s)
        {
            long now = clock();
            if (lastWritten.HasValue && now - lastWritten.Value < 60L * Stopwatch.Frequency) return;
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, "history-" + s.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv");
            if (!File.Exists(file)) File.WriteAllText(file, "time,cpu_percent,memory_percent,memory_used_bytes,disk_read_bytes_s,disk_write_bytes_s,download_bytes_s,upload_bytes_s,gpu_percent\r\n", new UTF8Encoding(true));
            File.AppendAllText(file, CsvRow(s), Encoding.UTF8);
            lastWritten = now;
            if (lastCleanup.Date == s.Time.Date) return;
            foreach (string prefix in new[] { "history-", "metrics-", "alerts-" })
            {
                foreach (string item in Directory.GetFiles(directory, prefix + "????-??-??.csv"))
                {
                    DateTime date;
                    string suffix = Path.GetFileNameWithoutExtension(item).Substring(prefix.Length);
                    if (DateTime.TryParseExact(suffix, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) &&
                        date.Date < s.Time.Date.AddDays(-6)) File.Delete(item);
                }
            }
            lastCleanup = s.Time;
        }
        public static string CsvRow(Snapshot s)
        {
            var c = CultureInfo.InvariantCulture;
            return string.Join(",", new[] {
                s.Time.ToString("o"), s.CpuAvailable ? s.CpuPercent.ToString("F2", c) : "",
                s.MemoryReadingAvailable ? s.MemoryPercent.ToString("F2", c) : "", s.MemoryReadingAvailable ? s.MemoryUsed.ToString(c) : "",
                s.DiskReadAvailable ? s.DiskReadBytes.ToString("F0", c) : "", s.DiskWriteAvailable ? s.DiskWriteBytes.ToString("F0", c) : "",
                s.NetworkReceiveAvailable ? s.NetworkReceiveBytes.ToString("F0", c) : "", s.NetworkSendAvailable ? s.NetworkSendBytes.ToString("F0", c) : "",
                s.GpuPercent.HasValue ? s.GpuPercent.Value.ToString("F2", c) : ""
            }) + "\r\n";
        }
    }
}
