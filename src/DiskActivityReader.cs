using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Etw = QingMonitor.ProcessNetworkReader;

namespace QingMonitor
{
    internal sealed class DiskActivityRow
    {
        internal int Pid;
        internal string Name;
        internal double Read, Write;

        internal static IEnumerable<DiskActivityRow> Ordered(IEnumerable<DiskActivityRow> rows, int direction)
        {
            return rows.OrderByDescending(x => direction == 1 ? x.Read : direction == 2 ? x.Write : x.Read + x.Write)
                .ThenByDescending(x => x.Read + x.Write).ThenBy(x => x.Pid);
        }
    }

    internal sealed class DiskActivitySample
    {
        internal double? Read, Write, Active, LatencyMs, Queue;
        internal string Status, VolumeStatus;
        internal bool Global, Warming;
        internal List<DiskActivityRow> Rows = new List<DiskActivityRow>();
    }

    // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS returns physical ranges, not logical
    // offsets. Do not assume that all I/O on a disk belongs to a single letter.
    internal struct DiskActivityExtent
    {
        internal int Disk;
        internal long Offset, Length;

        internal bool Contains(int disk, long offset, uint bytes)
        {
            return disk == Disk && bytes != 0 && offset >= Offset && offset - Offset <= Length - bytes;
        }

        internal static string Letter(string drive)
        {
            string name = (drive ?? "").TrimEnd('\\').ToUpperInvariant();
            return name.Length == 2 && name[0] >= 'A' && name[0] <= 'Z' && name[1] == ':' ? name : null;
        }

        internal static DiskActivityExtent[] Query(string letter, out string error)
        {
            error = null;
            if (Letter(letter) != letter || letter == null) throw new ArgumentException("无效盘符");
            using (SafeFileHandle volume = CreateFileW(@"\\.\" + letter, 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                // x64 VOLUME_DISK_EXTENTS: count and padding followed by 24-byte DISK_EXTENT entries.
                var data = new byte[8 + 24 * 128];
                int length;
                if (volume.IsInvalid || !DeviceIoControl(volume, 0x00560000, IntPtr.Zero, 0, data, data.Length, out length, IntPtr.Zero))
                {
                    error = "无法核对本卷物理范围（Win32 " + Marshal.GetLastWin32Error() + "）。";
                    return null;
                }
                var ranges = Parse(data, length);
                if (ranges == null) error = "本卷没有可核对的物理范围。";
                return ranges;
            }
        }

        internal static DiskActivityExtent[] Parse(byte[] data, int length)
        {
            if (data == null || length < 32 || length > data.Length) return null;
            int count = BitConverter.ToInt32(data, 0);
            if (count <= 0 || count > (length - 8) / 24) return null;
            var result = new DiskActivityExtent[count];
            for (int i = 0; i < count; i++)
            {
                int at = 8 + 24 * i;
                int disk = BitConverter.ToInt32(data, at);
                long begin = BitConverter.ToInt64(data, at + 8), size = BitConverter.ToInt64(data, at + 16);
                if (disk < 0 || begin < 0 || size <= 0 || size > long.MaxValue - begin) return null;
                result[i] = new DiskActivityExtent { Disk = disk, Offset = begin, Length = size };
            }
            return result;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, int inputSize, [Out] byte[] output, int outputSize, out int size, IntPtr overlapped);
    }

    // One short-lived PDH query per selected logical volume. A missing counter
    // leaves only its own cell blank and does not disable independent ETW data.
    internal sealed class DiskActivityCounters : IDisposable
    {
        static readonly string[] paths = { "Disk Read Bytes/sec", "Disk Write Bytes/sec", "% Idle Time",
            "Avg. Disk sec/Transfer", "Current Disk Queue Length" };
        readonly IntPtr[] handles = new IntPtr[paths.Length];
        IntPtr query;
        bool primed;

