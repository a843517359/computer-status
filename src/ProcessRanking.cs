using System;
using System.Collections.Generic;
using System.Linq;

namespace QingMonitor
{
    /// <summary>Ranks the current sampled process records without collecting more data.</summary>
    public static class ProcessRanking
    {
        internal static string CpuText(ProcessSample p)
        { return HasCpu(p) ? (p.PartialCpu ? "≥" : "") + Theme.Percent(p.CpuPercent) : "—"; }
        internal static string MemoryText(ProcessSample p)
        { return HasMemory(p) ? (p.PartialMemory ? "≥" : "") + Theme.Bytes(p.MemoryBytes) : "—"; }

        internal static List<ProcessSample> Select(Snapshot snapshot, string sort, int count, bool byApp)
        {
            if (!byApp || snapshot == null || snapshot.Processes == null) return Select(snapshot, sort, count);
            bool memory = sort == "memory";
            return Groups(snapshot.Processes).Where(p => memory ? HasMemory(p) : HasCpu(p))
                .OrderByDescending(p => memory ? MemoryOrMissing(p) : CpuOrMissing(p))
                .ThenByDescending(p => memory ? CpuOrMissing(p) : MemoryOrMissing(p))
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(Math.Max(1, Math.Min(5, count))).ToList();
        }

        // Group by the image name already sampled by Windows. Do not open
        // hundreds of process handles just to read executable paths.
        internal static IEnumerable<ProcessSample> Groups(IEnumerable<ProcessSample> processes)
        {
            var groups = new Dictionary<string, ProcessSample>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in processes)
            {
                if (p == null || p.Id <= 0 || String.IsNullOrWhiteSpace(p.Name)) continue;
                ProcessSample row;
                if (!groups.TryGetValue(p.Name, out row))
                {
                    row = new ProcessSample { Name = p.Name, ThreadsAvailable = true };
                    groups.Add(p.Name, row);
                }
                row.GroupSize++;
                if (HasCpu(p)) { row.CpuAvailable = true; row.CpuPercent = Math.Min(100, row.CpuPercent + p.CpuPercent); }
                else row.PartialCpu = true;
                if (HasMemory(p) && p.MemoryBytes <= long.MaxValue - row.MemoryBytes)
                { row.MemoryAvailable = true; row.MemoryBytes += p.MemoryBytes; }
                else row.PartialMemory = true;
                if (p.ThreadsAvailable && p.Threads >= 0 && p.Threads <= int.MaxValue - row.Threads) row.Threads += p.Threads;
                else row.ThreadsAvailable = false;
            }
            return groups.Values;
        }

        public static List<ProcessSample> Select(Snapshot snapshot, string sort, int count)
        {
            List<ProcessSample> selected = new List<ProcessSample>();
            if (snapshot == null || snapshot.Processes == null) return selected;

            bool byMemory = string.Equals(sort, "memory", StringComparison.OrdinalIgnoreCase);
            count = Math.Max(1, Math.Min(5, count));
            foreach (ProcessSample process in snapshot.Processes)
            {
                if (process == null || process.Id <= 0 || string.IsNullOrWhiteSpace(process.Name)) continue;
                if (!(byMemory ? HasMemory(process) : HasCpu(process))) continue;
                int position = selected.Count;
                while (position > 0 && Compare(process, selected[position - 1], byMemory) < 0) position--;
                if (position >= count) continue;
                if (selected.Count == count) selected.RemoveAt(count - 1);
                selected.Insert(position, process);
            }
            return selected;
        }

        private static int Compare(ProcessSample left, ProcessSample right, bool byMemory)
        {
            int primary = byMemory ? right.MemoryBytes.CompareTo(left.MemoryBytes) : right.CpuPercent.CompareTo(left.CpuPercent);
            if (primary != 0) return primary;
            int secondary = byMemory ? CpuOrMissing(right).CompareTo(CpuOrMissing(left)) : MemoryOrMissing(right).CompareTo(MemoryOrMissing(left));
            return secondary != 0 ? secondary : left.Id.CompareTo(right.Id);
        }

        private static bool HasCpu(ProcessSample process)
        {
            return process.CpuAvailable && !double.IsNaN(process.CpuPercent) &&
                !double.IsInfinity(process.CpuPercent) && process.CpuPercent >= 0 && process.CpuPercent <= 100;
        }

        private static bool HasMemory(ProcessSample process)
        {
            return process.MemoryAvailable && process.MemoryBytes >= 0;
        }

        private static double CpuOrMissing(ProcessSample process) { return HasCpu(process) ? process.CpuPercent : -1; }
        private static long MemoryOrMissing(ProcessSample process) { return HasMemory(process) ? process.MemoryBytes : -1; }
    }
}
