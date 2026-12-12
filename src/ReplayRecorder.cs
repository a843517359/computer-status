using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace QingMonitor
{
    // Retain small immutable samples, never the full process list, addresses or command lines.
    internal sealed class ReplayPoint
    {
        public DateTime Time;
        public double? Cpu, Memory, Gpu, Read, Write, Down, Up, MaxActive;
        public string BusyDrive;
        public bool HighCpu, HighMemory;
        public string CpuTemp, GpuTemp;
        public string[][] TopCpu, TopMemory, Volumes;

        internal static ReplayPoint From(Snapshot s, Settings settings)
        {
            DiskSample busiest = null;
            foreach (DiskSample disk in s.Disks)
                if (disk != null && disk.ActivePercent.HasValue && (busiest == null || disk.ActivePercent > busiest.ActivePercent)) busiest = disk;
            return new ReplayPoint {
                Time = s.Time, Cpu = Valid(s.CpuPercent, s.CpuAvailable), Memory = Valid(s.MemoryPercent, s.MemoryReadingAvailable),
                HighCpu = s.CpuAvailable && s.CpuPercent >= settings.CpuThreshold,
                HighMemory = s.MemoryReadingAvailable && s.MemoryPercent >= settings.MemoryThreshold,
                MaxActive = busiest == null ? null : busiest.ActivePercent,
                BusyDrive = busiest == null ? null : busiest.Name,
                Gpu = Valid(s.GpuPercent.GetValueOrDefault(), s.GpuPercent.HasValue),
                Read = Valid(s.DiskReadBytes, s.DiskReadAvailable), Write = Valid(s.DiskWriteBytes, s.DiskWriteAvailable),
                Down = Valid(s.NetworkReceiveBytes, s.NetworkReceiveAvailable), Up = Valid(s.NetworkSendBytes, s.NetworkSendAvailable),
                CpuTemp = OverlayMetrics.Value("cpuTemp", s, settings), GpuTemp = OverlayMetrics.Value("gpuTemp", s, settings),
                TopCpu = Top(s, "cpu"), TopMemory = Top(s, "memory"),
                Volumes = s.Disks.Where(d => d != null).OrderByDescending(d => d.ReadBytesPerSecond.GetValueOrDefault() + d.WriteBytesPerSecond.GetValueOrDefault())
                    .Take(26).Select(d => new[] { d.Name, Theme.VolumeRate(d, false), Theme.VolumeRate(d, true), Theme.Percent(d.ActivePercent ?? double.NaN) }).ToArray()
            };
        }

        static double? Valid(double value, bool available)
        { return available && PaintUtil.IsFinite(value) && value >= 0 ? value : (double?)null; }

        static string[][] Top(Snapshot s, string sort)
        {
            return ProcessRanking.Select(s, sort, 5).Select(p => new[] {
                p.Name, p.Id.ToString(), ProcessRanking.CpuText(p), ProcessRanking.MemoryText(p)
            }).ToArray();
        }
    }

    internal sealed class ReplayClip
    {
        public string Title;
        public DateTime At;
        public List<ReplayPoint> Frames = new List<ReplayPoint>();
        internal bool Recording;
        public override string ToString() { return At.ToString("MM-dd HH:mm:ss") + "   " + Title; }
    }

    internal sealed class ReplayRecorder
    {
        const int MaxClips = 20, MaxFrames = 120;
        const string FileName = "replays.json";
        internal readonly List<ReplayPoint> Recent = new List<ReplayPoint>();
        internal readonly List<ReplayClip> Clips = new List<ReplayClip>();
        internal bool Changed;
        bool highCpu, highMemory, highDisk;
        DateTime lastPeak;

        internal void Sample(Snapshot snapshot, Settings settings, IEnumerable<HealthEvent> changes)
        {
            ReplayPoint point = ReplayPoint.From(snapshot, settings);
            if (Recent.Count > 0)
            {
                double gap = (point.Time - Recent.Last().Time).TotalSeconds;
                if (snapshot.CpuWarmingUp || gap < 0 || gap > Math.Max(15, settings.IntervalSeconds * 2)) Break();
            }
            Recent.Add(point);
            Recent.RemoveAll(x => (point.Time - x.Time).TotalMinutes > 10);
            if (Recent.Count > 600) Recent.RemoveAt(0);
            if (Clips.RemoveAll(c => c.At.Date < point.Time.Date.AddDays(-6)) > 0) Changed = true;
            foreach (ReplayClip clip in Clips)
            {
                if (!clip.Recording) continue;
                double elapsed = (point.Time - clip.At).TotalSeconds;
                if (elapsed <= 30) clip.Frames.Add(point);
                if (elapsed >= 30 || clip.Frames.Count >= MaxFrames)
                { clip.Recording = false; Changed = true; }
            }

            var alerts = changes.Where(x => x.Level == "告警").Select(x => x.Message).ToArray();
            bool cpu = point.HighCpu && point.Cpu.HasValue, memory = point.HighMemory && point.Memory.HasValue;
            var prior = Recent.Count >= 2 ? Recent[Recent.Count - 2] : null;
            bool disk = point.MaxActive >= 95 && prior != null && prior.MaxActive >= 95 && point.BusyDrive == prior.BusyDrive;
            bool spike = (cpu && !highCpu || memory && !highMemory || disk && !highDisk) && (point.Time - lastPeak).TotalSeconds >= 60;
            if (alerts.Length > 0)
            {
                string title = String.Join(" · ", alerts);
                var peak = Clips.FirstOrDefault(c => c.Recording && (point.Time - c.At).TotalSeconds <= 15 &&
                    ((c.Title.StartsWith("负载峰值 · CPU") && alerts.Any(a => a.StartsWith("CPU 使用率"))) ||
                     (c.Title.StartsWith("负载峰值 · 内存") && alerts.Any(a => a.StartsWith("内存占用")))));
                if (peak == null) Mark(title);
                else { peak.Title = title; Changed = true; }
            }
            else if (spike)
            {
                Mark("负载峰值 · " + (cpu && !highCpu ? "CPU " + Theme.Percent(point.Cpu.Value) :
                    memory && !highMemory ? "内存 " + Theme.Percent(point.Memory.Value) : point.BusyDrive + " 活动率 " + Theme.Percent(point.MaxActive.Value)));
                lastPeak = point.Time;
            }
            highCpu = cpu; highMemory = memory; highDisk = disk;
        }

        internal ReplayClip Mark(string title)
        {
            if (Recent.Count == 0) return null;
            DateTime at = Recent.Last().Time;
            if (Clips.Count > 0 && Clips[0].At == at && Clips[0].Title == title) return Clips[0];
            var clip = new ReplayClip { At = at, Title = title, Recording = true };
            clip.Frames.AddRange(Recent.Where(p => (at - p.Time).TotalSeconds <= 60));
            if (clip.Frames.Count > MaxFrames / 2) clip.Frames.RemoveRange(0, clip.Frames.Count - MaxFrames / 2);
            Clips.Insert(0, clip);
            if (Clips.Count > MaxClips) Clips.RemoveAt(Clips.Count - 1);
            Changed = true;
            return clip;
        }

        // Report the observed interval around the selected reading. Never infer
        // a cause, or turn an isolated peak into a sustained overload.
        internal static string Insight(IList<ReplayPoint> frames, int index, bool memory)
        {
            if (index < 0 || index >= frames.Count) return "";
            ReplayPoint point = frames[index];
            Func<ReplayPoint, bool> high = p => memory ? p.HighMemory : p.HighCpu;
            if (!high(point) && (memory ? point.HighCpu : point.HighMemory)) return Insight(frames, index, !memory);
            if (!high(point) && point.MaxActive >= 95)
                return point.BusyDrive + " 活动率 " + Theme.Percent(point.MaxActive.Value) + "   ·   如仍在持续，可从“磁盘与存储”查看当前读写程序。";
            if (!high(point)) return "点击曲线查看当时的进程与磁盘。片段保留标记前 60 秒和后 30 秒内的采样。";
            int start = index, end = index;
            while (start > 0 && high(frames[start - 1])) start--;
            while (end + 1 < frames.Count && high(frames[end + 1])) end++;
            string span = end == start ? "单次达到阈值" : "达到阈值至少 " + Theme.Duration((frames[end].Time - frames[start].Time).TotalSeconds);
            string first = (memory ? "内存" : "CPU") + " " + span;
            string[][] entries = memory ? point.TopMemory : point.TopCpu;
            if (entries == null || entries.Length == 0 || entries[0] == null || entries[0].Length < 4) return first;
            return first + "   ·   同时占用最高的进程为 " + entries[0][0] + "  " + entries[0][memory ? 3 : 2];
        }

        internal void StopClips()
        {
            foreach (ReplayClip clip in Clips.Where(c => c.Recording)) { clip.Recording = false; Changed = true; }
        }

        internal void Break()
        {
            StopClips();
            Recent.Clear(); highCpu = highMemory = highDisk = false; lastPeak = DateTime.MinValue;
        }

        static JavaScriptSerializer Serializer()
        { return new JavaScriptSerializer { MaxJsonLength = 12 * 1024 * 1024 }; }

        internal void Load(string folder)
        {
            try
            {
                var file = new FileInfo(Path.Combine(folder, FileName));
                if (!file.Exists || file.Length > 16 * 1024 * 1024) return;
                var stored = Serializer().Deserialize<List<ReplayClip>>(File.ReadAllText(file.FullName));
                if (stored == null) return;
                foreach (var clip in stored.Take(MaxClips))
                {
                    if (clip == null || String.IsNullOrWhiteSpace(clip.Title) || clip.Frames == null ||
                        clip.Frames.Count == 0 || clip.Frames.Count > MaxFrames || clip.Frames.Any(p => p == null)) continue;
                    clip.At = clip.At.ToLocalTime();
                    if (clip.At.Date < DateTime.Today.AddDays(-6)) { Changed = true; continue; }
                    foreach (var frame in clip.Frames) frame.Time = frame.Time.ToLocalTime();
                    if (Clips.Count < MaxClips && !Clips.Any(c => c.At == clip.At && c.Title == clip.Title)) Clips.Add(clip);
                }
            }
            catch (Exception ex) { AppPaths.Log(ex); }
        }

        // Copy the lists on the UI thread. Serialization and disk writes run
        // with history recording, so a new sample cannot mutate a saved clip.
        internal Action SaveWork(string folder)
        {
            if (!Changed) return null;
            Changed = false;
            var frozen = Clips.Select(c => new ReplayClip { Title = c.Title, At = c.At, Frames = c.Frames.ToList() }).ToList();
            return delegate {
                Directory.CreateDirectory(folder);
                string target = Path.Combine(folder, FileName), temp = target + ".tmp";
                File.WriteAllText(temp, Serializer().Serialize(frozen), new UTF8Encoding(false));
                if (File.Exists(target)) File.Replace(temp, target, null); else File.Move(temp, target);
            };
        }
    }
}