        internal void Read(string drive, DiskActivitySample sample, bool reset)
        {
            if (query == IntPtr.Zero)
            {
                uint status = PdhOpenQueryW(null, UIntPtr.Zero, out query);
                if (status != 0)
                {
                    query = IntPtr.Zero;
                    sample.VolumeStatus = "系统计数器不可用（PDH " + status.ToString("X8") + "）。";
                    return;
                }
                for (int i = 0; i < paths.Length; i++)
                    if (PdhAddEnglishCounterW(query, @"\LogicalDisk(" + drive + @")\" + paths[i], UIntPtr.Zero, out handles[i]) != 0)
                        handles[i] = IntPtr.Zero;
            }
            if (PdhCollectQueryData(query) != 0)
            {
                primed = false;
                sample.VolumeStatus = "本卷性能计数器暂不可用。";
                return;
            }
            if (!primed || reset) { primed = true; sample.VolumeStatus = "正在建立速率基线…"; return; }
            sample.Read = Get(0);
            sample.Write = Get(1);
            double? idle = Get(2);
            sample.Active = idle.HasValue ? (double?)Math.Max(0, 100 - idle.Value) : null;
            sample.LatencyMs = Get(3) * 1000;
            sample.Queue = Get(4);
            if (!sample.Read.HasValue || !sample.Write.HasValue || !sample.Active.HasValue || !sample.Queue.HasValue || !sample.LatencyMs.HasValue)
                sample.VolumeStatus = "— 表示该项暂无有效读数。";
        }

        double? Get(int index)
        {
            PdhValue value;
            uint type;
            if (handles[index] == IntPtr.Zero ||
                PdhGetFormattedCounterValue(handles[index], 0x200, out type, out value) != 0 ||
                value.Status > 1 || !PaintUtil.IsFinite(value.Number) || value.Number < 0) return null;
            return value.Number;
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
        }

        [StructLayout(LayoutKind.Sequential)] struct PdhValue { public uint Status; public double Number; }
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string source, UIntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhValue value);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
    }

    // Microsoft DiskIo_TypeGroup1. Read/Write completions include physical
    // byte offset and the issuing TID. The event header can name the thread
    // that completed the IRP, so neither header PID nor header TID is used.
    internal sealed class DiskActivityEvents
    {
        internal static readonly Guid Provider = new Guid("3d6fa8d4-fe05-11d0-9dda-00c04fd7ba7c");
        internal sealed class Totals
        {
            internal long Earliest;
            internal ulong Read, Write;
        }
        readonly DiskActivityExtent[] ranges;
        readonly object gate = new object();
        Dictionary<int, Totals> byThread = new Dictionary<int, Totals>();
        bool partial;

        internal DiskActivityEvents(DiskActivityExtent[] ranges) { this.ranges = ranges; }

        internal void Accept(ref Etw.EventRecord record)
        {
            try
            {
                byte opcode = record.Header.Descriptor.Opcode;
                if (record.Header.ProviderId != Provider || (opcode != 10 && opcode != 11)) return;
                IntPtr data = record.UserData;
                if (data == IntPtr.Zero || record.UserDataLength < 24) { lock (gate) partial = true; return; }
                int disk = Marshal.ReadInt32(data, 0);
                var bytes = unchecked((uint)Marshal.ReadInt32(data, 8));
                long offset = Marshal.ReadInt64(data, 16);
                for (int i = 0; i < ranges.Length; i++)
                {
                    if (!ranges[i].Contains(disk, offset, bytes)) continue;
                    // Two pointer-sized fields precede HighResResponseTime and IssuingThreadId.
                    int at = (record.Header.Flags & 0x20) != 0 ? 40 : 48;
                    int tid = record.UserDataLength >= at + 4 ? Marshal.ReadInt32(data, at) : 0;
                    long issued = record.Header.TimeStamp;
                    if (tid > 0)
                    {
                        long duration = Marshal.ReadInt64(data, at - 8);
                        double ticks = duration * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency;
                        if (duration < 0 || ticks >= issued) tid = 0;
                        else issued -= (long)ticks;
                    }
                    lock (gate)
                    {
                        if (tid <= 0 || (byThread.Count >= 4096 && !byThread.ContainsKey(tid))) tid = 0;
                        Totals total;
                        if (!byThread.TryGetValue(tid, out total)) byThread.Add(tid, total = new Totals { Earliest = issued });
                        total.Earliest = Math.Min(issued, total.Earliest);
                        if (opcode == 10) total.Read += bytes; else total.Write += bytes;
                    }
                    return;
                }
            }
            catch { lock (gate) partial = true; } // Never unwind through the native callback.
        }

