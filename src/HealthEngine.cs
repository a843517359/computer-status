using System;
using System.Collections.Generic;
using System.Linq;

namespace QingMonitor
{
    public sealed class HealthEvent
    {
        public DateTime Time;
        public string Level, Message;
        internal int Priority;
        internal double Value;
    }

    public sealed class HealthEngine
    {
        sealed class Condition
        {
            public DateTime Since, Observed;
            public string Summary;
            public int Priority;
            public double Value;
            public bool Sustained;
        }

        readonly Dictionary<string, Condition> active = new Dictionary<string, Condition>();
        readonly Dictionary<string, double> lastAlert = new Dictionary<string, double>();
        readonly HashSet<string> unresolved = new HashSet<string>();
        readonly HashSet<string> observed = new HashSet<string>();
        DateTime lastSample;
        int maxGap;
        double cooldownClock;
        public readonly List<HealthEvent> Events = new List<HealthEvent>();
        internal readonly List<HealthEvent> Changes = new List<HealthEvent>();
        public string Summary { get; private set; }
        public bool HasAlarm { get; private set; }

        public List<HealthEvent> Update(Snapshot s, Settings settings)
        {
            maxGap = Math.Max(15, 2 * settings.IntervalSeconds);
            if (s.Time < lastSample || (s.Time - lastSample).TotalSeconds > maxGap) ResetPending();
            lastSample = s.Time;
            double now = s.System != null && s.System.UptimeSeconds > 0 ? s.System.UptimeSeconds : s.Time.Ticks / (double)TimeSpan.TicksPerSecond;
            if (now < cooldownClock) lastAlert.Clear();
            cooldownClock = now;
            Changes.Clear();
            observed.Clear();
            var fresh = new List<HealthEvent>();
            if (s.CpuAvailable)
                Check("cpu", "CPU 使用率", s.CpuPercent, settings.CpuThreshold, "%", s.Time, 10, 1, fresh);
            if (s.MemoryReadingAvailable)
                Check("memory", "内存占用", s.MemoryPercent, settings.MemoryThreshold, "%", s.Time, 10, 1, fresh);
            foreach (var disk in s.Disks)
                Check("disk:" + disk.Name, disk.Name + " 空间使用率", disk.UsedPercent, settings.DiskThreshold, "%", s.Time, 0, 2, fresh);
            foreach (var sensor in s.Sensors)
            {
                if (sensor == null || (sensor.Unit != "°C" && sensor.Type != "Temperature") || sensor.Value <= 0) continue;
                DateTime reading = sensor.ObservedAt ?? s.Time;
                if (reading > s.Time || (s.Time - reading).TotalSeconds > maxGap) continue;
                string key = "temperature:" + sensor.Source + ":" + sensor.Hardware + ":" + sensor.Name;
                string model = SensorClassification.IsTemperature(sensor, true) ? GpuSelection.Model(sensor.Hardware) : null;
                Check(key, TemperatureLabel(sensor), sensor.Value, 90, "°C", reading, 10, 3, fresh, model);
            }
            // A gap interrupts the sustained interval. Only a valid low reading proves recovery.
            foreach (string missing in active.Keys.Where(key => !observed.Contains(key)).ToArray())
                active.Remove(missing);
            Condition top = active.Values.OrderByDescending(x => x.Sustained)
                .ThenByDescending(x => x.Priority).ThenByDescending(x => x.Value).FirstOrDefault();
            HasAlarm = top != null && top.Sustained;
            Summary = top == null ? null : top.Summary;
            if (top == null && unresolved.Count != 0) Summary = "告警后读数中断，等待确认";
            if (HasAlarm && top.Observed > top.Since)
                Summary += " · 已持续 " + Theme.Duration((top.Observed - top.Since).TotalSeconds);
            Events.InsertRange(0, Changes);
            if (Events.Count > 100) Events.RemoveRange(100, Events.Count - 100);
            return fresh.OrderByDescending(x => x.Priority).ThenByDescending(x => x.Value).ToList();
        }

        static string TemperatureLabel(SensorSample sensor)
        {
            string name = sensor.Name ?? "";
            if (SensorClassification.IsTemperature(sensor, false))
            {
                if (name.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0) return "CPU 封装";
                return name.StartsWith("CPU", StringComparison.OrdinalIgnoreCase) ? name : "CPU " + name;
            }
            if (SensorClassification.IsTemperature(sensor, true))
                return name.StartsWith("GPU", StringComparison.OrdinalIgnoreCase) ? name : "GPU " + name;
            return name;
        }

        void Check(string key, string label, double value, double threshold, string unit,
                   DateTime time, int sustainSeconds, int priority, List<HealthEvent> fresh, string device = null)
        {
            if (!PaintUtil.IsFinite(value) || !observed.Add(key)) return;
            string suffix = String.IsNullOrEmpty(device) ? "" : " · " + device;
            if (value < threshold)
            {
                active.Remove(key);
                if (unresolved.Remove(key))
                    Changes.Add(new HealthEvent { Time = time, Level = "恢复", Message = label + " " + value.ToString("0.#") + unit + suffix });
                return;
            }
            Condition item;
            if (!active.TryGetValue(key, out item) || time < item.Observed || (time - item.Observed).TotalSeconds > maxGap)
            {
                item = new Condition { Since = time, Priority = priority };
                active[key] = item;
            }
            if (unit == "°C" && item.Summary != null && time == item.Observed) return;
            item.Observed = time;
            item.Value = value;
            item.Summary = label + " " + value.ToString("0.#") + unit;
            item.Sustained = (time - item.Since).TotalSeconds >= sustainSeconds;
            if (!item.Sustained) return;

            var alert = new HealthEvent { Time = time, Level = "告警", Priority = priority, Value = value,
                Message = item.Summary + "（阈值 " + threshold + unit + "）" + suffix };
            if (unresolved.Add(key)) Changes.Add(alert);
            // Notification throttling never suppresses history or the active dashboard state.
            double previousAlert;
            if (lastAlert.TryGetValue(key, out previousAlert) && cooldownClock - previousAlert < 300) return;
            lastAlert[key] = cooldownClock;
            fresh.Add(alert);
        }

        public void ResetPending()
        {
            active.Clear();
            Summary = null;
            HasAlarm = false;
        }
    }
}
