using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace QingMonitor
{
    public sealed class ProcessNetworkReadResult
    {
        public bool Available, WarmedUp;
        public string Status;
        public List<ProcessNetworkSample> Samples = new List<ProcessNetworkSample>();
    }

    /// <summary>
    /// A bounded, memory-only TCP/UDP ETW consumer. No packet bodies, endpoints,
    /// files or external logger sessions are retained. The first Read starts a
    /// uniquely named SystemTraceProvider session; Dispose stops only that handle.
    ///
    /// Schema sources: Microsoft Learn TcpIp_TypeGroup1/TcpIp_SendIPV4,
    /// TcpIp_TypeGroup3/TcpIp_SendIPV6, UdpIp_TypeGroup1/UdpIp_TypeGroup2;
    /// Microsoft PerfView KernelTraceEventParser verifies the modern PID/size
    /// prefix. EventHeader.ProcessId is deliberately NOT used for attribution.
    /// </summary>
    public sealed class ProcessNetworkReader : IDisposable
    {
        internal static readonly Guid TcpProvider = new Guid("9a280ac0-c8e0-11d1-84e2-00c04fb998a2");
        internal static readonly Guid UdpProvider = new Guid("bf3a50c5-a9c9-4988-a005-2df0b7c80f80");
        const uint RealTimeMode = 0x00000100, SystemLoggerMode = 0x02000000;
        const uint NoPerProcessorBuffering = 0x10000000, NetworkFlag = 0x00010000;
        const uint ProcessEventRecord = 0x10000000, ControlStop = 1, ControlQuery = 0;
        const uint ErrorSuccess = 0, ErrorCancelled = 1223;
        readonly object readGate = new object(), countGate = new object();
        // Starting either trace temporarily enables an existing token privilege.
        // Serialize that brief window so neither session can restore the other's token.
        static readonly object privilegeGate = new object();
        readonly string sessionName, source;
        readonly bool diskTrace;
        const uint DiskIoFlag = 0x00000100;
        readonly Guid sessionGuid = Guid.NewGuid();
        readonly EventRecordCallback recordCallback;
        Dictionary<int, Identity> identities = new Dictionary<int, Identity>();
        readonly Dictionary<int, Counter> counters = new Dictionary<int, Counter>();
        Thread worker;
        IntPtr loggerNameMemory;
        long sessionHandle, consumerHandle = -1;
        long lastReadTick, retryAfterTick;
        ulong unattributedBytes;
        bool disposed, active, exitRegistered;
        string failure;

        sealed class Identity
        {
            internal string Name;
            internal DateTime Started;
            internal long StartFileTime;
        }
        sealed class Counter
        {
            internal long StartFileTime;
            internal ulong Receive, Send;
        }

        public ProcessNetworkReader() : this(null) { }

        // A separate in-memory session for a visible disk detail window. Only the
        // kernel session plumbing is shared, never the event flags or counters.
        internal ProcessNetworkReader(EventRecordCallback diskCallback)
        {
            diskTrace = diskCallback != null;
            source = diskTrace ? "磁盘" : "网络";
            recordCallback = diskCallback ?? OnEvent;
            using (Process self = Process.GetCurrentProcess())
                sessionName = "QingMonitor." + (diskTrace ? "Disk." : "Network.") + self.Id + "." + Guid.NewGuid().ToString("N");
        }

        internal string DiskSessionStatus(bool start, out bool loss)
        {
            lock (readGate)
            {
                loss = false;
                if (!diskTrace || disposed) return "磁盘事件采集已关闭。";
                if (start && worker == null && !Start()) return failure;
                lock (countGate)
                    if (!active) return failure ?? "磁盘采集已停止。";
                uint events, buffers;
                ReadLossCounters(out events, out buffers);
                loss = events > 0 || buffers > 0;
                return null;
            }
        }

        public ProcessNetworkReadResult Read(IList<ProcessSample> processes)
        {
            lock (readGate)
            {
                var result = new ProcessNetworkReadResult();
                if (disposed || diskTrace) { result.Status = "按进程网络采集已关闭。"; return result; }
                bool running;
                lock (countGate) running = active;
                if (!running && Stopwatch.GetTimestamp() < retryAfterTick)
                { result.Status = failure ?? "按进程网络统计暂不可用，稍后重试。"; return result; }
                Dictionary<int, Identity> current = BuildIdentities(processes);
                if (!running)
                {
                    lock (countGate) { identities = current; counters.Clear(); unattributedBytes = 0; }
                    if (!Start()) { result.Status = failure; return result; }
                    lastReadTick = Stopwatch.GetTimestamp();
                    result.Available = true;
                    result.Status = "正在建立按进程网速基线，下一次采样后显示排行。";
                    return result;
                }

                uint lostEvents, lostBuffers;
                ReadLossCounters(out lostEvents, out lostBuffers);
                long now = Stopwatch.GetTimestamp();
                double seconds = (now - lastReadTick) / (double)Stopwatch.Frequency;
                lock (countGate)
                {
                    if (!active) { result.Status = failure ?? "按进程网络采集已停止。"; return result; }
                    result.Available = true;
                    // A resumed sampler must not present a long paused average
                    // as the current speed. Very short reads keep their counters.
                    if (seconds < .2)
                    { result.Status = "按进程网速采样间隔过短，请等待下一次刷新。"; return result; }
                    if (seconds <= 30)
                    {
                        foreach (KeyValuePair<int, Counter> pair in counters)
                        {
                            Identity identity;
                            if (!current.TryGetValue(pair.Key, out identity) || identity.StartFileTime != pair.Value.StartFileTime) continue;
                            result.Samples.Add(new ProcessNetworkSample {
                                Id = pair.Key, Name = identity.Name, Started = identity.Started,
                                ReceiveBytes = pair.Value.Receive / seconds, SendBytes = pair.Value.Send / seconds
                            });
                        }
                        result.WarmedUp = true;
                        result.Status = lostEvents > 0 || lostBuffers > 0
                            ? "网络事件有丢失，当前排行可能不完整（事件 " + lostEvents + "，缓冲区 " + lostBuffers + "）。"
                            : unattributedBytes > 0 ? "部分流量的进程身份不可验证，未列入排行。" : null;
                    }
                    else result.Status = "采样中断后正在重新建立按进程网速基线。";
                    counters.Clear(); unattributedBytes = 0;
                    identities = current;
                    lastReadTick = now;
                }
                return result;
            }
        }

        static Dictionary<int, Identity> BuildIdentities(IList<ProcessSample> processes)
        {
            var result = new Dictionary<int, Identity>();
            if (processes == null) return result;
            foreach (ProcessSample process in processes)
            {
                if (process == null || process.Id <= 0 || !process.Started.HasValue || result.Count >= 16384) continue;
                try
                {
                    long start = process.Started.Value.ToUniversalTime().ToFileTimeUtc();
                    if (start > 0) result[process.Id] = new Identity { Name = process.Name ?? ("PID " + process.Id), Started = process.Started.Value, StartFileTime = start };
                }
                catch (ArgumentOutOfRangeException) { }
            }
            return result;
        }

        bool Start()
        {
            if (IntPtr.Size != 8 || !NativeLayoutValid())
            { SetFailure("按进程" + source + "统计需要 Windows x64 运行环境。", false); return false; }
            if (worker != null && worker.IsAlive)
            { SetFailure("上一轮按进程网络采集正在退出，稍后重试。", true); return false; }
            try
            {
                lock (privilegeGate)
                using (var privilege = new ProfilePrivilegeScope())
                using (var properties = new PropertiesBuffer(sessionName, sessionGuid, diskTrace ? DiskIoFlag : NetworkFlag))
                {
                    ulong handle;
                    uint status = StartTraceW(out handle, sessionName, properties.Pointer);
                    if (status != ErrorSuccess)
                    { SetFailure(StartError(status), true); return false; }
                    Interlocked.Exchange(ref sessionHandle, unchecked((long)handle));
                    loggerNameMemory = Marshal.StringToHGlobalUni(sessionName);
                    var logfile = new EventTraceLogfile {
                        LoggerName = loggerNameMemory,
                        ProcessTraceMode = RealTimeMode | ProcessEventRecord,
                        EventRecordCallback = Marshal.GetFunctionPointerForDelegate(recordCallback)
                    };
                    // No RAW_TIMESTAMP flag: ProcessTrace converts timestamps to
                    // UTC FILETIME, comparable to the process creation FILETIME.
                    ulong consumer = OpenTraceW(ref logfile);
                    if (consumer == ulong.MaxValue)
                    {
                        int error = Marshal.GetLastWin32Error();
                        StopOwnSession(); FreeLoggerName();
                        SetFailure("无法订阅按进程" + source + "事件（Win32 " + error + "）。", true);
                        return false;
                    }
                    Interlocked.Exchange(ref consumerHandle, unchecked((long)consumer));
                }
                lock (countGate) { active = true; failure = null; }
                if (!exitRegistered) { AppDomain.CurrentDomain.ProcessExit += OnProcessExit; exitRegistered = true; }
                worker = new Thread(Consume) { IsBackground = true, Name = diskTrace ? "QingMonitor disk ETW" : "QingMonitor network ETW" };
                worker.Start();
                return true;
            }
            catch (Exception error)
            {
                StopOwnSession(); CloseConsumer(); FreeLoggerName();
                SetFailure("按进程" + source + "采集未能启动：" + error.Message, true);
                return false;
            }
        }

        void Consume()
        {
            try
            {
                ulong[] handles = { unchecked((ulong)Interlocked.Read(ref consumerHandle)) };
                uint status = ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
                lock (countGate)
                {
                    if (!disposed)
                    {
                        failure = "按进程" + source + (status == ErrorSuccess || status == ErrorCancelled
                            ? "会话已停止。" : "会话中断（Win32 " + status + "）。") + (diskTrace ? "请重新打开窗口。" : "稍后重试。");
                        retryAfterTick = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 30L;
                    }
                }
            }
            catch (Exception error) { SetFailure("按进程" + source + "事件读取失败：" + error.Message, true); }
            finally
            {
                lock (countGate) active = false;
                StopOwnSession(); CloseConsumer(); FreeLoggerName();
            }
        }

        void OnEvent(ref EventRecord record)
        {
            try
            {
                int pid; uint bytes; bool receive;
                if (!TryDecodePacket(record.Header.ProviderId, record.Header.Descriptor.Version, record.Header.Descriptor.Opcode, record.UserData, record.UserDataLength, out pid, out bytes, out receive)) return;
                lock (countGate)
                {
                    if (!active || disposed) return;
                    Identity identity;
                    if (!identities.TryGetValue(pid, out identity) || record.Header.TimeStamp < identity.StartFileTime)
                    { unattributedBytes += bytes; return; }
                    Counter count;
                    if (!counters.TryGetValue(pid, out count))
                    {
                        count = new Counter { StartFileTime = identity.StartFileTime };
                        counters.Add(pid, count);
                    }
                    if (receive) count.Receive += bytes; else count.Send += bytes;
                }
            }
            catch { /* Never unwind a managed exception across an ETW callback. */ }
        }

        // Only data send/receive events are counted; retransmit/ACK/copy events
        // are intentionally excluded. The first two uint32 fields of modern
        // TCP/UDP v1+ schemas are PID and packet size for both IPv4 and IPv6.
        internal static bool TryDecodePacket(Guid provider, byte version, byte opcode, IntPtr data, int length, out int pid, out uint bytes, out bool receive)
        {
            pid = 0; bytes = 0; receive = false;
            if ((provider != TcpProvider && provider != UdpProvider) || version < 1 || data == IntPtr.Zero) return false;
            bool ipv6 = opcode == 26 || opcode == 27;
            if (!ipv6 && opcode != 10 && opcode != 11) return false;
            if (length < (ipv6 ? 44 : 20)) return false;
            pid = Marshal.ReadInt32(data, 0);
            bytes = unchecked((uint)Marshal.ReadInt32(data, 4));
            if (pid <= 0 || bytes == 0) return false;
            if (ipv6 ? IsIpv6Loopback(data, 8) || IsIpv6Loopback(data, 24) : Marshal.ReadByte(data, 8) == 127 || Marshal.ReadByte(data, 12) == 127) return false;
            receive = opcode == 11 || opcode == 27;
            return true;
        }

        static bool IsIpv6Loopback(IntPtr data, int offset)
        {
            for (int i = 0; i < 10; i++) if (Marshal.ReadByte(data, offset + i) != 0) return false;
            // IPv4-mapped IPv6 loopback ::ffff:127.x.x.x.
            if (Marshal.ReadByte(data, offset + 10) == 255 && Marshal.ReadByte(data, offset + 11) == 255)
                return Marshal.ReadByte(data, offset + 12) == 127;
            for (int i = 10; i < 15; i++) if (Marshal.ReadByte(data, offset + i) != 0) return false;
            return Marshal.ReadByte(data, offset + 15) == 1;
        }

        void ReadLossCounters(out uint events, out uint buffers)
        {
            events = 0; buffers = 0;
            long handle = Interlocked.Read(ref sessionHandle);
            if (handle == 0) return;
            try
            {
                using (var properties = new PropertiesBuffer(sessionName, sessionGuid))
                {
                    if (ControlTraceW(unchecked((ulong)handle), sessionName, properties.Pointer, ControlQuery) != ErrorSuccess) return;
                    var current = (EventTraceProperties)Marshal.PtrToStructure(properties.Pointer, typeof(EventTraceProperties));
                    events = current.EventsLost;
                    buffers = current.RealTimeBuffersLost;
                }
            }
            catch { }
        }

        void SetFailure(string message, bool retry)
        {
            lock (countGate)
            {
                active = false; failure = message;
                retryAfterTick = retry ? Stopwatch.GetTimestamp() + Stopwatch.Frequency * 30L : long.MaxValue;
            }
        }

        string StartError(uint status)
        {
            if (diskTrace)
                return status == 5 || status == 1314 ? "按盘追踪进程需要管理员权限。"
                    : "磁盘事件会话启动失败（Win32 " + status + "）。";
            if (status == 5 || status == 1314)
                return "按进程网络统计需要管理员硬件访问模式；整机网速仍可正常显示。";
            if (status == 1450) return "Windows 网络事件会话资源暂时不足；未改动其他程序的跟踪会话。";
            if (status == 183) return "本次网络事件会话名称冲突；未接管或停止已有会话。";
            return "无法启动按进程网络统计（Win32 " + status + "），稍后重试。";
        }

        void StopOwnSession()
        {
            long handle = Interlocked.Exchange(ref sessionHandle, 0);
            if (handle == 0) return;
            try
            {
                lock (privilegeGate)
                using (var privilege = new ProfilePrivilegeScope())
                using (var properties = new PropertiesBuffer(sessionName, sessionGuid))
                    ControlTraceW(unchecked((ulong)handle), sessionName, properties.Pointer, ControlStop);
            }
            catch { }
        }

        void CloseConsumer()
        {
            long handle = Interlocked.Exchange(ref consumerHandle, -1);
            if (handle != -1) try { CloseTrace(unchecked((ulong)handle)); } catch { }
        }

        void FreeLoggerName()
        {
            IntPtr memory = Interlocked.Exchange(ref loggerNameMemory, IntPtr.Zero);
            if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory);
        }

        public void Dispose()
        {
            lock (readGate)
            {
                lock (countGate)
                {
                    if (disposed) return;
                    disposed = true; active = false; counters.Clear(); identities.Clear();
                }
                StopOwnSession(); CloseConsumer();
                if (worker != null && worker.IsAlive && worker != Thread.CurrentThread) worker.Join(2000);
                if (worker == null || !worker.IsAlive) FreeLoggerName();
                if (exitRegistered) { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; exitRegistered = false; }
            }
        }

        void OnProcessExit(object sender, EventArgs e) { Dispose(); }

        internal static bool NativeLayoutValid()
        {
            return IntPtr.Size == 8 && Marshal.SizeOf(typeof(EventTraceProperties)) == 120 && Marshal.SizeOf(typeof(EventTraceLogfile)) == 448
                && Marshal.SizeOf(typeof(EventRecord)) == 112 && (int)Marshal.OffsetOf(typeof(EventRecord), "UserData") == 96;
        }

        sealed class PropertiesBuffer : IDisposable
        {
            internal IntPtr Pointer;
            internal PropertiesBuffer(string name, Guid guid, uint flags = NetworkFlag)
            {
                int size = Marshal.SizeOf(typeof(EventTraceProperties));
                int total = size + (name.Length + 1) * 2;
                Pointer = Marshal.AllocHGlobal(total);
                for (int i = 0; i < total; i++) Marshal.WriteByte(Pointer, i, 0);
                var value = new EventTraceProperties {
                    Wnode = new WnodeHeader { BufferSize = (uint)total, Guid = guid, ClientContext = 1, Flags = 0x00020000 },
                    BufferSize = 64, MinimumBuffers = 4, MaximumBuffers = 32,
                    LogFileMode = RealTimeMode | SystemLoggerMode | NoPerProcessorBuffering,
                    FlushTimer = 1, EnableFlags = flags, LoggerNameOffset = (uint)size
                };
                Marshal.StructureToPtr(value, Pointer, false);
                char[] text = (name + '\0').ToCharArray();
                Marshal.Copy(text, 0, IntPtr.Add(Pointer, size), text.Length);
            }
            public void Dispose() { if (Pointer != IntPtr.Zero) { Marshal.FreeHGlobal(Pointer); Pointer = IntPtr.Zero; } }
        }

        // Enable only an already-assigned privilege in this process's token, and
        // restore its previous state immediately after starting/subscribing. This
        // never grants user rights, changes a group or edits a security policy.
        sealed class ProfilePrivilegeScope : IDisposable
        {
            IntPtr token;
            TokenPrivileges previous;
            bool changed;
            internal ProfilePrivilegeScope()
            {
                Luid luid;
                if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return;
                if (!LookupPrivilegeValueW(null, "SeSystemProfilePrivilege", out luid)) return;
                var requested = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = 2 };
                uint returned;
                changed = AdjustTokenPrivileges(token, false, ref requested, (uint)Marshal.SizeOf(typeof(TokenPrivileges)), out previous, out returned) && Marshal.GetLastWin32Error() == 0 && previous.PrivilegeCount > 0;
            }
            public void Dispose()
            {
                if (token == IntPtr.Zero) return;
                try
                {
                    if (changed)
                    {
                        TokenPrivileges ignored; uint returned;
                        bool restored = AdjustTokenPrivileges(token, false, ref previous, (uint)Marshal.SizeOf(typeof(TokenPrivileges)), out ignored, out returned);
                        int error = Marshal.GetLastWin32Error();
                        if (!restored || error != 0) throw new Win32Exception(error, "未能恢复本进程原有的事件跟踪权限状态。");
                    }
                }
                finally { CloseHandle(token); token = IntPtr.Zero; }
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] struct TokenPrivileges { public uint PrivilegeCount; public Luid Luid; public uint Attributes; }
        [StructLayout(LayoutKind.Sequential)] struct WnodeHeader { public uint BufferSize, ProviderId; public ulong HistoricalContext; public long TimeStamp; public Guid Guid; public uint ClientContext, Flags; }
        [StructLayout(LayoutKind.Sequential)] struct EventTraceProperties
        {
            public WnodeHeader Wnode;
            public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset, LoggerNameOffset;
        }
        [StructLayout(LayoutKind.Explicit, Size = 88)] struct LegacyEventTrace { [FieldOffset(0)] public uint Placeholder; }
        [StructLayout(LayoutKind.Explicit, Size = 280)] struct TraceLogfileHeader { [FieldOffset(0)] public uint Placeholder; }
        [StructLayout(LayoutKind.Sequential)] struct EventTraceLogfile
        {
            public IntPtr LogFileName, LoggerName;
            public long CurrentTime;
            public uint BuffersRead, ProcessTraceMode;
            public LegacyEventTrace CurrentEvent;
            public TraceLogfileHeader LogfileHeader;
            public IntPtr BufferCallback;
            public uint BufferSize, Filled, EventsLost;
            public IntPtr EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct EventDescriptor { public ushort Id; public byte Version, Channel, Level, Opcode; public ushort Task; public ulong Keyword; }
        [StructLayout(LayoutKind.Sequential)] internal struct EventHeader
        {
            public ushort Size, HeaderType, Flags, EventProperty;
            public uint ThreadId, ProcessId;
            public long TimeStamp;
            public Guid ProviderId;
            public EventDescriptor Descriptor;
            public ulong ProcessorTime;
            public Guid ActivityId;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct EventRecord
        {
            public EventHeader Header;
            public uint BufferContext;
            public ushort ExtendedDataCount, UserDataLength;
            public IntPtr ExtendedData, UserData, UserContext;
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void EventRecordCallback(ref EventRecord record);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint StartTraceW(out ulong session, string name, IntPtr properties);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint ControlTraceW(ulong session, string name, IntPtr properties, uint code);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ulong OpenTraceW(ref EventTraceLogfile logfile);
        [DllImport("advapi32.dll")] static extern uint ProcessTrace([In] ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong handle);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool LookupPrivilegeValueW(string system, string name, out Luid luid);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges requested, uint length, out TokenPrivileges previous, out uint returned);
    }
}