        internal Dictionary<int, Totals> Drain(out bool incomplete)
        {
            lock (gate)
            {
                var interval = byThread;
                byThread = new Dictionary<int, Totals>();
                incomplete = partial;
                partial = false;
                return interval;
            }
        }

        internal static int Resolve(int tid, long issued)
        {
            if (tid <= 0 || issued <= 0) return 0;
            using (SafeFileHandle thread = OpenThread(0x0800, false, tid)) // THREAD_QUERY_LIMITED_INFORMATION
            {
                long created, exited, kernel, user;
                if (thread.IsInvalid || !GetThreadTimes(thread, out created, out exited, out kernel, out user)
                    || created <= 0 || created > issued) return 0;
                return GetProcessIdOfThread(thread);
            }
        }

        internal static void Attribute(DiskActivitySample sample, Dictionary<int, Totals> interval,
            Dictionary<int, NativeProcessInfo> processes, double seconds, Func<int, long, int> resolve)
        {
            var rows = new Dictionary<int, DiskActivityRow>();
            foreach (var pair in interval)
            {
                Totals total = pair.Value;
                int pid = resolve(pair.Key, total.Earliest);
                NativeProcessInfo process;
                string name = "未归属";
                if (pid > 0 && processes.TryGetValue(pid, out process) && process.Started.HasValue &&
                    process.Started.Value.ToFileTimeUtc() <= total.Earliest) name = process.Name;
                else pid = 0;
                DiskActivityRow row;
                if (!rows.TryGetValue(pid, out row))
                    rows.Add(pid, row = new DiskActivityRow { Pid = pid, Name = name });
                row.Read += total.Read / seconds;
                row.Write += total.Write / seconds;
            }
            sample.Rows.AddRange(rows.Values);
        }

        [DllImport("kernel32.dll")] static extern SafeFileHandle OpenThread(uint rights, bool inherit, int tid);
        [DllImport("kernel32.dll")] static extern int GetProcessIdOfThread(SafeFileHandle thread);
        [DllImport("kernel32.dll")] static extern bool GetThreadTimes(SafeFileHandle thread, out long created, out long exited, out long kernel, out long user);
    }

    // Ordinary permissions can expose per-process IO_COUNTERS. These totals
    // include other drives, network and devices. They are explicitly shown in
    // a separate whole-machine view and never used in a volume's disk rates.
    internal sealed class DiskActivityGlobal
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Io { internal ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes; }
        internal struct Previous { internal long Created; internal Io Io; }
        Dictionary<int, Previous> previous = new Dictionary<int, Previous>();

        internal static DiskActivityRow Delta(int pid, string name, Previous before, Previous now, double seconds)
        {
            if (before.Created <= 0 || before.Created != now.Created || seconds < .2 || seconds > 15 ||
                now.Io.ReadBytes < before.Io.ReadBytes || now.Io.WriteBytes < before.Io.WriteBytes) return null;
            ulong read = now.Io.ReadBytes - before.Io.ReadBytes, write = now.Io.WriteBytes - before.Io.WriteBytes;
            if (read == 0 && write == 0) return null;
            return new DiskActivityRow { Pid = pid, Name = name, Read = read / seconds, Write = write / seconds };
        }

        internal void Read(DiskActivitySample sample, Dictionary<int, NativeProcessInfo> processes, double seconds)
        {
            sample.Global = true;
            var current = new Dictionary<int, Previous>();
            foreach (var pair in processes)
            {
                if (pair.Key <= 0 || !pair.Value.Started.HasValue) continue;
                using (SafeFileHandle handle = OpenProcess(0x1000, false, pair.Key)) // PROCESS_QUERY_LIMITED_INFORMATION
                {
                    Previous now, before;
                    long exited, kernel, user;
                    if (handle.IsInvalid || !GetProcessTimes(handle, out now.Created, out exited, out kernel, out user) ||
                        now.Created != pair.Value.Started.Value.ToFileTimeUtc() || !GetProcessIoCounters(handle, out now.Io)) continue;
                    current[pair.Key] = now;
                    if (!previous.TryGetValue(pair.Key, out before)) continue;
                    var row = Delta(pair.Key, pair.Value.Name, before, now, seconds);
                    if (row != null) sample.Rows.Add(row);
                }
            }
            if (current.Count == 0) sample.Status += " 暂无可核验的进程 I/O 计数。";
            else if (current.Count < processes.Count) sample.Status += " 仅显示有权访问的进程。";
            sample.Warming = sample.Warming || (previous.Count == 0 && current.Count != 0);
            previous = current;
        }

        [DllImport("kernel32.dll")] static extern SafeFileHandle OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(SafeFileHandle process, out Io counts);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long exited, out long kernel, out long user);
    }

    // One owner per drive selection. No query or kernel trace until the first
    // foreground poll. Switching letters, hiding or closing releases the owner.
    internal sealed class DiskActivityReader : IDisposable
    {
        readonly object gate = new object();
        readonly string drive;
        readonly NativeProcessReader native = new NativeProcessReader();
        readonly DiskActivityCounters counters = new DiskActivityCounters();
        readonly DiskActivityGlobal global = new DiskActivityGlobal();
        DiskActivityExtent[] extents;
        Etw session;
        DiskActivityEvents events;
        string fallback;
        long last;
        bool disposed;

        internal DiskActivityReader(string drive)
        {
            this.drive = DiskActivityExtent.Letter(drive);
            if (this.drive == null) throw new ArgumentException("请选择本地盘符。");
        }

        internal DiskActivitySample Read()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("DiskActivityReader");
                var sample = new DiskActivitySample();
                var info = new DriveInfo(drive + @"\");
                if ((info.DriveType != DriveType.Fixed && info.DriveType != DriveType.Removable &&
                    info.DriveType != DriveType.Ram) || !info.IsReady)
                    throw new IOException("当前本地卷已断开或未就绪，请重新选择盘符。");
                long now = Stopwatch.GetTimestamp();
                double seconds = (now - last) / (double)Stopwatch.Frequency;
                sample.Warming = last == 0 || seconds < .2 || seconds > 15;
                last = now;
                counters.Read(drive, sample, sample.Warming);
                bool lost = false, incomplete = false;
                if (fallback == null)
                {
                    var ranges = DiskActivityExtent.Query(drive, out fallback);
                    if (ranges != null)
                    {
                        if (extents != null && !ranges.SequenceEqual(extents))
                            throw new IOException("检测到盘符对应的卷已更换，正在重新采样。");
                        bool start = session == null;
                        if (start)
                        {
                            extents = ranges;
                            events = new DiskActivityEvents(ranges);
                            session = new Etw(events.Accept);
                        }
                        fallback = session.DiskSessionStatus(start, out lost);
                    }
                    if (fallback != null && session != null) { session.Dispose(); session = null; }
                }
                List<NativeProcessInfo> processes;
                bool readable = native.TryRead(out processes);
                var identities = new Dictionary<int, NativeProcessInfo>();
                if (readable) foreach (var process in processes) if (process.Id > 0) identities[process.Id] = process;
                if (fallback != null)
                {
                    sample.Status = fallback;
                    global.Read(sample, identities, seconds);
                    return sample;
                }
                var interval = events.Drain(out incomplete);
                if (!sample.Warming) DiskActivityEvents.Attribute(sample, interval, identities, seconds, DiskActivityEvents.Resolve);
                if (!readable) sample.Status = "无法核对进程身份。";
                if (lost || incomplete) sample.Status += " 会话存在缺失事件，排行可能不完整。";
                if (sample.Rows.Any(x => x.Pid == 0)) sample.Status += " 未归属的请求无法核验发起线程或进程。";
                return sample;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                if (session != null) session.Dispose();
                counters.Dispose();
                native.Dispose();
            }
        }
    }
}
